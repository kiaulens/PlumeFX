// PlumeFX - helper passes for drawing the smoke at reduced resolution (command buffer on the camera):
// pass 0: scene depth into the small buffer (linear eye depth, the nearest of each pixel block: the smoke stops in front
//         of thin objects such as the rocket),
// pass 1: the small smoke buffer onto the image, upsampled by depth: of the four neighbouring small pixels only those
//         at the depth of this pixel count (no smoke bleeding over the edge of the rocket or the tower).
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
    }
}
