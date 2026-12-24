Shader "Custom/ConcreteDamageBlend"
{
    Properties
    {
        [Header(Outer Concrete)]
        _OuterBaseMap ("Outer Base Map", 2D) = "white" {}
        _OuterColor ("Outer Tint", Color) = (1,1,1,1)
        _OuterNormalMap ("Outer Normal Map", 2D) = "bump" {}
        _OuterNormalScale ("Outer Normal Scale", Range(0, 3)) = 1.0
        _OuterSmoothness ("Outer Smoothness", Range(0, 1)) = 0.2

        [Header(Inner Concrete)]
        _InnerBaseMap ("Inner Base Map", 2D) = "white" {}
        _InnerColor ("Inner Tint", Color) = (1,1,1,1)
        _InnerNormalMap ("Inner Normal Map", 2D) = "bump" {}
        _InnerNormalScale ("Inner Normal Scale", Range(0, 3)) = 1.4
        _InnerSmoothness ("Inner Smoothness", Range(0, 1)) = 0.15

        [Header(Triplanar and Blend)]
        _TileScale ("Texture Tiles Per Meter", Float) = 1.0
        _NoiseScale ("Edge Noise Scale", Float) = 14.0
        _NoiseStrength ("Edge Noise Strength", Range(0, 1.5)) = 0.65
        _BlendEdge ("Blend Threshold", Range(0, 1)) = 0.42
        _BlendSharpness ("Edge Sharpness", Range(0.005, 0.3)) = 0.03

        [Header(Bullet Hole Core)]
        _CoreColor ("Bullet Hole Color", Color) = (0.02, 0.02, 0.02, 1)
        _CoreThreshold ("Core Threshold", Range(0, 1)) = 0.55
        _CoreSoftness ("Core Softness", Range(0.01, 0.5)) = 0.18
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _SHADOWS_SOFT
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_OuterBaseMap); SAMPLER(sampler_OuterBaseMap);
            TEXTURE2D(_OuterNormalMap); SAMPLER(sampler_OuterNormalMap);
            TEXTURE2D(_InnerBaseMap); SAMPLER(sampler_InnerBaseMap);
            TEXTURE2D(_InnerNormalMap); SAMPLER(sampler_InnerNormalMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _OuterColor;
                float _OuterNormalScale;
                float _OuterSmoothness;
                float4 _InnerColor;
                float _InnerNormalScale;
                float _InnerSmoothness;
                float _TileScale;
                float _NoiseScale;
                float _NoiseStrength;
                float _BlendEdge;
                float _BlendSharpness;
                float4 _CoreColor;
                float _CoreThreshold;
                float _CoreSoftness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float damage : TEXCOORD2;
                float fogFactor : TEXCOORD3;
                float3 positionOS : TEXCOORD4;
                float3 normalOS : TEXCOORD5;
                float core : TEXCOORD6;
            };

            float Hash31(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float Noise3D(float3 x)
            {
                float3 i = floor(x);
                float3 f = frac(x);
                f = f * f * (3.0 - 2.0 * f);

                return lerp(
                    lerp(
                        lerp(Hash31(i + float3(0,0,0)), Hash31(i + float3(1,0,0)), f.x),
                        lerp(Hash31(i + float3(0,1,0)), Hash31(i + float3(1,1,0)), f.x), f.y),
                    lerp(
                        lerp(Hash31(i + float3(0,0,1)), Hash31(i + float3(1,0,1)), f.x),
                        lerp(Hash31(i + float3(0,1,1)), Hash31(i + float3(1,1,1)), f.x), f.y), f.z);
            }

            float FbmNoise(float3 p)
            {
                float v = 0.0;
                v += 0.55 * Noise3D(p);
                v += 0.30 * Noise3D(p * 2.13 + 7.1);
                v += 0.15 * Noise3D(p * 4.41 + 13.7);
                return v;
            }

            half3 SampleTriplanarAlbedo(TEXTURE2D_PARAM(tex, samp), float3 pos, float3 w, float scale)
            {
                half3 cx = SAMPLE_TEXTURE2D(tex, samp, pos.zy * scale).rgb;
                half3 cy = SAMPLE_TEXTURE2D(tex, samp, pos.xz * scale).rgb;
                half3 cz = SAMPLE_TEXTURE2D(tex, samp, pos.xy * scale).rgb;
                return cx * w.x + cy * w.y + cz * w.z;
            }

            float3 SampleTriplanarNormal(TEXTURE2D_PARAM(tex, samp), float3 pos, float3 nWS, float3 w, float scale, float nScale)
            {
                float3 nx = UnpackNormalScale(SAMPLE_TEXTURE2D(tex, samp, pos.zy * scale), nScale);
                float3 ny = UnpackNormalScale(SAMPLE_TEXTURE2D(tex, samp, pos.xz * scale), nScale);
                float3 nz = UnpackNormalScale(SAMPLE_TEXTURE2D(tex, samp, pos.xy * scale), nScale);

                nx = float3(0, nx.y, nx.x);
                ny = float3(ny.x, 0, ny.y);
                nz = float3(nz.x, nz.y, 0);

                return normalize(nWS + nx * w.x + ny * w.y + nz * w.z);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                OUT.positionHCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.damage = IN.color.r;
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                OUT.positionOS = IN.positionOS.xyz;
                OUT.normalOS = IN.normalOS;
                OUT.core = IN.color.g;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float3 nWS = normalize(IN.normalWS);
                float3 nOS = normalize(IN.normalOS);
                float3 w = pow(abs(nOS), 4.0);
                w /= max(dot(w, float3(1,1,1)), 1e-5);

                float n = FbmNoise(IN.positionOS * _NoiseScale) - 0.5;
                float mask = saturate((IN.damage + n * _NoiseStrength - (_BlendEdge - _BlendSharpness)) / max(2.0 * _BlendSharpness, 0.001));
                mask *= smoothstep(0.03, 0.15, IN.damage);

                half3 outerCol = SampleTriplanarAlbedo(TEXTURE2D_ARGS(_OuterBaseMap, sampler_OuterBaseMap), IN.positionOS, w, _TileScale) * _OuterColor.rgb;
                half3 innerCol = SampleTriplanarAlbedo(TEXTURE2D_ARGS(_InnerBaseMap, sampler_InnerBaseMap), IN.positionOS, w, _TileScale) * _InnerColor.rgb;
                half3 albedo = lerp(outerCol, innerCol, mask);

                float coreMask = smoothstep(_CoreThreshold - _CoreSoftness, _CoreThreshold + _CoreSoftness, IN.core + n * 0.25);
                coreMask *= mask;
                albedo = lerp(albedo, _CoreColor.rgb, coreMask);

                float3 outerN = SampleTriplanarNormal(TEXTURE2D_ARGS(_OuterNormalMap, sampler_OuterNormalMap), IN.positionOS, nWS, w, _TileScale, _OuterNormalScale);
                float3 innerN = SampleTriplanarNormal(TEXTURE2D_ARGS(_InnerNormalMap, sampler_InnerNormalMap), IN.positionOS, nWS, w, _TileScale, _InnerNormalScale);
                float3 finalN = normalize(lerp(outerN, innerN, mask));
                float smoothness = lerp(_OuterSmoothness, _InnerSmoothness, mask);

                InputData inputData = (InputData)0;
                inputData.positionWS = IN.positionWS;
                inputData.normalWS = finalN;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                inputData.fogCoord = IN.fogFactor;
                inputData.bakedGI = SampleSH(finalN);

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedo;
                surfaceData.metallic = 0.0;
                surfaceData.specular = 0.0;
                surfaceData.smoothness = smoothness;
                surfaceData.normalTS = float3(0,0,1);
                surfaceData.occlusion = lerp(1.0, 0.15, coreMask);
                surfaceData.alpha = 1.0;

                half4 color = UniversalFragmentPBR(inputData, surfaceData);
                color.rgb = MixFog(color.rgb, inputData.fogCoord);
                return color;
            }
            ENDHLSL
        }

        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}