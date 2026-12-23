// Draws the fires: rays marched through their boxes at a part of the resolution, laid over the picture; and the front of
// a blast, which bends what is behind it.
Shader "Hidden/Pyre/Fire"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
        #include "PyreCommon.hlsl"
        SAMPLER(sampler_linear_clamp); SAMPLER(sampler_point_clamp);
        float3 _PyreSunDir, _PyreSun, _PyreSky, _PyreGround;

        struct Varyings { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        Varyings Vert(uint id : SV_VertexID) { Varyings o; o.pos = GetFullScreenTriangleVertexPosition(id); o.uv = GetFullScreenTriangleTexCoord(id); return o; }

        void Ray(float2 uv, out float3 eye, out float3 dir, out float reach)
        {
            float raw = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_point_clamp, uv, 0).r;
            float3 w = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP);
            eye = _WorldSpaceCameraPos; dir = w - eye; reach = length(dir); dir /= max(reach, 1e-4);
        }
        ENDHLSL

        Pass // 0: one box, marched
        {
            Name "Pyre march"
            Tags { "LightMode" = "PyreMarch" }
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            TEXTURE3D(_Fine); TEXTURE3D(_Light);
            float4 _Box;                                  // origin, size
            float4 _DustColour, _DustGlow; float _FireGain, _Steps;

            half4 Frag(Varyings i) : SV_Target
            {
                float3 eye, dir; float reach; Ray(i.uv, eye, dir, reach);
                float3 inv = 1 / (abs(dir) < 1e-6 ? 1e-6 : dir), a = (_Box.xyz - eye) * inv, b = (_Box.xyz + _Box.w - eye) * inv, mn = min(a, b), mx = max(a, b);
                float near = max(max(mn.x, mn.y), max(mn.z, 0)), far = min(min(mx.x, min(mx.y, mx.z)), reach);
                if (_Box.w <= 0 || far <= near) return 0;
                float st = _Box.w / _Steps, thr = 1; float3 light = 0;
                float t = near + st * frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));
                float phase = 0.6 + 0.9 * pow(saturate(dot(dir, _PyreSunDir)), 4);
                float3 sky = lerp(_PyreGround, _PyreSky, 0.5), overcast = 0.5 * (_PyreSky - _PyreGround);
                for (int k = 0; k < 520 && t < far; k++)
                {
                    float3 u = (eye + dir * t - _Box.xyz) / _Box.w;
                    if (dot(SAMPLE_TEXTURE3D_LOD(_Fine, sampler_linear_clamp, u, 3), 1) <= 0) { t += _Box.w * 0.027; continue; } // half a texel of nothing: skipped
                    float4 s = SAMPLE_TEXTURE3D_LOD(_Fine, sampler_linear_clamp, u, 0);
                    s.b *= lerp(0.12, 1, smoothstep(0.3, 4.5, t)); // earth is thin round the eye: a blast at the feet must not blind for seconds
                    float hot = saturate((s.r - 0.34) * 1.4), body = 4.2 * smoothstep(0.02, 0.25, hot) * smoothstep(0, 0.45, hot + 0.06), ext = s.b * 5.5 + body;
                    if (ext > 0.01)
                    {
                        float4 l = SAMPLE_TEXTURE3D_LOD(_Light, sampler_linear_clamp, u, 0);
                        float3 earth = (_PyreSun * (l.r * phase) + sky + overcast * l.r) * _DustColour.rgb + l.gba * _DustGlow.rgb;
                        float through = exp(-ext * st);
                        light += thr * (1 - through) * (earth * s.b * 5.5 + PyreGlow(hot) * (_FireGain * body)) / ext;
                        thr *= through; if (thr < 0.01) break;
                    }
                    t += ext > 0.01 ? st : st * 1.6;
                }
                return half4(min(light, 60), 1 - thr);
            }
            ENDHLSL
        }

        Pass // 1: laid over the picture
        {
            Name "Pyre lay"
            Tags { "LightMode" = "PyreLay" }
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            TEXTURE2D(_PyreLow);
            // Four taps half a texel apart: the rays start at a different depth in each pixel, and this evens their grain out.
            half4 Frag(Varyings i) : SV_Target
            {
                float w, h; _PyreLow.GetDimensions(w, h); float2 d = 0.5 / float2(w, h);
                return 0.25 * (SAMPLE_TEXTURE2D_LOD(_PyreLow, sampler_linear_clamp, i.uv + d, 0) + SAMPLE_TEXTURE2D_LOD(_PyreLow, sampler_linear_clamp, i.uv - d, 0)
                    + SAMPLE_TEXTURE2D_LOD(_PyreLow, sampler_linear_clamp, i.uv + float2(d.x, -d.y), 0) + SAMPLE_TEXTURE2D_LOD(_PyreLow, sampler_linear_clamp, i.uv + float2(-d.x, d.y), 0));
            }
            ENDHLSL
        }

        Pass // 2: the front of a blast: a shell of squeezed air, seen where the eye looks along it
        {
            Name "Pyre front"
            Tags { "LightMode" = "PyreFront" }
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 _Front; float _FrontAge, _FrontStrength;               // where + the ball's radius; seconds since
            half4 Frag(Varyings i) : SV_Target
            {
                float3 eye, dir; float reach; Ray(i.uv, eye, dir, reach);
                float R = _Front.w * (0.7 + 46 * _FrontAge / (1 + 1.6 * _FrontAge)), str = exp(-_FrontAge * 7.0) * _FrontStrength;
                float3 oc = _Front.xyz - eye; float b = dot(oc, dir), m = sqrt(max(0, dot(oc, oc) - b * b));
                if (R <= 0 || b < 0 || m > R || b - sqrt(max(0, R * R - m * m)) > reach) discard;
                float edge = m / R, rim = pow(edge, 14) * saturate((1 - edge) * 40);
                float3 v = mul((float3x3)UNITY_MATRIX_V, normalize(eye + dir * b - _Front.xyz));
                float2 off = v.xy * float2(_ScreenParams.y / _ScreenParams.x, 1) * (rim * 0.085 * str);
                #if UNITY_UV_STARTS_AT_TOP
                off.y *= _ProjectionParams.x;
                #endif
                float3 c = SampleSceneColor(i.uv - off) * (1 - 0.35 * rim * str) + _PyreSun * (0.16 * pow(edge, 30) * str * saturate((1 - edge) * 60));
                return half4(c, saturate(rim * 4) * saturate(str * 6));
            }
            ENDHLSL
        }
    }
}
