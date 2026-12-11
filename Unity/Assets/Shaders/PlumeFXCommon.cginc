// PlumeFX - shared code of the smoke shader and the voxel compute shader: elements (capsules, spheres), noise, density,
// flame. The including file declares _NoiseTex and defines PFX_NOISE(q) (shader: tex3Dlod, compute: SampleLevel).
#ifndef PLUMEFX_COMMON_INCLUDED
#define PLUMEFX_COMMON_INCLUDED
#define MAXP 128
#define MAXF 8

// _NoiseTex and PFX_NOISE(q) (sample at noise coordinates q, level 0) come from the including file
float4 _Pts[MAXP];     // xyz position (box space), w radius
float4 _PtsB[MAXP];    // x density, y squash (vertical), z billow weight, w jet weight (fine, streaming noise)
float4 _PtsC[MAXP];    // x young weight (medium-sized pattern), y extra erosion, z 1 = linked to the next point (capsule),
                       // w index of the nozzle point for the flat end (-1 = none)
float4 _PtsD[MAXP];    // hull sphere of the element that starts at point i (xyz centre, w radius; 0 = no element)
float4 _PtsE[MAXP];    // x column in the style of the ground cloud (0..1): displacement instead of added bulges (no shreds)
float _ColWarp;        // displacement of the column in cloud style (x radius of the chain at that point)
float _ColStyle;       // 1 = the volume has column points in cloud style (otherwise the displacement field is skipped)
float _Count;
float _LightCount;     // light/shadow only with the first elements (column, ground cloud; without the small booster jets)
float _FadeInSeg, _FadeOutSeg;   // crossfade with the neighbouring section: this segment fades in or out (-1 = none; the
                                 // plugin bakes the grids without it - see secFade)
// Crossfade with the neighbouring sections of the column, applied when drawing (ray march, shadow), not baked: the light
// of a section must see the shared segment at full density, otherwise its end looks lit through - right after each new
// section the firelight of the flames showed as a bright ring that travelled down the column. xyz: ends of the
// segment (box space), w: 1 = on, 2 = on and the rays stop at the end of the segment (A) / radius of the column there (B).
// A section that ends there also carries the first points of the next one as light context: they are baked (the light
// sees them) but never drawn - the crossfade is zero along the axis beyond the shared segment.
float4 _SecFadeInA, _SecFadeInB, _SecFadeOutA, _SecFadeOutB;
float segFade(float3 p, float3 a, float3 b, float r, bool fadeOut)
{
    float3 sv = b - a;
    float tr = dot(p - a, sv) / max(dot(sv, sv), 1e-4);
    float f = smoothstep(0.0, 1.0, tr);
    if (fadeOut) f = 1.0 - f;
    // only the column itself (other smoke of the volume beside its axis is not part of the crossfade)
    float dr = length(p - (a + sv * tr)) / max(r, 0.01);
    return lerp(f, 1.0, smoothstep(2.0, 3.0, dr));
}
float secFade(float3 p)
{
    float w = 1.0;
    if (_SecFadeInA.w > 0.5) w *= segFade(p, _SecFadeInA.xyz, _SecFadeInB.xyz, _SecFadeInB.w, false);
    if (_SecFadeOutA.w > 0.5) w *= segFade(p, _SecFadeOutA.xyz, _SecFadeOutB.xyz, _SecFadeOutB.w, true);
    return w;
}
float3 _BoxMin, _BoxMax;
float3 _BoxSize;       // world size of the box (conversion object space -> box space)
float3 _Up;
float _NoiseScale;
float _YoungScale;     // noise frequency of young smoke (finer than the old column)
float3 _NoiseOffset;
float3 _NoiseOrigin;   // moves with the wind -> the noise sticks to the smoke
float3 _NoiseK;        // offset in noise space (old smoke: the pattern grows along, the reference point is moved without a jump)
float3 _NoiseKY;       // the same for the medium-sized pattern
float3 _JetOrigin;     // nozzle: the fine jet noise sticks to it ...
float3 _JetPhase;      // ... and streams away from it (offset in noise space, accumulated by the plugin)
float _JetScale;
float _Erosion;
float _Lumpy;          // coarse billows (cauliflower)
float _SmoothK;        // soft union of the billows (ground cloud): no visible sphere edges between them
float4 _CloudC;        // ground cloud: xyz centre (box space, impact plane), w horizontal extent
float4 _CloudP;        // x height, y noise frequency (matching the billow size), z 1 = cloud present, w displacement (m)
float _NoiseMean;      // mean of the noise texture
float _CloudRW;        // typical parcel size of the ground cloud: smaller parcels are displaced correspondingly less
float3 _CloudK;        // offset in the noise space of the cloud
float _CloudYoung;     // 1 = young parcels present (ground cloud): fine knobs and a finer edge there
float _Boil;           // boiling in the jet
float _Extinction;
float _ShadowThreshold;
float _PFXTime;        // time (set by the plugin; _Time does not run in editor rendering)
float _PFXDebug;       // debugging (preview): 1 = light without shadow/occlusion, 2 = without pixel offset, 3 = without entry search

// fire jet
float _FlameN;
float4 _FlA[MAXF];     // xyz nozzle exit, w radius
float4 _FlB[MAXF];     // xyz flame tip, w brightness
float3 _FlPhase;       // flow of the flame streaks (noise space)
float4 _FlScale;       // x across, y along (1/m), z flame intensity (ground), w expansion in thin air (0..3)
float _FlOpacity;      // share of the flame's absorption: 1 on the ground; in thin air the expanded plume is translucent
                       // (it kept its full opacity while it got wider and dimmer: high up a dark brown cone)

// world -> box space (the box hangs on the celestial body: only rotation and translation, size = scale of the cube).
// gW2O: world -> object of the volume (main pass: _PFXW2O from the plugin, shadow pass: the renderer's matrix)
static float4x4 gW2O;
float3 toBox(float3 w) { return mul(gW2O, float4(w, 1.0)).xyz * _BoxSize; }
float3 dirToBox(float3 d) { return normalize(mul((float3x3)gW2O, d) * _BoxSize); }

float2 boxHit(float3 ro, float3 rd)
{
    float3 inv = 1.0 / rd;
    float3 t0 = (_BoxMin - ro) * inv;
    float3 t1 = (_BoxMax - ro) * inv;
    float3 tmin = min(t0, t1), tmax = max(t0, t1);
    return float2(max(max(tmin.x, tmin.y), tmin.z), min(min(tmax.x, tmax.y), tmax.z));
}

// Preselection per pixel: which elements the ray touches at all (bit masks for up to 128 elements).
// Large volumes (column foot + booster jets + ground cloud) have ~50 elements; each density lookup then checks only a few.
static uint4 gMaskP;   // density: elements on the view ray (128 bits)
static uint4 gMaskL;   // light/shadow: elements near the ray (without the narrow booster jets)
static float gSeg;     // debugging: 1 = strongest element is a chain (column/jet), 0 = sphere (billow)
static float gWC;      // debugging: share of the cloud noise
static float gSCl, gSCo;   // strongest element of the ground cloud or of the column/jets at this point (which noise applies)
static float gRLoc;    // smallest radius of the elements at this point (step size: larger steps in large billows)
static float gYC;      // ground cloud: share of young parcels at this point (soft over their shape - no seam to the old smoke)
static float gCS;      // column: cloud style of the strongest element at this point

uint4 rayMask(float3 ro, float3 rd, float t0, float t1, float inflate, int n)
{
    uint4 m = uint4(0u, 0u, 0u, 0u);
    [loop] for (int i = 0; i < n; i++)
    {
        float4 bs = _PtsD[i];
        if (bs.w <= 0.0) continue;
        float tc = clamp(dot(bs.xyz - ro, rd), t0, t1);
        float3 q = ro + rd * tc - bs.xyz;
        float rr = bs.w + inflate;
        if (dot(q, q) <= rr * rr)
        {
            uint b = 1u << (uint)(i & 31);
            if (i < 32) m.x |= b;
            else if (i < 64) m.y |= b;
            else if (i < 96) m.z |= b;
            else m.w |= b;
        }
    }
    return m;
}

// one element: capsule (point i linked to i+1) or sphere (standalone point)
// soft maximum (polynomial): transition with a fillet instead of an edge
float smaxK(float a, float b, float k)
{
    float h = saturate(0.5 + 0.5 * (a - b) / k);
    return lerp(b, a, h) + k * h * (1.0 - h);
}

void elemAt(int i, float3 p0, float3 dw, float3 dwF, float3 dwc, float light, int fin, int fout, inout float best, inout float sC, inout float sA, inout float sB, inout float dens, inout float lumpW, inout float jetW,
            inout float youngW, inout float eroB, inout float cut, inout float gap)
{
    // test the hull at the undisplaced position (it contains the largest displacement): safe distance for skipping
    float4 bs = _PtsD[i];
    float3 db = p0 - bs.xyz;
    float dd = dot(db, db);
    if (dd > bs.w * bs.w) { gap = min(gap, sqrt(dd) - bs.w); return; }   // outside its hull
    gap = 0.0;
    float4 ca = _PtsC[i];
    bool seg = ca.z > 0.01;   // linked to the next point (z: strength of the link; ground cloud streams fade their bridges)
    bool isCloud = !seg || ca.w < -1.5;
    float rE = seg ? min(_Pts[i].w, _Pts[i + 1].w) : _Pts[i].w;
    gRLoc = min(gRLoc, rE);
    float4 a = _Pts[i];
    float4 ab = seg ? _Pts[i + 1] : a;
    float4 ba = _PtsB[i];
    float4 bb = seg ? _PtsB[i + 1] : ba;
    float4 cb = seg ? _PtsC[i + 1] : ca;
    float3 sv = ab.xyz - a.xyz;
    float l2 = dot(sv, sv);
    // Parcels of the ground cloud (spheres and their fast streams, cut index -2) at the displaced position - small parcels
    // less (they stay in one piece). Vertically only as far as the parcel is tall (flat layers would otherwise get
    // holes). Young parcels (ca.x) additionally with the fine stage: knobs matching their still small size.
    // Column in cloud style (_PtsE.x) displaced the same way, with its own pattern and as far as its radius at that point
    // (determined at the undisplaced position: equal at the joints of the chain, no seam); jet at the nozzle undisplaced
    float3 p = p0;
    float yc = 0.0, cs = 0.0;
    if (isCloud)
    {
        yc = seg ? 0.5 * (ca.x + cb.x) : ca.x;
        float kw = saturate(0.4 + 0.6 * rE / max(_CloudRW, 0.1));   // small parcels (stream) a little less, but never smooth
        float3 d = dw * kw + dwF * (0.35 * yc);
        p = p0 + (d - _Up * (dot(d, _Up) * (1.0 - _PtsB[i].y)));
    }
    else if (_ColStyle > 0.5)
    {
        float t0 = l2 > 1e-6 ? saturate(dot(p0 - a.xyz, sv) / l2) : 0.0;
        cs = lerp(_PtsE[i].x, seg ? _PtsE[i + 1].x : _PtsE[i].x, t0);
        if (cs > 0.001)
        {
            float3 d = dwc * (_ColWarp * lerp(a.w, ab.w, t0) * cs);
            p = p0 + (d - _Up * (dot(d, _Up) * (1.0 - lerp(ba.y, bb.y, t0))));
        }
    }
    float tr = l2 > 1e-6 ? dot(p - a.xyz, sv) / l2 : 0.0;
    float t = saturate(tr);
    // section boundary: the shared segment fades out here and fades in in the neighbouring section -> no seam
    float fw2 = 1.0;
    if (light < 0.5)
    {
        if (i == fin) fw2 *= smoothstep(0.0, 1.0, tr);
        if (i == fout) fw2 *= 1.0 - smoothstep(0.0, 1.0, tr);
    }
    float3 c = a.xyz + sv * t;
    float r = lerp(a.w, ab.w, t);
    // bridge of a ground cloud stream that fades: it narrows in the middle (at strength 0 two cones inside the two parcels,
    // so dropping the link afterwards changes nothing)
    if (seg && ca.w < -1.5) r *= 1.0 - (1.0 - ca.z) * (1.0 - abs(2.0 * t - 1.0));
    float sq = lerp(ba.y, bb.y, t);
    float3 v = p - c;
    float vu = dot(v, _Up);
    v += _Up * vu * (1.0 / max(sq, 0.05) - 1.0);
    float s = 1.0 - length(v) / r;
    // Chains: hard maximum (otherwise beads at every joint of the column). Billows: remember the two strongest - they
    // are united softly (only these two: many weak contributions outside the cloud must not add up to
    // single cloudlets)
    if (seg) sC = max(sC, s);
    else if (s > sA) { sB = sA; sA = s; }
    else if (s > sB) sB = s;
    if (isCloud) { gSCl = max(gSCl, s); gYC = max(gYC, yc * saturate(s * 3.0 + 0.6)); } else gSCo = max(gSCo, s);
    if (s > best)
    {
        best = s;
        dens = lerp(ba.x, bb.x, t) * fw2;
        lumpW = lerp(ba.z, bb.z, t);
        jetW = lerp(ba.w, bb.w, t);
        youngW = isCloud ? 0.0 : lerp(ca.x, cb.x, t);   // the young channel of the cloud is its own weight (gYC), not the column pattern
        eroB = lerp(ca.y, cb.y, t);
        gSeg = seg ? 1.0 : 0.0;
        gCS = cs;
        cut = 1.0;
        if (ca.w >= 0.0)
        {
            // flat in the nozzle exit plane (normal = jet direction of the last segment of this chain)
            int k = (int)ca.w;
            float3 pe = _Pts[k].xyz;
            float3 nrm = normalize(_Pts[k - 1].xyz - pe);
            cut = saturate(dot(p - pe, nrm) / max(_Pts[k].w * 0.15, 0.02));
        }
    }
}

// Shape: 0 outside .. 1 in the core; only the preselected elements.
// light = 1: for shadow/ambient light without section crossfade (otherwise the end of each section looks freely lit -> bright cap)
float shapeAt(float3 p, float3 dw, float3 dwF, float3 dwc, float light, out float dens, out float lumpW, out float jetW, out float youngW, out float eroB, out float cut, out float gap)
{
    float best = -1.0;
    float sC = -1.0, sA = -1.0, sB = -1.0;
    gap = 1e9;
    gRLoc = 1e9;
    gSCl = -1.0; gSCo = -1.0;
    gYC = 0.0;
    gCS = 0.0;
    dens = 0.0;
    lumpW = 1.0;
    jetW = 0.0;
    youngW = 0.0;
    eroB = 0.0;
    cut = 1.0;
    int fin = (int)_FadeInSeg, fout = (int)_FadeOutSeg;
    uint4 m = light > 0.5 ? gMaskL : gMaskP;
    [loop] while (m.x != 0u)
    {
        int i = (int)firstbitlow(m.x);
        m.x &= m.x - 1u;
        elemAt(i, p, dw, dwF, dwc, light, fin, fout, best, sC, sA, sB, dens, lumpW, jetW, youngW, eroB, cut, gap);
    }
    [loop] while (m.y != 0u)
    {
        int i = 32 + (int)firstbitlow(m.y);
        m.y &= m.y - 1u;
        elemAt(i, p, dw, dwF, dwc, light, fin, fout, best, sC, sA, sB, dens, lumpW, jetW, youngW, eroB, cut, gap);
    }
    [loop] while (m.z != 0u)
    {
        int i = 64 + (int)firstbitlow(m.z);
        m.z &= m.z - 1u;
        elemAt(i, p, dw, dwF, dwc, light, fin, fout, best, sC, sA, sB, dens, lumpW, jetW, youngW, eroB, cut, gap);
    }
    [loop] while (m.w != 0u)
    {
        int i = 96 + (int)firstbitlow(m.w);
        m.w &= m.w - 1u;
        elemAt(i, p, dw, dwF, dwc, light, fin, fout, best, sC, sA, sB, dens, lumpW, jetW, youngW, eroB, cut, gap);
    }
    // billows united softly with each other and with the column (the bonus stays limited)
    float kk = max(_SmoothK, 1e-3);
    return smaxK(sC, smaxK(sA, sB, kk), kk);
}

// Noise in noise space qq: coarse billows (lump) and fine structure (n). Tiles with period 50 per axis.
void noiseQ(float3 qq, float3 osc, out float lump, out float n)
{
    float3 q0 = qq * 0.4 + _NoiseOffset * 0.5;
    lump = PFX_NOISE(q0).r * 0.66 + PFX_NOISE(q0 * 2.3 + 0.5).r * 0.26
         + PFX_NOISE(q0 * 5.1 + 0.9).r * 0.08;
    float3 q = qq + _NoiseOffset;
    n = PFX_NOISE(q + osc * 0.35).r * 0.75
      + PFX_NOISE(q * 2.3 + 0.31 - osc * 0.5).r * 0.25;
}

// Boiling of the jet: the pattern streams away from the nozzle (_JetPhase) and churns at the same time. Two layers drift
// through the noise across the flow and fade in turns (triangle weights that add up to 1: a layer jumps back only while
// it is invisible), so lumps form and dissolve instead of only moving along. The mix keeps the contrast of one layer.
void boilLayers(out float3 o0, out float3 o1, out float w0, out float w1)
{
    float bt = _PFXTime * 2.2;                                  // cycles per second
    float f0 = frac(bt), f1 = frac(bt + 0.5);
    float3 dr = float3(0.53, -0.29, 0.79) * (1.6 * _Boil);      // drift per cycle (noise units)
    o0 = dr * f0;
    o1 = dr * f1 + float3(7.3, 2.9, 5.1);
    w0 = 1.0 - abs(2.0 * f0 - 1.0);
    w1 = 1.0 - w0;
}
float boilMix(float a, float b, float w0, float w1) { return 0.5 + (w0 * a + w1 * b - 0.5) / sqrt(max(w0 * w0 + w1 * w1, 1e-4)); }

// noiseQ for the jet: coarse billows and fine structure, both boiling
void jetNoiseQ(float3 qq, out float lump, out float n)
{
    float3 o0, o1;
    float w0, w1, lA, nA, lB, nB;
    boilLayers(o0, o1, w0, w1);
    noiseQ(qq + o0 * 2.5, 0, lA, nA);   // x2.5: the coarse billows (at 0.4 of the frequency) drift as far as the fine pattern
    noiseQ(qq + o1 * 2.5, 0, lB, nB);
    lump = boilMix(lA, lB, w0, w1);
    n = boilMix(nA, nB, w0, w1);
}

// Share of the ground cloud at a point (soft, spatial - no seam between column and cloud): there a noise
// that matches the size of the billows (otherwise the fine column pattern breaks the large billows into small shreds)
float cloudW(float3 p)
{
    if (_CloudP.z < 0.5) return 0.0;
    float3 dv = p - _CloudC.xyz;
    float vz = dot(dv, _Up);
    float hz = length(dv - _Up * vz);
    float e = max(hz / _CloudC.w, vz / _CloudP.x);
    return 1.0 - smoothstep(0.85, 1.15, e);
}

// Ground cloud: space is displaced softly (one fetch = vector from R, G, B). This makes billow shapes, but - unlike
// added bulges - no detached cloudlets above the cloud. w = share of the cloud at this point
// dwF = the fine stage alone (m): young, small parcels get more of it (knobs matching their size)
float3 cloudWarp(float3 p, float w, out float lumpC, out float3 dwF)
{
    lumpC = _NoiseMean;
    dwF = 0;
    if (w <= 0.01) return 0;
    float3 q = ((p - _CloudC.xyz) * _CloudP.y + _CloudK) * 0.4 + _NoiseOffset * 0.5;
    float3 v = PFX_NOISE(q).rgb;
    // second, finer stage: medium-sized knobs (cauliflower) on the large billows - also without detached pieces
    float3 v2 = PFX_NOISE(q * 2.6 + 0.37).rgb;
    lumpC = v.r * 0.75 + v2.r * 0.25;
    float A = _CloudP.w * w;
    dwF = (v2 - _NoiseMean) * A;
    return ((v - _NoiseMean) + (v2 - _NoiseMean) * 0.3) * A;
}

// Column in cloud style: displacement field from the column pattern - the same fetches as its coarse billows (costs hardly
// more). Unit ~+-0.5, per element times the radius at that point x _ColWarp. Reuse vA, vB for the billows
float3 colWarp(float3 p, out float3 vA, out float3 vB)
{
    float3 q0 = ((p - _NoiseOrigin) * _NoiseScale + _NoiseK) * 0.4 + _NoiseOffset * 0.5;
    vA = PFX_NOISE(q0).rgb;
    vB = PFX_NOISE(q0 * 2.3 + 0.5).rgb;
    return (vA - _NoiseMean) + (vB - _NoiseMean) * 0.3;
}

// fine structure (erosion) of the ground cloud
float cloudN(float3 qq)
{
    float3 q = qq + _NoiseOffset;
    return PFX_NOISE(q).r * 0.75 + PFX_NOISE(q * 2.3 + 0.31).r * 0.25;
}

// density; nOut = noise at this point (for the hot spots in the glowing jet)
float densityN(float3 p, out float nOut, out float gap)
{
    nOut = 0.5;
    float wc0 = cloudW(p);
    float lumpC;
    float3 dwF;
    float3 dw = cloudWarp(p, wc0, lumpC, dwF);
    float3 cvA = 0, cvB = 0, dwc = 0;
    if (_ColStyle > 0.5) dwc = colWarp(p, cvA, cvB);
    float dens, lumpW, jetW, youngW, eroB, cut;
    float s = shapeAt(p, dw, dwF, dwc, 0.0, dens, lumpW, jetW, youngW, eroB, cut, gap);
    float la = _Lumpy * lumpW;
    if (s <= -la * 0.5 || dens <= 0.0 || cut <= 0.0) return 0.0;
    // Eddy size grows away from the nozzle: jet (fine, streaming) -> young smoke (medium) -> old column (large, calm).
    // Column in cloud style: hardly any fine young pattern (that gave the many small shreds)
    float wJ = saturate(jetW);
    float wC = (1.0 - wJ) * wc0 * smoothstep(-0.12, 0.12, gSCl - gSCo);
    gWC = wC;
    float wY = (1.0 - wJ - wC) * saturate(youngW) * (1.0 - 0.75 * gCS);
    float wB = 1.0 - wJ - wC - wY;
    float lump = 0.0, n = 0.0, wSum = 0.0, w2 = 0.0;
    float l1, n1;
    if (wB > 0.01)
    {
        if (_ColStyle > 0.5)
        {
            // coarse billows from the fetches already made for the displacement, third stage and fine structure as in noiseQ
            float3 qq = (p - _NoiseOrigin) * _NoiseScale + _NoiseK;
            l1 = cvA.r * 0.66 + cvB.r * 0.26 + PFX_NOISE((qq * 0.4 + _NoiseOffset * 0.5) * 5.1 + 0.9).r * 0.08;
            float3 q = qq + _NoiseOffset;
            n1 = PFX_NOISE(q).r * 0.75 + PFX_NOISE(q * 2.3 + 0.31).r * 0.25;
        }
        else noiseQ((p - _NoiseOrigin) * _NoiseScale + _NoiseK, 0, l1, n1);
        lump += wB * l1; n += wB * n1; wSum += wB; w2 += wB * wB;
    }
    if (wY > 0.01) { noiseQ((p - _NoiseOrigin) * _YoungScale + _NoiseKY + 17.3, 0, l1, n1); lump += wY * l1; n += wY * n1; wSum += wY; w2 += wY * wY; }
    if (wC > 0.01)
    {
        float3 qc = (p - _CloudC.xyz) * _CloudP.y + _CloudK;
        n1 = cloudN(qc);
        // young parcels: finer edge (the eddies are still small), faded in softly over their shape
        if (_CloudYoung > 0.5 && gYC > 0.01) n1 = lerp(n1, cloudN(qc * 2.4 + 0.53), gYC * 0.75);
        lump += wC * lumpC; n += wC * n1; wSum += wC; w2 += wC * wC;
    }
    if (wJ > 0.01)
    {
        jetNoiseQ((p - _JetOrigin) * _JetScale - _JetPhase, l1, n1);
        lump += wJ * l1; n += wJ * n1; wSum += wJ; w2 += wJ * wJ;
    }
    // mixed patterns: restore the contrast (otherwise the transition becomes smooth and washed out)
    float kc = wSum / sqrt(max(w2, 1e-4));
    lump = saturate(0.5 + (lump / max(wSum, 1e-4) - 0.5) * kc);
    n = saturate(0.5 + (n / max(wSum, 1e-4) - 0.5) * kc);
    nOut = saturate(lump * 0.6 + n * 0.4);
    // bulges far outside the billows fade out in the ground cloud: otherwise single small cloudlets appear above the cloud
    // in the ground cloud (and the column in cloud style) hardly any added bulges (the shape comes from the displacement), and only
    // near the surface
    float wS = max(wC, gCS);
    s += (lump - 0.5) * la * lerp(1.0, 0.15 * smoothstep(-0.4, -0.02, s), wS);
    if (s <= 0.0) return 0.0;
    float shape = saturate(s * 2.0);
    // edge: narrower in the ground cloud (relative to the billow radius) - otherwise the edges of large billows are metres wide and blurred
    float d = smoothstep(0.0, lerp(0.18, 0.08, max(wC, 0.8 * gCS)), shape - (1.0 - n) * (_Erosion + eroB));
    return d * dens * cut;
}

float densityAt(float3 p) { float n, g; return densityN(p, n, g); }

// Density for light and shadow: without section crossfade, only the coarse billows, soft (no threshold:
// otherwise the edges of the shadow samples show up as fine lines on the cloud)
float densityLight(float3 p)
{
    float wc = cloudW(p);
    float lumpC;
    float3 dwF;
    float3 dw = cloudWarp(p, wc, lumpC, dwF);
    float3 cvA = 0, cvB = 0, dwc = 0;
    if (_ColStyle > 0.5) dwc = colWarp(p, cvA, cvB);
    float dens, lumpW, jetW, youngW, eroB, cut, gap;
    float s = shapeAt(p, dw, dwF, dwc, 1.0, dens, lumpW, jetW, youngW, eroB, cut, gap);
    float la = _Lumpy * lumpW;
    if (s <= -la * 0.5 || dens <= 0.0 || cut <= 0.0) return 0.0;
    float lump = 0.04;
    if (wc < 0.99)
    {
        if (_ColStyle > 0.5) lump += (1.0 - wc) * (cvA.r * 0.66 + cvB.r * 0.26);
        else
        {
            float3 q0 = ((p - _NoiseOrigin) * _NoiseScale + _NoiseK) * 0.4 + _NoiseOffset * 0.5;
            lump += (1.0 - wc) * (PFX_NOISE(q0).r * 0.66 + PFX_NOISE(q0 * 2.3 + 0.5).r * 0.26);
        }
    }
    lump += wc * lumpC * 0.92;
    s += (lump - 0.5) * la * (1.0 - 0.85 * max(wc, gCS));
    if (s <= 0.0) return 0.0;
    return smoothstep(0.0, 0.5, s) * (1.0 - 0.6 * saturate(eroB)) * dens * cut;
}

#define HEAT_U 1.8   // the heat glow reaches this far (x flame length); marchFrag's flame capsule and the plugin's box follow it
// Heat of the exhaust (0..1): white-hot at the nozzle, cools along the jet and outward.
// The dense smoke there glows itself (glowing fog), then it turns into white smoke.
float heatAt(float3 p)
{
    float h = 0.0;
    int nf = (int)_FlameN;
    [loop] for (int i = 0; i < nf; i++)
    {
        float3 A = _FlA[i].xyz;
        float3 ax = _FlB[i].xyz - A;
        float L2 = max(dot(ax, ax), 1e-4);
        float u = dot(p - A, ax) / L2;
        if (u <= -0.02 || u >= HEAT_U) continue;
        float R = _FlA[i].w;
        float rho = length(p - A - ax * saturate(u));
        float wI = _FlScale.z;                      // long, blazing jet on the ground
        float rf = R * (1.0 + (1.0 + 2.2 * wI + 1.8 * _FlScale.w) * saturate(u));   // the hot region widens with the jet (more in thin air)
        // the glow fades out gradually far beyond the flame tip (no edge between the glowing jet and the smoke); the orange
        // zone reaches well into the smoke behind the flame
        float along = 1.0 - smoothstep(0.2 + 0.3 * wI, HEAT_U - 0.05, u);
        float radial = 1.0 - smoothstep(0.6, 1.5, rho / rf);
        h = max(h, along * radial);
    }
    return h;
}

float3 fireColor(float h)
{
    // solid-fuel flame: white core, yellow, orange towards the cool edge and the end
    // (cream rather than saturated yellow: the SRB exhaust in the photos; TUFX saturates it further)
    float3 c = lerp(float3(0.9, 0.42, 0.1), float3(1.0, 0.72, 0.38), saturate(h * 2.5));
    c = lerp(c, float3(1.0, 0.88, 0.66), saturate((h - 0.45) * 3.0));
    return lerp(c, float3(1.0, 0.97, 0.9), saturate((h - 0.8) * 4.0));
}

// Fire jet: glowing core right out of the nozzle, a churning mass of hot and cooler cells. em = emission per m,
// sig = extinction per m
void flameAt(float3 p, out float3 em, out float sig)
{
    em = 0;
    sig = 0;
    int nf = (int)_FlameN;
    float nn = -1.0;   // the boiling cell pattern, fetched once at the first flame that needs it (shared by all flames:
                       // the jet's pattern, a little finer and stretched along the flow)
    [loop] for (int i = 0; i < nf; i++)
    {
        float3 A = _FlA[i].xyz;
        float3 ax = _FlB[i].xyz - A;
        float L2 = max(dot(ax, ax), 1e-4);
        float u = dot(p - A, ax) / L2;
        if (u <= 0.0 || u >= 1.25) continue;
        float R = _FlA[i].w;
        float3 rv = p - A - ax * u;
        float rho = length(rv);
        // as wide as the nozzle exit, then a widening cone that runs out into the column head (no candle-like tip: the
        // flame dissolves into the glowing smoke). On the ground (wI) wider and longer blazing, like the fire jet of the
        // Shuttle boosters at launch
        float wI = _FlScale.z;
        float rf = R * (1.05 + (0.8 + 3.2 * wI + 1.8 * _FlScale.w) * u);   // _FlScale.w: the exhaust expands in thin air
        if (rho >= rf * 1.45) continue;
        if (nn < 0.0)
        {
            float3 dax = ax / sqrt(L2);
            float3 q = (p - _JetOrigin) * (_JetScale * 0.9) - _JetPhase * 0.9 - dax * (dot(p - _JetOrigin, dax) * _JetScale * 0.3) + _NoiseOffset;
            float3 o0, o1;
            float b0, b1;
            boilLayers(o0, o1, b0, b1);
            nn = boilMix(PFX_NOISE(q + o0).r, PFX_NOISE(q + o1).r, b0, b1) * 0.65 + PFX_NOISE(q * 2.1 + 0.37).r * 0.35;
        }
        float c = 1.0 - rho / rf;
        // in thin air the expanded exhaust is smooth and glows evenly (the photos high up show a bright, smooth fan): the
        // boiling cells fade out with the expansion (there they looked like dirt)
        float cellK = 1.0 - 0.45 * saturate(_FlScale.w * 0.5);
        float f = smoothstep(0.0, 0.4, c + (nn - 0.5) * 0.7 * cellK);   // full width from the nozzle exit on
        // run-in of a few cm (not a share of the length); fades out over the second half and beyond the nominal tip
        float along = smoothstep(0.0, 0.08 * R * rsqrt(L2), u) * (1.0 - smoothstep(0.25 + 0.25 * nn + 0.2 * wI, 1.2, u));
        float k = f * along;
        if (k <= 0.0) continue;
        // white-hot at the nozzle, yellow, orange towards the end: the colour runs on into the glowing smoke of the column head
        // (in thin air it stays hot along the whole fan: white-yellow instead of a dull orange-brown)
        float temp = saturate((0.6 + 0.55 * c + (nn - 0.5) * 0.8 * cellK) * (1.0 - max(0.75 - 0.2 * wI - 0.15 * _FlScale.w, 0.25) * u));
        float s = k * 1.3 / rf;
        sig += s * _FlOpacity;   // the emission stays (an optically thin flame shows all of it)
        em += fireColor(temp) * (s * _FlB[i].w * (0.15 + 0.85 * temp * temp));   // hot cells brighter than cool ones
    }
}
// ---------- voxel grids (renderer v2) ----------
// Per volume the compute shader PlumeFXVoxel bakes the coarse smoke into grids over the box (box space _BoxMin.._BoxMax):
//   A: x shape value s (elements + coarse billows; > 0 inside), y density weight, z extra erosion, w edge style
//      (cloud: narrow edge), B: x share of the cloud noise, y of the young noise, z of the jet noise, w young cloud parcels,
//   L: x sun transmittance, y multiple scattering, z ambient occlusion.
// The ray march adds the fine structure (erosion noise) per sample; the grid only carries shapes of a few cells and up.
Texture3D<float4> _GridA, _GridB, _GridL;
Texture3D<float> _GridC;   // coarse occupancy (blocks of 8x8x8 cells): largest shape value, -1 = no smoke
// jet grid: the region of the narrow jet at the nozzle (_FineA/_FineB/_FineR) baked finely, in a box along the jet axis
// (corner _JetO, edges along the axes; _JetUi/_JetVi/_JetWi = edge / length^2: dot(p - _JetO, _JetUi) = 0..1), layout as A and B
Texture3D<float4> _JetA, _JetB;
float3 _JetO, _JetUi, _JetVi, _JetWi;
SamplerState pfx_linear_clamp_sampler;
float3 _BoxInv;    // box -> grid coordinates: 1 / box size (m) x the part of the grids the bake used
float3 _GridMaxUV; // grid coordinates of the centre of the last used cell: reads stop there (as the clamp at the edge of a
                   // grid of the used size; the rest of a larger grid holds old data)
#define MAXGLOW 8
float4 _Glow[MAXGLOW];   // firelight of the flames and of the jet's impact on the ground: xyz start, w strength
float4 _GlowB[MAXGLOW];  // xyz end, w radius
float3 _GlowColor;

// firelight at p: line sources, inverse-square falloff outside their core radius (a flame lights the whole cloud around
// it at night); toG = vector to the nearest point of the strongest source (for its shadow). Baked into grid L (w).
float glowAt(float3 p, out float3 toG)
{
    float I = 0.0, best = 0.0;
    toG = float3(0.0, 1.0, 0.0);
    [unroll] for (int g = 0; g < MAXGLOW; g++)
    {
        float3 ga = _Glow[g].xyz, sg = _GlowB[g].xyz - ga;
        float tg = saturate(dot(p - ga, sg) / max(dot(sg, sg), 1e-4));
        float3 dv = p - (ga + sg * tg);
        float r = _GlowB[g].w;
        float q = 1.0 + dot(dv, dv) / (r * r);
        float i = _Glow[g].w / q;
        I += i;
        if (i > best) { best = i; toG = -dv; }
    }
    return I;
}
float3 _CoarseN;   // blocks of the coarse grid
float3 _BlockSize; // size of a block (m, box space)

float3 gridUV(float3 p) { return min((p - _BoxMin) * _BoxInv, _GridMaxUV); }
float4 gridA(float3 p) { return _GridA.SampleLevel(pfx_linear_clamp_sampler, gridUV(p), 0); }

// coarse part of the density at p (box space), for baking: everything of densityN except the fine erosion noise
void coarseAt(float3 p, out float4 A, out float4 B)
{
    B = 0;
    float wc0 = cloudW(p);
    float lumpC;
    float3 dwF;
    float3 dw = cloudWarp(p, wc0, lumpC, dwF);
    float3 cvA = 0, cvB = 0, dwc = 0;
    if (_ColStyle > 0.5) dwc = colWarp(p, cvA, cvB);
    float dens, lumpW, jetW, youngW, eroB, cut, gap;
    float s = shapeAt(p, dw, dwF, dwc, 0.0, dens, lumpW, jetW, youngW, eroB, cut, gap);
    float la = _Lumpy * lumpW;
    A = float4(min(s, -0.01), 0.0, 0.0, 0.0);
    if (s <= -la * 0.5 || dens <= 0.0 || cut <= 0.0) return;
    float wJ = saturate(jetW);
    float wC = (1.0 - wJ) * wc0 * smoothstep(-0.12, 0.12, gSCl - gSCo);
    float wY = (1.0 - wJ - wC) * saturate(youngW) * (1.0 - 0.75 * gCS);
    float wB = 1.0 - wJ - wC - wY;
    float lump = 0.0, wSum = 0.0, w2 = 0.0, l1, n1;
    if (wB > 0.01)
    {
        if (_ColStyle > 0.5)
        {
            float3 qq = (p - _NoiseOrigin) * _NoiseScale + _NoiseK;
            l1 = cvA.r * 0.66 + cvB.r * 0.26 + PFX_NOISE((qq * 0.4 + _NoiseOffset * 0.5) * 5.1 + 0.9).r * 0.08;
        }
        else noiseQ((p - _NoiseOrigin) * _NoiseScale + _NoiseK, 0, l1, n1);
        lump += wB * l1; wSum += wB; w2 += wB * wB;
    }
    if (wY > 0.01) { noiseQ((p - _NoiseOrigin) * _YoungScale + _NoiseKY + 17.3, 0, l1, n1); lump += wY * l1; wSum += wY; w2 += wY * wY; }
    if (wC > 0.01) { lump += wC * lumpC; wSum += wC; w2 += wC * wC; }
    if (wJ > 0.01)
    {
        jetNoiseQ((p - _JetOrigin) * _JetScale - _JetPhase, l1, n1);
        lump += wJ * l1; wSum += wJ; w2 += wJ * wJ;
    }
    float kc = wSum / sqrt(max(w2, 1e-4));
    lump = saturate(0.5 + (lump / max(wSum, 1e-4) - 0.5) * kc);
    float wS = max(wC, gCS);
    s += (lump - 0.5) * la * lerp(1.0, 0.15 * smoothstep(-0.4, -0.02, s), wS);
    A = float4(s, dens * cut, eroB, max(wC, 0.8 * gCS));
    B = float4(wC, wY, wJ, gYC);
}

// density from the grids plus the fine erosion noise of the noise domains present at p (ray march).
// foot = metres covered by one pixel at p: the noise is read from the mip level that matches (64 texels per noise unit),
// so the fine structure fades out smoothly where a pixel cannot resolve it instead of sparkling
float noiseLod(float foot, float k) { return log2(max(foot * k * 64.0, 1.0)); }
// second octave only while a pixel can still resolve it (further away it filters out to the mean anyway)
float noiseN2(float3 q, float l) { return PFX_NOISE_LOD(q, l).r * 0.75 + (l < 1.0 ? PFX_NOISE_LOD(q * 2.3 + 0.31, l + 1.2).r : _NoiseMean) * 0.25; }

// the part per sample: the fine erosion noise of the noise domains present (shares from grid B) on the shape from grid A
float densityAB(float4 A, float4 B, float3 p, float foot, out float nOut, out float jOut)
{
    float wC = B.x, wY = B.y, wJ = B.z, wB = saturate(1.0 - wC - wY - wJ);
    jOut = wJ;
    if (abs(_PFXDebug - 8.0) < 0.5) { wC = 0.0; wY = 0.0; wJ = 0.0; wB = 0.0; }
    float n = 0.0, wSum = 0.0, w2 = 0.0, n1;
    if (wB > 0.01)
    {
        n1 = noiseN2((p - _NoiseOrigin) * _NoiseScale + _NoiseK + _NoiseOffset, noiseLod(foot, _NoiseScale));
        n += wB * n1; wSum += wB; w2 += wB * wB;
    }
    if (wY > 0.01)
    {
        n1 = noiseN2((p - _NoiseOrigin) * _YoungScale + _NoiseKY + 17.3 + _NoiseOffset, noiseLod(foot, _YoungScale));
        n += wY * n1; wSum += wY; w2 += wY * wY;
    }
    if (wC > 0.01)
    {
        float3 qc = (p - _CloudC.xyz) * _CloudP.y + _CloudK;
        float lc = noiseLod(foot, _CloudP.y);
        n1 = noiseN2(qc + _NoiseOffset, lc);
        // small billows on the billows: a third octave while a pixel can resolve it
        if (lc < 0.6) n1 = lerp(n1, PFX_NOISE_LOD(qc * 5.3 + 0.71 + _NoiseOffset, lc + 2.4).r, 0.18 * (1.0 - lc / 0.6));
        if (_CloudYoung > 0.5 && B.w > 0.01) n1 = lerp(n1, noiseN2(qc * 2.4 + 0.53 + _NoiseOffset, lc + 1.26), B.w * 0.75);
        n += wC * n1; wSum += wC; w2 += wC * wC;
    }
    if (wJ > 0.01)
    {
        float3 q = (p - _JetOrigin) * _JetScale - _JetPhase + _NoiseOffset;
        float lj = noiseLod(foot, _JetScale);
        float3 o0, o1;
        float b0, b1;
        boilLayers(o0, o1, b0, b1);
        // the coarse octave boils, the fine one (a quarter) only streams: three fetches instead of four
        n1 = boilMix(PFX_NOISE_LOD(q + o0, lj).r, PFX_NOISE_LOD(q + o1, lj).r, b0, b1) * 0.75 + PFX_NOISE_LOD(q * 2.3 + 0.31, lj + 1.2).r * 0.25;
        n += wJ * n1; wSum += wJ; w2 += wJ * wJ;
    }
    float kc = wSum / sqrt(max(w2, 1e-4));
    n = saturate(0.5 + (n / max(wSum, 1e-4) - 0.5) * kc);
    nOut = n;
    float shape = saturate(A.x * 2.0);
    return smoothstep(0.0, lerp(0.18, 0.08, A.w), shape - (1.0 - n) * (_Erosion + A.z)) * A.y;
}

float densityGrid(float3 p, float foot, out float nOut, out float sOut, out float jOut)
{
    nOut = 0.5;
    jOut = 0.0;
    float3 uvw = gridUV(p);
    float4 A = _GridA.SampleLevel(pfx_linear_clamp_sampler, uvw, 0);
    sOut = A.y > 0.0 ? A.x : -1.0;   // shape value: close to the smoke above about -0.2 (step control)
    if (A.x <= 0.0 || A.y <= 0.0) return 0.0;
    // debugging (cost analysis): 10 = grid A only, 8 = without the noise fetches
    if (abs(_PFXDebug - 10.0) < 0.5) return smoothstep(0.0, 0.15, saturate(A.x * 2.0) - 0.5 * _Erosion) * A.y;
    float4 B = _GridB.SampleLevel(pfx_linear_clamp_sampler, uvw, 0);
    return densityAB(A, B, p, foot, nOut, jOut);
}

// the same from the jet grid (region of the narrow jet at the nozzle)
float densityJet(float3 p, float foot, out float nOut, out float sOut, out float jOut)
{
    nOut = 0.5;
    jOut = 0.0;
    float3 d = p - _JetO;
    float3 uvw = float3(dot(d, _JetUi), dot(d, _JetVi), dot(d, _JetWi));
    float4 A = _JetA.SampleLevel(pfx_linear_clamp_sampler, uvw, 0);
    sOut = A.y > 0.0 ? A.x : -1.0;
    if (A.x <= 0.0 || A.y <= 0.0) return 0.0;
    float4 B = _JetB.SampleLevel(pfx_linear_clamp_sampler, uvw, 0);
    return densityAB(A, B, p, foot, nOut, jOut);
}

// density for light and shadow from grid A: soft, without the erosion threshold (as densityLight)
float densLightGrid(float3 p)
{
    float4 A = gridA(p);
    return smoothstep(0.0, 0.5, A.x) * (1.0 - 0.6 * saturate(A.z)) * A.y;
}

#endif
