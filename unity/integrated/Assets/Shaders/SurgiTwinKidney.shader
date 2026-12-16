Shader "SurgiTwin/URPKidneyTranslucent"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.7098, 0.3137, 0.2471, 1.0)
        _Opacity ("Opacity", Range(0.05, 1.0)) = 0.40
        _Smoothness ("Smoothness", Range(0.0, 1.0)) = 0.22
        _RimColor ("Fresnel Rim Color", Color) = (0.95, 0.62, 0.52, 1.0)
        _RimPower ("Fresnel Power", Range(0.5, 8.0)) = 2.6
        _RimStrength ("Fresnel Strength", Range(0.0, 1.5)) = 0.45
        _TintVariation ("Large Scale Tint Variation", Range(0.0, 0.15)) = 0.06
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _Opacity;
                half _Smoothness;
                half4 _RimColor;
                half _RimPower;
                half _RimStrength;
                half _TintVariation;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(input.normalOS);
                output.positionHCS = posInputs.positionCS;
                output.positionWS = posInputs.positionWS;
                output.normalWS = normInputs.normalWS;
                return output;
            }

            half3 EvaluateSimpleLight(Light light, half3 normalWS, half3 viewDirWS, half3 albedo, half smoothness)
            {
                half ndl = saturate(dot(normalWS, light.direction));
                half3 diffuse = albedo * light.color * (ndl * light.distanceAttenuation * light.shadowAttenuation);
                half3 halfDir = SafeNormalize(light.direction + viewDirWS);
                half ndh = saturate(dot(normalWS, halfDir));
                half specPow = exp2(10.0 * smoothness + 1.0);
                half spec = pow(ndh, specPow) * (smoothness * 0.25);
                return diffuse + light.color * (spec * light.distanceAttenuation);
            }

            half4 frag(Varyings input) : SV_Target
            {
                half3 normalWS = SafeNormalize(input.normalWS);
                half3 viewDirWS = SafeNormalize(GetWorldSpaceViewDir(input.positionWS));

                // Subtle large-scale spatial tint variation (+/- _TintVariation) across organ lobes
                float wave = sin(input.positionWS.x * 58.0 + input.positionWS.y * 41.0)
                           * cos(input.positionWS.z * 53.0 - input.positionWS.x * 29.0);
                half3 albedo = saturate(_BaseColor.rgb * (1.0 + _TintVariation * (half)wave));

                Light mainLight = GetMainLight();
                half3 lit = SampleSH(normalWS) * albedo * 0.55;
                lit += EvaluateSimpleLight(mainLight, normalWS, viewDirWS, albedo, _Smoothness);

                #if defined(_ADDITIONAL_LIGHTS)
                    uint count = GetAdditionalLightsCount();
                    for (uint i = 0u; i < count; i++)
                    {
                        Light addLight = GetAdditionalLight(i, input.positionWS);
                        lit += EvaluateSimpleLight(addLight, normalWS, viewDirWS, albedo, _Smoothness);
                    }
                #endif

                half fresnel = pow(1.0 - saturate(dot(normalWS, viewDirWS)), _RimPower);
                lit += _RimColor.rgb * (fresnel * _RimStrength);

                half alpha = saturate(_Opacity * (0.85 + 0.35 * fresnel));
                return half4(lit, alpha);
            }
            ENDHLSL
        }
    }
}
