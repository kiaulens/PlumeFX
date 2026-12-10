// PlumeFX - volumetric smoke and fire jet (ray marching)
// One volume = a box that hangs on the celestial body. Everything is computed in "box space": axes of the celestial body,
// origin at the box centre, metres. Inside are up to 128 points as freely combined elements: chains (capsules between
// linked points: smoke column, exhaust jets per booster) and single spheres (billows of the ground cloud). Everything that
// overlaps (column foot, jets, ground cloud) lies in the same volume and is computed in ONE pass.
// Density: shape (distance to the capsule) bulged with coarse noise (billows) and eroded with fine noise (edge).
// Renderer v2: the compute shader PlumeFXVoxel bakes the coarse density and the light of each volume into voxel grids
// whenever the volume is updated; the ray march here samples them and only adds the fine erosion noise per sample.
// The narrow jet right at the nozzle (_FineA/_FineB/_FineR) is still computed from the elements (the grid is too coarse there).
// Exhaust jet at the nozzle: fine noise that sticks to the nozzle and streams away from it; jet chains end flat in the nozzle exit plane.
// Fire jet: glowing core per nozzle (emission + absorption), plus glowing smoke (heat field) right behind the nozzle.
// Light: Beer-Lambert, shadow ray towards the sun, multiple scattering, Henyey-Greenstein, sky light, firelight of the flame.
// Drawing: the plugin renders pass 0 per volume as a full-screen pass into a buffer of reduced resolution (command buffer
// on the camera, PlumeFX/Composite blends it onto the image); the ray comes from the camera, the box from _PFXW2O.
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
    ENDCG

    SubShader
    {
        Tags { "Queue"="Transparent+10" "RenderType"="Transparent" "IgnoreProjector"="True" }

        // main pass: full screen (Blit) into the buffer of reduced resolution, premultiplied colour
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 5.0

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
            float4 _Glow[4];       // xyz flame start, w strength
            float4 _GlowB[4];      // xyz flame end, w radius
            float3 _GlowColor;
            float3 _FineA, _FineB; // region with fine steps and the exact density (narrow jet at the nozzle)
            float _FineR, _FineStep;
            float _FireFog;        // self-glow of the hot smoke at the nozzle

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
            float densAt(float3 p, float foot, bool fineRay, out float nn, out float fw, out float sg)
            {
                fw = 0.0;
                sg = 1.0;
                if (fineRay) fw = 1.0 - smoothstep(_FineR, _FineR * 1.5 + 0.5, fineDist(p));
                float dG = 0.0, dA = 0.0, nG = 0.5, nA = 0.5, gap;
                if (fw < 1.0) dG = densityGrid(p, foot, nG, sg);
                if (fw > 0.0) dA = densityN(p, nA, gap);
                nn = lerp(nG, nA, fw);
                return lerp(dG, dA, fw);
            }

            float4 frag(v2f_img i) : SV_Target
            {
                gW2O = _PFXW2O;
                // camera ray through this pixel (uv 0..1 from the bottom left, NDC -1..1)
                float2 ndc = i.uv * 2.0 - 1.0;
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
                    float eye = tex2D(_PFXDepth, i.uv).r;
                    float sceneT = eye / max(dot(rdW, _PFXCamFwd), 1e-3);
                    tf = min(tf, sceneT);
                }
                if (tf <= tn) discard;

                // the jet at the nozzle is computed from the elements: only for rays that pass it (then with the
                // preselection of the elements on the ray)
                bool fineRay = false;
                gMaskP = uint4(0u, 0u, 0u, 0u);
                gMaskL = gMaskP;
                if (_FineR > 0.0)
                {
                    float3 fc = 0.5 * (_FineA + _FineB);
                    float fr = 0.5 * length(_FineB - _FineA) + _FineR * 1.5 + 0.5;
                    float tc = clamp(dot(fc - ro, rd), tn, tf);
                    float3 q = ro + rd * tc - fc;
                    if (dot(q, q) <= fr * fr)
                    {
                        fineRay = true;
                        gMaskP = rayMask(ro, rd, tn, tf, 0.0, (int)_Count);
                    }
                }

                float len = tf - tn;
                float baseStep = max(len / _Steps, _GridCell * 0.6);   // through empty air
                float nearStep = min(baseStep, _GridCell * 0.35);      // close to and inside the smoke (surface, erosion)
                float cosT = dot(rd, _SunDir);
                float phase = (hg(cosT, 0.3) * 0.6 + hg(cosT, -0.2) * 0.4) * 0.8;

                float T = 1.0;
                float3 Ls = 0;     // scattered light (smoke)
                float3 Le = 0;     // emission (flame)
                // no per-pixel offset of the start: at reduced resolution it shows as grain (the entry search keeps the
                // surface free of terraces); only the first sample behind the surface is offset a little
                float jit = abs(_PFXDebug - 2.0) < 0.5 ? 0.5 : ign(i.pos.xy);
                float st = baseStep;
                float t = tn + st * 0.5;
                // sideways towards the camera (sky light on the side facing the viewer), horizontal
                float3 sideDir = -rd - _Up * dot(-rd, _Up);
                float sideL = length(sideDir);
                sideDir = sideL > 1e-3 ? sideDir / sideL : _Up;
                float tPrev = tn;
                float wasEmpty = 1.0;
                float nIt = 0.0, nLit = 0.0;   // debugging (6): steps and lit samples per pixel
                [loop] for (int k = 0; k < 320; k++)
                {
                    if (t >= tf) break;
                    nIt += 1.0;
                    float3 p = ro + rd * t;
                    float nn, fw;
                    float foot = t * _PFXPix;   // metres covered by this pixel at the sample
                    float sg;
                    float d = densAt(p, foot, fineRay, nn, fw, sg);
                    if (d > 0.002 && wasEmpty > 0.5 && k > 0 && abs(_PFXDebug - 3.0) > 0.5)
                    {
                        // search the entry into the smoke: otherwise the steps show up as terraces on the surface
                        float a0 = tPrev, a1 = t;
                        [loop] for (int bs = 0; bs < 3; bs++)
                        {
                            float tm = 0.5 * (a0 + a1);
                            float n2, f2;
                            float s2;
                            if (densAt(ro + rd * tm, foot, fineRay, n2, f2, s2) > 0.002) a1 = tm; else a0 = tm;
                        }
                        // first sample behind the surface slightly offset per pixel (no contour lines)
                        t = a1 + jit * min(st * 0.12, 0.5);
                        p = ro + rd * t;
                        d = densAt(p, foot, fineRay, nn, fw, sg);
                    }
                    wasEmpty = d > 0.002 ? 0.0 : 1.0;
                    float3 em = 0;
                    float sf = 0.0;
                    if (_FlameN > 0.5) flameAt(p, em, sf);
                    float ss = d > 0.002 ? d * _Extinction : 0.0;
                    float sig = ss + sf;
                    st = sg > -0.2 ? nearStep : baseStep;
                    if (fineRay) st = clamp(fineDist(p) - _FineR, _FineStep, st);
                    if (sig > 1e-5)
                    {
                        // small steps in dense smoke (at most ~50 % coverage per step): soft, calm surface
                        st = clamp(0.7 / sig, 0.03, st);
                        float a = 1.0 - exp(-sig * st);
                        if (ss > 0.0)
                        {
                            nLit += 1.0;
                            float4 lg = _GridL.SampleLevel(pfx_linear_clamp_sampler, (p - _BoxMin) * _BoxInv, 0);
                            float powder = 1.0 - exp(-ss * 2.0 * _ShadowLen);
                            float3 sun = _SunColor * (lg.x * phase * lerp(0.7, 1.0, powder) + lg.y);
                            float odSide = 2.0 * densLightGrid(p + sideDir * (_ShadowLen * 2.5));
                            float occ = 0.45 * lg.z + 0.55 * exp(-odSide * _Extinction * _ShadowLen * 0.5);
                            if (abs(_PFXDebug - 1.0) < 0.5) { occ = 1.0; sun = _SunColor * 0.5; }
                            float3 amb = (_AmbientColor + _BounceColor) * lerp(0.55, 1.0, occ);
                            float3 glow = 0;
                            [unroll] for (int g = 0; g < 4; g++)
                            {
                                float3 ga = _Glow[g].xyz, gb = _GlowB[g].xyz;
                                float3 sg = gb - ga;
                                float tg = saturate(dot(p - ga, sg) / max(dot(sg, sg), 1e-4));
                                float3 dv = p - (ga + sg * tg);
                                float r = _GlowB[g].w;
                                float q = 1.0 + dot(dv, dv) / (r * r);
                                float fall = _Glow[g].w / (q * q);   // fast falloff: the light stays near the flame
                                float3 gc = lerp(float3(1.0, 0.92, 0.75), _GlowColor, saturate(tg * 0.9 + length(dv) / (r * 4.0)));
                                glow += gc * fall;
                            }
                            float3 S = _SmokeColor * (sun + amb + glow);
                            // glowing fog right behind the nozzle: hot spots follow the streaming jet pattern
                            if (_FireFog > 0.0 && _FlameN > 0.5)
                            {
                                float h = heatAt(p);
                                if (h > 0.003)
                                {
                                    float he = saturate(h * (0.85 + 1.8 * (nn - 0.5)));   // hotter and cooler spots: boiling, glowing fog
                                    S += fireColor(he) * (_FireFog * pow(he, 1.5));
                                }
                            }
                            Ls += T * a * (ss / sig) * S;
                        }
                        Le += T * a * (em / sig);
                        T *= 1.0 - a;
                        if (T < 0.01) break;
                    }
                    tPrev = t;
                    t += st;
                }
                if (abs(_PFXDebug - 6.0) < 0.5) return float4(saturate(nIt / 256.0), saturate(nLit / 64.0), 0.0, 1.0);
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
                    c *= alpha;
                }
                // flame core softly limited (at most ~2): in the game with HDR/bloom it glows over without blinding
                float3 fl = Le * (2.0 * (1.0 - exp(-lumE * 0.5)) / max(lumE, 1e-4));
                return float4(c + fl, alpha);
            }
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
                    od += densLightGrid(ro + rd * t);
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
    }
}
