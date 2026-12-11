// PlumeFX - volumetric smoke and fire jet (ray marching)
// One volume = a box that hangs on the celestial body. Everything is computed in "box space": axes of the celestial body,
// origin at the box centre, metres. Inside are up to 128 points as freely combined elements: chains (capsules between
// linked points: smoke column, exhaust jets per booster) and single spheres (billows of the ground cloud). Everything that
// overlaps (column foot, jets, ground cloud) lies in the same volume and is computed in ONE pass.
// Density: shape (distance to the capsule) bulged with coarse noise (billows) and eroded with fine noise (edge).
// Renderer v2: the compute shader PlumeFXVoxel bakes the coarse density and the light of each volume into voxel grids
// whenever the volume is updated; the ray march here samples them and only adds the fine erosion noise per sample.
// The narrow jet right at the nozzle (_FineA/_FineB/_FineR) has a fine grid of its own along the jet axis (jet grid).
// Exhaust jet at the nozzle: fine noise that sticks to the nozzle and streams away from it; jet chains end flat in the nozzle exit plane.
// Fire jet: glowing core per nozzle (emission + absorption), plus glowing smoke (heat field) right behind the nozzle.
// Light: Beer-Lambert, shadow ray towards the sun, multiple scattering, Henyey-Greenstein, sky light, firelight of the flame.
// Drawing: the plugin renders pass 0 (and pass 2 for the rays near jet and flames) per volume over the volume's screen
// rectangle into a buffer of reduced resolution (command buffer on the camera, DrawProcedural); the ray comes from the
// camera, the box from _PFXW2O. Second target: where along the ray the smoke shows (depth for the temporal history).
// Temporal: the lean pass takes larger steps, offset per pixel and frame; PlumeFX/Composite averages the frames
// (reprojected history) and blends the result onto the image.
// Second pass: ShadowCaster (the volume's MeshRenderer, shadows only) - the smoke casts shadows on terrain and vessels.
Shader "PlumeFX/Smoke"
{
    Properties
    {
        _NoiseTex ("Noise", 3D) = "white" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"
    sampler3D _NoiseTex;
    #define PFX_NOISE(q) tex3Dlod(_NoiseTex, float4((q), 0))
    #define PFX_NOISE_LOD(q, l) tex3Dlod(_NoiseTex, float4((q), (l)))
    #include "PlumeFXCommon.cginc"

        sampler2D _PFXDepth;   // scene depth at reduced resolution: linear eye depth (m), nearest of the pixel block
        float4x4 _PFXW2O;      // world -> object of this volume (set per volume and frame by the command buffer)
        float3 _PFXCamPos, _PFXCamRight, _PFXCamUp, _PFXCamFwd;
        float4 _PFXProj;       // camera ray from NDC: x 1/P00, y 1/P11, z P02, w P12
        float _PFXPix;         // size of a pixel of the small buffer per metre of distance (filtering of the fine noise)
        float3 _SunDir;
        float3 _SunColor;
        float3 _AmbientColor;
        float3 _BounceColor;   // light reflected from the sunlit ground
        float3 _SmokeColor;
        float _Steps;          // steps across the box (the base step; dense smoke is sampled finer)
        float _GridCell;       // smallest cell of the grids (m): steps not much finer than that outside the jet
        float _ShadowLen;
        float _UseDepth;
        float3 _FineA, _FineB; // region with fine steps and the exact density (narrow jet at the nozzle)
        float _FineR, _FineStep;
        float _FireFog;        // self-glow of the hot smoke at the nozzle
        float _Crevice;        // darkening of the crevices between the small lumps (0..1)
        float4 _PFXRect;       // screen rectangle of this volume (uv x0, y0, x1, y1): only these pixels are drawn
        float4 _PFXLowTS;      // small buffer: xy 1 / size, zw size
        float4 _PFXQuality;    // quality level: x step factor of the heavy pass, y most steps per ray, z stop when the
                               // transmittance falls below this (the frame waits for the longest rays: these bound them)
        float4 _PFXTemporal;   // x step factor of the lean pass in the smoke, y offset of this frame (golden-ratio sequence),
                               // z 1 + frame index 0..63 = temporal (samples offset per pixel and frame, averaged by the history; 0 = off),
                               // w step factor through air

        struct v2fq { float4 pos : SV_POSITION; };
        struct fout { float4 c : SV_Target0; float4 z : SV_Target1; };

        // two triangles over the volume's screen rectangle (DrawProcedural, 6 vertices). uv 0..1 from the bottom of the
        // image as in a Blit into a render texture (memory row 0 = uv.y 0); clip space directly, so flipped where the
        // texture origin is at the top (Direct3D, Metal, Vulkan)
        v2fq vertQ(uint id : SV_VertexID)
        {
            float2 c = float2((id == 1u || id == 2u || id == 4u) ? 1.0 : 0.0, (id == 2u || id == 4u || id == 5u) ? 1.0 : 0.0);
            float2 ndc = lerp(_PFXRect.xy, _PFXRect.zw, c) * 2.0 - 1.0;
            #if UNITY_UV_STARTS_AT_TOP
            ndc.y = -ndc.y;
            #endif
            v2fq o;
            o.pos = float4(ndc, 0.5, 1.0);
            return o;
        }

        float hg(float c, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / pow(max(1.0 + g2 - 2.0 * g * c, 1e-4), 1.5);
        }

        // fixed pixel pattern (no flicker from frame to frame)
        float ign(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }

        // distance from the axis of the fine region (the jet at the nozzle)
        float fineDist(float3 p)
        {
            float3 sg = _FineB - _FineA;
            float3 cp = _FineA + sg * saturate(dot(p - _FineA, sg) / max(dot(sg, sg), 1e-6));
            return length(p - cp);
        }

        // density at p: from the grids, near the nozzle exactly from the elements (soft transition)
        // density at p: from the volume's grids, near the nozzle from the fine jet grid (soft transition)
        // jw = share of the jet pattern at p (the exhaust right at the nozzle: it glows itself, the firelight around it is
        // meant for the smoke further out)
        float densAt(float3 p, float foot, bool fineRay, out float nn, out float fw, out float sg, out float jw)
        {
            fw = 0.0;
            sg = 1.0;
            if (fineRay) fw = 1.0 - smoothstep(_FineR, _FineR * 1.5 + 0.5, fineDist(p));
            float dG = 0.0, dA = 0.0, nG = 0.5, nA = 0.5, sJ = 1.0, jG = 0.0, jA = 0.0;
            if (fw < 1.0) dG = densityGrid(p, foot, nG, sg, jG);
            if (fw > 0.0) dA = densityJet(p, foot, nA, sJ, jA);
            nn = lerp(nG, nA, fw);
            jw = lerp(jG, jA, fw);
            return lerp(dG, dA, fw) * (abs(_PFXDebug - 20.0) < 0.5 ? 1.0 : secFade(p));   // crossfade with the neighbouring sections (not in the grids); debugging 20: off
        }

        // keep the part of the ray on the side of the plane through P that n points to
        void clipHalf(float3 ro, float3 rd, float3 P, float3 n, inout float t0, inout float t1)
        {
            float dn = dot(rd, n), o = dot(ro - P, n);
            if (abs(dn) < 1e-6) { if (o < 0.0) t1 = t0; return; }
            float th = -o / dn;
            if (dn > 0.0) t0 = max(t0, th); else t1 = min(t1, th);
        }

        // the part of the ray (o + t d, |d| = 1) inside the capsule around A-B with radius r (conservative: the caps are
        // treated as the cylinder extended by r); false if the ray misses it
        bool capsuleSpan(float3 o, float3 d, float3 A, float3 B, float r, out float t0, out float t1)
        {
            t0 = 1e9; t1 = -1e9;
            float3 ax = B - A;
            float L = length(ax);
            if (L < 1e-4) { ax = float3(0.0, 1.0, 0.0); L = 1e-4; }
            float3 u = ax / L;
            A -= u * r;           // extended by the cap radius
            L += 2.0 * r;
            float3 oa = o - A;
            float du = dot(d, u), ou = dot(oa, u);
            // infinite cylinder: |(oa + t d) - u (ou + t du)|^2 = r^2
            float3 dp = d - u * du, op = oa - u * ou;
            float a = dot(dp, dp), b = dot(dp, op), c = dot(op, op) - r * r;
            float ca0, ca1;
            if (a < 1e-6)
            {
                if (c > 0.0) return false;     // parallel to the axis and outside
                ca0 = -1e9; ca1 = 1e9;
            }
            else
            {
                float h = b * b - a * c;
                if (h < 0.0) return false;
                h = sqrt(h);
                ca0 = (-b - h) / a; ca1 = (-b + h) / a;
            }
            // slab between the two ends along the axis
            float sa0, sa1;
            if (abs(du) < 1e-6)
            {
                if (ou < 0.0 || ou > L) return false;
                sa0 = -1e9; sa1 = 1e9;
            }
            else
            {
                float s0 = -ou / du, s1 = (L - ou) / du;
                sa0 = min(s0, s1); sa1 = max(s0, s1);
            }
            t0 = max(ca0, sa0); t1 = min(ca1, sa1);
            return t1 > t0;
        }

        // heavy = false: pass 0, rays that pass neither the jet at the nozzle nor a flame - the grids only, a lean shader
        // (many pixels in flight); heavy = true: pass 2, the rest, with the exact jet and the flame. Every pixel takes one.
        fout marchFrag(float2 uv, float2 pix, const bool heavy)
        {
            fout o;
            if (abs(_PFXDebug - 7.0) < 0.5) discard;   // debugging: no ray march at all (cost of the other passes)
            // debugging: 16 lean pass only, 17 heavy pass only, 18 heavy only without the exact jet, 19 heavy only without the flame
            if (heavy ? abs(_PFXDebug - 16.0) < 0.5 : (_PFXDebug > 16.5 && _PFXDebug < 19.5)) discard;
            gW2O = _PFXW2O;
            // camera ray through this pixel (uv 0..1 from the bottom left, NDC -1..1)
            float2 ndc = uv * 2.0 - 1.0;
            float3 roW = _PFXCamPos;
            float3 rdW = normalize(_PFXCamFwd + _PFXCamRight * ((ndc.x + _PFXProj.z) * _PFXProj.x) + _PFXCamUp * ((ndc.y + _PFXProj.w) * _PFXProj.y));
            // compute in box space (the box hangs on the celestial body); distances along the ray stay the same
            float3 ro = toBox(roW);
            float3 rd = dirToBox(rdW);
            float2 th = boxHit(ro, rd);
            float tn = max(th.x, 0.0), tf = th.y;
            if (tf <= tn) discard;
            if (_UseDepth > 0.5)
            {
                float eye = tex2Dlod(_PFXDepth, float4(uv, 0.0, 0.0)).r;
                float sceneT = eye / max(dot(rdW, _PFXCamFwd), 1e-3);
                tf = min(tf, sceneT);
            }
            // beyond the segment shared with the neighbouring section nothing of this section shows (there it only has the
            // light context of its neighbour): the rays stop at the ends
            if (_SecFadeOutA.w > 1.5) clipHalf(ro, rd, _SecFadeOutB.xyz, _SecFadeOutA.xyz - _SecFadeOutB.xyz, tn, tf);
            if (_SecFadeInA.w > 1.5) clipHalf(ro, rd, _SecFadeInA.xyz, _SecFadeInB.xyz - _SecFadeInA.xyz, tn, tf);
            if (tf <= tn) discard;

            // where the ray may not jump over empty blocks: near the jet at the nozzle and the flames (they are not in the
            // grids, or only blurred); intervals along the ray from their bounding spheres. A ray that passes them is heavy.
            float tKeep0 = 1e9, tKeep1 = -1e9;
            bool fineHit = false;
            if (_FineR > 0.0)
            {
                float c0, c1;
                if (capsuleSpan(ro, rd, _FineA, _FineB, _FineR * 1.5 + 0.5, c0, c1))
                {
                    tKeep0 = c0; tKeep1 = c1;
                    fineHit = tKeep1 > tn && tKeep0 < tf;
                }
            }
            float tFl0 = 1e9, tFl1 = -1e9;   // the flames and the heat around them (u up to 1.2, 1.8 x the flame radius)
            int nfl = (int)_FlameN;
            [loop] for (int fi = 0; fi < nfl; fi++)
            {
                float3 A = _FlA[fi].xyz, B = _FlB[fi].xyz;
                // the flame and the glowing smoke around it (heatAt: up to HEAT_U x the flame length, 1.5 x its widening radius)
                float wI = _FlScale.z;
                float wX = _FlScale.w;
                float rf = max(_FlA[fi].w * (1.05 + (0.8 + 3.2 * wI + 1.8 * wX) * 1.25) * 1.45, _FlA[fi].w * (1.0 + (1.0 + 2.2 * wI + 1.8 * wX)) * 1.5) + 0.5;
                float c0, c1;
                if (capsuleSpan(ro, rd, A, A + (B - A) * HEAT_U, rf, c0, c1)) { tFl0 = min(tFl0, c0); tFl1 = max(tFl1, c1); }
            }
            bool flameHit = tFl1 > tn && tFl0 < tf;
            if (heavy != ((fineHit || flameHit) && abs(_PFXDebug - 22.0) > 0.5)) discard;   // debugging 22: every ray lean
            if (abs(_PFXDebug - 11.0) < 0.5)   // debugging: which pass
            {
                o.c = heavy ? float4(1.0, 0.0, 0.0, 1.0) : float4(0.0, 1.0, 0.0, 1.0);
                o.z = float4(0.0, 1.0, 0.0, 1.0);
                return o;
            }
            tKeep0 = min(tKeep0, tFl0);
            tKeep1 = max(tKeep1, tFl1);
            // the jet at the nozzle from the jet grid
            bool fineRay = heavy && fineHit && abs(_PFXDebug - 18.0) > 0.5;

            // temporal (lean pass): larger steps, the samples offset per pixel and frame - the history averages them to the
            // fine result (stratified over the frames); the heavy pass (jet, flame) keeps the fine steps and no history
            bool tempo = !heavy && _PFXTemporal.z > 0.5;
            float K = tempo ? _PFXTemporal.x : max(_PFXQuality.x, 1.0);
            float maxIt = _PFXQuality.y > 0.0 ? _PFXQuality.y : 320.0;
            float tStop = max(_PFXQuality.z, 0.02);
            float len = tf - tn;
            float baseStep = max(len / _Steps, _GridCell * 0.6) * (tempo ? _PFXTemporal.w : 1.0);   // through empty air
            float nearStep = min(baseStep, _GridCell * 0.35 * K);  // close to and inside the smoke (surface, erosion)
            float cosT = dot(rd, _SunDir);
            float phase = (hg(cosT, 0.3) * 0.6 + hg(cosT, -0.2) * 0.4) * 0.8;

            float T = 1.0;
            float3 Ls = 0;     // scattered light (smoke)
            float3 Le = 0;     // emission (flame)
            float zAcc = 0.0, wAcc = 0.0;   // where along the ray the smoke shows (reprojection of the history)
            // without temporal no per-pixel offset of the start: at reduced resolution it shows as grain (the entry search
            // keeps the surface free of terraces); only the first sample behind the surface is offset a little.
            // Temporal: the offset changes every frame (interleaved gradient noise) and the history averages it.
            // (per pixel a golden-ratio sequence over the frames: a few frames already cover the step evenly - the diagonal
            // shift of the pattern left a grain in thin haze around the camera)
            float jit = abs(_PFXDebug - 2.0) < 0.5 ? 0.5 : (tempo ? frac(ign(pix + 5.588238 * (_PFXTemporal.z - 1.0)) + _PFXTemporal.y) : ign(pix));
            float st = baseStep;
            float t = tn + st * (tempo ? jit : 0.5);
            // sideways towards the camera (sky light on the side facing the viewer), horizontal
            float3 sideDir = -rd - _Up * dot(-rd, _Up);
            float sideL = length(sideDir);
            sideDir = sideL > 1e-3 ? sideDir / sideL : _Up;
            float tPrev = tn;
            float wasEmpty = 1.0;
            float nIt = 0.0, nLit = 0.0;   // debugging (6): steps and lit samples per pixel
            float nIn = 0.0;               // steps inside the shape so far: they grow (bounded work in long thin smoke)
            if (abs(_PFXDebug - 13.0) < 0.5)   // debugging 13: set-up only, no loop
            {
                o.c = float4(0.5, 0.5, 0.5, 0.5);
                o.z = float4(0.0, 1.0, 0.0, 0.5);
                return o;
            }
            [loop] for (int k = 0; k < 320; k++)
            {
                if ((float)k >= maxIt) break;
                if (t >= tf) break;
                nIt += 1.0;
                float3 p = ro + rd * t;
                // outside the smoke: jump over blocks of the coarse grid that hold no smoke (to the exit of the block)
                if (wasEmpty > 0.5 && (t < tKeep0 || t > tKeep1) && abs(_PFXDebug - 14.0) > 0.5)   // debugging 14: no skipping
                {
                    float3 bf = (p - _BoxMin) / _BlockSize;
                    int3 b = clamp((int3)floor(bf), int3(0, 0, 0), (int3)_CoarseN - 1);
                    if (_GridC.Load(int4(b, 0)) <= -0.05)
                    {
                        float3 bmin = _BoxMin + (float3)b * _BlockSize;
                        float3 bmax = bmin + _BlockSize;
                        float3 inv = 1.0 / (abs(rd) > 1e-6 ? rd : (rd >= 0.0 ? 1e-6 : -1e-6));
                        float3 tb = ((rd > 0.0 ? bmax : bmin) - p) * inv;
                        float te = max(min(tb.x, min(tb.y, tb.z)), 0.0) + 0.02;
                        float tn2 = t + te;
                        // do not jump past the start of the region near the jet/flames
                        if (t < tKeep0 && tn2 > tKeep0) tn2 = tKeep0;
                        tPrev = tn2;
                        t = tn2;
                        continue;
                    }
                }
                float nn, fw;
                float foot = t * _PFXPix;   // metres covered by this pixel at the sample
                float sg;
                float d = 0.0;
                nn = 0.5; fw = 0.0; sg = -1.0;
                float jw = 0.0;
                if (abs(_PFXDebug - 12.0) > 0.5) d = densAt(p, foot, fineRay, nn, fw, sg, jw);   // debugging 12: no density at all (cost of the loop)
                if (d > 0.002 && wasEmpty > 0.5 && k > 0 && abs(_PFXDebug - 3.0) > 0.5)
                {
                    // search the entry into the smoke: otherwise the steps show up as terraces on the surface
                    float a0 = tPrev, a1 = t;
                    [loop] for (int bs = 0; bs < 3; bs++)
                    {
                        float tm = 0.5 * (a0 + a1);
                        float n2, f2;
                        float s2;
                        float j2;
                        if (densAt(ro + rd * tm, foot, fineRay, n2, f2, s2, j2) > 0.002) a1 = tm; else a0 = tm;
                    }
                    // first sample behind the surface slightly offset per pixel (no contour lines); temporal: by up to a
                    // whole step (the frames together sample the whole step)
                    t = a1 + jit * (tempo ? nearStep : min(st * 0.12, 0.5));
                    p = ro + rd * t;
                    d = densAt(p, foot, fineRay, nn, fw, sg, jw);
                }
                wasEmpty = d > 0.002 ? 0.0 : 1.0;
                float3 em = 0;
                float sf = 0.0;
                bool nearFl = heavy && t >= tFl0 && t <= tFl1 && abs(_PFXDebug - 19.0) > 0.5;
                if (nearFl) flameAt(p, em, sf);
                float ss = d > 0.002 ? d * _Extinction : 0.0;
                float sig = ss + sf;
                // fine steps only inside the shape (after the entry: no jumping into the dark interior); outside coarse
                // steps, the entry search finds the surface
                st = baseStep;
                if (sg > 0.0) { st = min(nearStep * (1.0 + 0.12 * nIn), baseStep); nIn += 1.0; }
                if (fineRay) st = clamp(fineDist(p) - _FineR, _FineStep * K, st);
                if (sig > 1e-5)
                {
                    // small steps in dense smoke (at most ~50 % coverage per step): soft, calm surface. In a flame the step
                    // follows its full extinction, also where it is translucent (thin air): large steps through the
                    // translucent fan sampled its pattern too sparsely - it looked grainy
                    float sigStep = ss + sf / max(_FlOpacity, 0.05);
                    st = clamp(K / sigStep, 0.03, st);
                    float a = 1.0 - exp(-sig * st);
                    zAcc += T * a * t;
                    wAcc += T * a;
                    if (ss > 0.0)
                    {
                        nLit += 1.0;
                        float4 lg = abs(_PFXDebug - 9.0) < 0.5 ? float4(0.7, 0.2, 0.8, 0.0) : _GridL.SampleLevel(pfx_linear_clamp_sampler, (p - _BoxMin) * _BoxInv, 0);
                        float powder = 1.0 - exp(-ss * 2.0 * _ShadowLen);
                        float3 sun = _SunColor * (lg.x * phase * lerp(0.7, 1.0, powder) + lg.y);
                        float odSide = abs(_PFXDebug - 9.0) < 0.5 ? 0.2 : 2.0 * densLightGrid(p + sideDir * (_ShadowLen * 2.5));
                        float occ = 0.45 * lg.z + 0.55 * exp(-odSide * _Extinction * _ShadowLen * 0.5);
                        // crevices between the small lumps (low erosion noise) a little darker: the grids are too coarse
                        // for their self-shadowing, so the cauliflower would look flat
                        float crev = 1.0 - saturate(_Crevice * (1.0 + 0.8 * jw)) * saturate((0.62 - nn) * 2.5);
                        sun *= crev;
                        occ *= crev;
                        if (abs(_PFXDebug - 1.0) < 0.5) { occ = 1.0; sun = _SunColor * 0.5; }
                        float3 amb = (_AmbientColor + _BounceColor) * lerp(0.55, 1.0, occ);
                        // firelight from grid L: strong = near the flame, whiter; weak = further away, warmer
                        float gI = lg.w / max(1.0 - lg.w, 0.004);
                        float3 glow = lerp(_GlowColor, float3(1.0, 0.9, 0.7), saturate(gI * 0.3)) * gI;
                        glow *= crev * (1.0 - 0.7 * jw);   // the exhaust itself glows (fire fog below), not lit flat white by its own flame
                        float3 S = _SmokeColor * (sun + amb + glow);
                        // glowing fog right behind the nozzle: hot spots follow the streaming jet pattern
                        if (_FireFog > 0.0 && nearFl)
                        {
                            float h = heatAt(p);
                            if (h > 0.003)
                            {
                                // hot and cooler cells with the boiling pattern: the hottest lumps glow, the gaps between
                                // them stay darker (the exhaust in the photos is full of bright and dark cells)
                                float cell = saturate(0.5 + (nn - 0.5) * 1.6);
                                float he = saturate(h * lerp(0.4, 1.35, cell));
                                S += fireColor(he) * (_FireFog * he * he);
                            }
                        }
                        Ls += T * a * (ss / sig) * S;
                    }
                    Le += T * a * (em / sig);
                    T *= 1.0 - a;
                    if (T < tStop) break;
                }
                tPrev = t;
                t += st;
            }
            if (abs(_PFXDebug - 6.0) < 0.5)
            {
                o.c = float4(saturate(nIt / 256.0), saturate(nLit / 64.0), 0.0, 1.0);
                o.z = float4(0.0, 1.0, 0.0, 1.0);
                return o;
            }
            float alpha = 1.0 - T;
            float lumE = dot(Le, float3(0.3, 0.5, 0.2));
            if (alpha < 0.002 && lumE < 0.003) discard;
            float3 c = 0;
            if (alpha > 1e-4)
            {
                // tone curve on the luminance: bright areas keep their detail instead of burning out flat white
                c = Ls / alpha;
                float lum = max(dot(c, float3(0.3, 0.5, 0.2)), 1e-4);
                float lt = 1.0 - exp(-lum * 2.0);
                c = c * (lt / lum);
                c = c / max(1.0, max(c.r, max(c.g, c.b)));
                if (T < tStop) alpha = 1.0;   // stopped in opaque smoke: fully covered (the last few % add nothing visible)
                c *= alpha;
            }
            // flame core softly limited (at most ~2): in the game with HDR/bloom it glows over without blinding
            float3 fl = Le * (2.0 * (1.0 - exp(-lumE * 0.5)) / max(lumE, 1e-4));
            o.c = float4(c + fl, alpha);
            // second target, blended like the colour: x mean depth of the smoke on this ray (premultiplied), y share of
            // jet/flame pixels (not premultiplied: 1 stays 1 unless nearer smoke covers it - no history there), w alpha
            float zm = wAcc > 1e-6 ? zAcc / wAcc : tn;
            o.z = float4(zm * alpha, heavy ? 1.0 : 0.0, 0.0, alpha);
            return o;
        }
    ENDCG

    SubShader
    {
        Tags { "Queue"="Transparent+10" "RenderType"="Transparent" "IgnoreProjector"="True" }

        // main pass: the volume's screen rectangle (DrawProcedural) into the buffers of reduced resolution, premultiplied
        // colour and depth
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vertQ
            #pragma fragment fragLean
            #pragma target 5.0

            fout fragLean(v2fq i) { return marchFrag(i.pos.xy * _PFXLowTS.xy, i.pos.xy, false); }
            ENDCG
        }

        // shadow: ray along the light direction through the volume (grid A), shade from sufficient coverage on
        Pass
        {
            Tags { "LightMode"="ShadowCaster" }
            Cull Front
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vertS
            #pragma fragment fragS
            #pragma target 5.0
            #pragma multi_compile_shadowcaster

            struct v2fs { V2F_SHADOW_CASTER; float3 wpos : TEXCOORD1; };

            v2fs vertS(appdata_base v)
            {
                v2fs o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            // depth = where the smoke starts along the light ray (not the back of the box): otherwise for the ground cloud,
            // whose box reaches below the ground, the ground lies "in front of" the shadow caster and stays lit
            float4 fragS(v2fs i, out float outDepth : SV_Depth) : SV_Target
            {
                gW2O = unity_WorldToObject;
                outDepth = i.pos.z;
                float3 rd = dirToBox(normalize(-UNITY_MATRIX_V[2].xyz));   // view direction of the shadow camera (light)
                float3 ro = toBox(i.wpos) - rd * 100000.0;
                float2 th = boxHit(ro, rd);
                float tn = th.x, tf = th.y;
                if (tf <= tn) discard;
                const int steps = 24;
                float stepLen = (tf - tn) / steps;
                float od = 0.0;
                float tHit = -1.0;
                float odEdge = 0.35 * -log(_ShadowThreshold) / max(_Extinction * stepLen, 1e-5);   // edge of the shadow
                float t = tn + stepLen * 0.5;
                [loop] for (int k = 0; k < steps; k++)
                {
                    float3 q = ro + rd * t;
                    od += densLightGrid(q) * secFade(q);   // the shared segment of two sections casts its shadow once
                    if (tHit < 0.0 && od > odEdge) tHit = t;
                    t += stepLen;
                }
                float T = exp(-od * _Extinction * stepLen);
                if (T > _ShadowThreshold) discard;
                #if !defined(SHADOWS_CUBE)
                if (tHit < 0.0) tHit = tf;
                float3 wp = mul(unity_ObjectToWorld, float4((ro + rd * tHit) / _BoxSize, 1.0)).xyz;
                float4 cp = UnityApplyLinearShadowBias(mul(UNITY_MATRIX_VP, float4(wp, 1.0)));
                outDepth = cp.z / cp.w;
                #endif
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }

        // pass 2: the heavy rays (jet at the nozzle, flames), same blending as pass 0
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vertQ
            #pragma fragment fragHeavy
            #pragma target 5.0

            fout fragHeavy(v2fq i) { return marchFrag(i.pos.xy * _PFXLowTS.xy, i.pos.xy, true); }
            ENDCG
        }
    }
}
