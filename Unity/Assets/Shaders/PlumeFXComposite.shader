// PlumeFX - helper passes for drawing the smoke at reduced resolution (command buffer on the camera):
// pass 0: scene depth into the small buffer (linear eye depth, the nearest of each pixel block: the smoke stops in front
//         of thin objects such as the rocket),
// pass 1: the small smoke buffer onto the image, upsampled by depth: of the four neighbouring small pixels only those
//         at the depth of this pixel count (no smoke bleeding over the edge of the rocket or the tower),
// pass 2: temporal resolve at the small resolution: this frame's smoke (few samples per ray, offset per frame) averaged
//         with the history of the earlier frames, which is reprojected with the depth of the smoke (camera motion; the
//         smoke hangs on the celestial body). The history is clipped to the colours around the pixel in this frame
//         (moving smoke, uncovered areas) and dropped where the scene hid that point in the last frame and at jet and flame.
Shader "PlumeFX/Composite"
{
    Properties
    {
        _MainTex ("Source", 2D) = "black" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"
    UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
    float4 _CameraDepthTexture_TexelSize;
    ENDCG

    SubShader
    {
        ZWrite Off
        ZTest Always
        Cull Off

        // 0: depth downsample
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            float _PFXBlock;   // full-resolution pixels per small pixel and axis (1-4)

            float frag(v2f_img i) : SV_Target
            {
                float2 ts = _CameraDepthTexture_TexelSize.xy;
                float2 b = i.uv - ts * ((_PFXBlock - 1.0) * 0.5);
                float m = 1e9;
                [loop] for (int y = 0; y < (int)_PFXBlock; y++)
                    [loop] for (int x = 0; x < (int)_PFXBlock; x++)
                        m = min(m, LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(b + ts * float2(x, y), 0, 0))));
                return m;
            }
            ENDCG
        }

        // 1: upsample by depth and blend (premultiplied colour)
        Pass
        {
            Blend One OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            sampler2D _MainTex;        // smoke at reduced resolution (point sampled)
            float4 _MainTex_TexelSize;
            sampler2D _PFXDepth;       // its depth (pass 0)
            float _PFXDepthK;          // how strictly the depths must agree (1/relative difference)

            float4 frag(v2f_img i) : SV_Target
            {
                float d = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(i.uv, 0, 0)));
                float2 p = i.uv * _MainTex_TexelSize.zw - 0.5;
                float2 b = floor(p);
                float2 f = p - b;
                float2 ts = _MainTex_TexelSize.xy;
                float2 uv0 = (b + 0.5) * ts;
                float4 acc = 0;
                float wsum = 0.0, best = 1e9;
                float4 bestC = 0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float2 o = float2(k & 1, k >> 1);
                    float2 uv = uv0 + o * ts;
                    float4 c = tex2Dlod(_MainTex, float4(uv, 0, 0));
                    float z = tex2Dlod(_PFXDepth, float4(uv, 0, 0)).r;
                    float bw = lerp(1.0 - f.x, f.x, o.x) * lerp(1.0 - f.y, f.y, o.y);
                    float dz = abs(z - d);
                    float w = (bw + 0.05) * exp2(-dz / max(d, 1e-3) * _PFXDepthK);
                    acc += c * w;
                    wsum += w;
                    if (dz < best) { best = dz; bestC = c; }
                }
                return wsum > 0.02 ? acc / wsum : bestC;
            }
            ENDCG
        }

        // 2: temporal resolve (small resolution) into the new history
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            sampler2D _PFXLow;          // this frame: premultiplied colour
            sampler2D _PFXLowZ;         // this frame: x depth of the smoke (premultiplied), y share of jet/flame, w alpha
            sampler2D _PFXHist;         // the result of the last frame (bilinear)
            sampler2D _PFXDepthPrev;    // scene depth of the last frame (small buffer)
            float4 _PFXLowTS;           // xy 1 / size, zw size
            float4x4 _PFXReproj;        // world of this frame -> clip space of the last frame (OpenGL convention)
            float3 _PFXCamPos, _PFXCamRight, _PFXCamUp, _PFXCamFwd;
            float4 _PFXProj;
            float3 _PFXPrevPos, _PFXPrevFwd;   // camera of the last frame (in the world of this frame)
            float4 _PFXTResolve;        // x weight of this frame, y clip width (standard deviations), z 1 = history valid
            float _PFXDebug;

            static const float2 NB[8] = { float2(-1, -1), float2(0, -1), float2(1, -1), float2(-1, 0), float2(1, 0), float2(-1, 1), float2(0, 1), float2(1, 1) };

            // history through a Catmull-Rom filter from five bilinear fetches: stays sharp when resampled frame after frame
            float4 histCR(float2 uv)
            {
                float2 sp = uv * _PFXLowTS.zw;
                float2 tp1 = floor(sp - 0.5) + 0.5;
                float2 f = sp - tp1;
                float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
                float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
                float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
                float2 w3 = f * f * (-0.5 + 0.5 * f);
                float2 w12 = w1 + w2;
                float2 tp0 = (tp1 - 1.0) * _PFXLowTS.xy;
                float2 tp3 = (tp1 + 2.0) * _PFXLowTS.xy;
                float2 tp12 = (tp1 + w2 / w12) * _PFXLowTS.xy;
                float4 r = tex2Dlod(_PFXHist, float4(tp12.x, tp0.y, 0, 0)) * (w12.x * w0.y)
                         + tex2Dlod(_PFXHist, float4(tp0.x, tp12.y, 0, 0)) * (w0.x * w12.y)
                         + tex2Dlod(_PFXHist, float4(tp12.x, tp12.y, 0, 0)) * (w12.x * w12.y)
                         + tex2Dlod(_PFXHist, float4(tp3.x, tp12.y, 0, 0)) * (w3.x * w12.y)
                         + tex2Dlod(_PFXHist, float4(tp12.x, tp3.y, 0, 0)) * (w12.x * w3.y);
                float ws = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
                return max(r / ws, 0.0);
            }

            float4 frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv;
                float4 cur = tex2Dlod(_PFXLow, float4(uv, 0, 0));
                float4 zc = tex2Dlod(_PFXLowZ, float4(uv, 0, 0));
                // the colours around the pixel in this frame (mean, spread, range), the depth of the most opaque smoke
                // there and whether jet or flame is near
                float4 m1 = cur, m2 = cur * cur, mn = cur, mx = cur;
                float aBest = zc.a, zBest = zc.a > 1e-4 ? zc.r / zc.a : 0.0;
                float heavy = saturate(zc.g), heavyN = 0.0;
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float2 u2 = uv + NB[k] * _PFXLowTS.xy;
                    float4 c = tex2Dlod(_PFXLow, float4(u2, 0, 0));
                    float4 z = tex2Dlod(_PFXLowZ, float4(u2, 0, 0));
                    m1 += c; m2 += c * c; mn = min(mn, c); mx = max(mx, c);
                    if (z.a > aBest) { aBest = z.a; zBest = z.r / z.a; }
                    heavyN = max(heavyN, saturate(z.g));
                }
                m1 *= 1.0 / 9.0; m2 *= 1.0 / 9.0;
                float4 sd = sqrt(max(m2 - m1 * m1, 0.0));
                float4 lo = max(mn, m1 - _PFXTResolve.y * sd), hi = min(mx, m1 + _PFXTResolve.y * sd);
                // jet and flame pixels: no history (they change every frame); next to them half (the edge of the jet does
                // not drag, and the seam keeps no unaveraged grain)
                float w = lerp(lerp(_PFXTResolve.x, 0.5, heavyN), 1.0, heavy);
                if (_PFXTResolve.z < 0.5 || aBest < 0.002) w = 1.0;
                float4 hist = 0;
                if (w < 1.0)
                {
                    float2 ndc = uv * 2.0 - 1.0;
                    float3 rd = normalize(_PFXCamFwd + _PFXCamRight * ((ndc.x + _PFXProj.z) * _PFXProj.x) + _PFXCamUp * ((ndc.y + _PFXProj.w) * _PFXProj.y));
                    float3 P = _PFXCamPos + rd * zBest;
                    float4 pc = mul(_PFXReproj, float4(P, 1.0));
                    float2 puv = pc.xy / max(pc.w, 1e-6) * 0.5 + 0.5;
                    if (abs(_PFXDebug - 21.0) < 0.5) return aBest < 0.002 ? 0.0 : float4(saturate(length((puv - uv) * _PFXLowTS.zw) / 4.0), 0.0, 0.0, 1.0);   // debugging: reprojection error (red = 4 small pixels)
                    if (pc.w <= 0.0 || any(puv < 0.0) || any(puv > 1.0)) w = 1.0;
                    else
                    {
                        // hidden behind the scene in the last frame (e.g. by the rocket): that history shows something else
                        float eyePrev = dot(P - _PFXPrevPos, _PFXPrevFwd);
                        float dPrev = tex2Dlod(_PFXDepthPrev, float4(puv, 0, 0)).r;
                        if (dPrev < eyePrev * 0.92 - 0.5) w = 1.0;
                        hist = clamp(histCR(puv), lo, hi);
                    }
                }
                if (abs(_PFXDebug - 15.0) < 0.5) return aBest < 0.002 ? 0.0 : float4(w, 1.0 - w, 0.0, 1.0);   // debugging: red = this frame only
                return lerp(hist, cur, w);
            }
            ENDCG
        }
    }
}
