Shader "BridgeOfBlood/BloodFlowFieldDebug"
{
    Properties
    {
        _FlowField ("Flow Field", 2D) = "black" {}
        _BaseColor ("Base Color", Color) = (0.15, 0.02, 0.025, 1)
        _MaxMagnitude ("Max Magnitude", Float) = 1
        _Opacity ("Opacity", Range(0, 1)) = 0.85
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+50"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "FlowFieldFalseColor"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off
            ZWrite On
            ZTest LEqual
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_FlowField);
            SAMPLER(sampler_FlowField);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float _MaxMagnitude;
                float _Opacity;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            float3 HueToRgb(float hue)
            {
                float3 k = float3(1.0, 2.0 / 3.0, 1.0 / 3.0);
                float3 p = abs(frac(hue + k) * 6.0 - 3.0);
                return saturate(p - 1.0);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 flow = SAMPLE_TEXTURE2D(_FlowField, sampler_FlowField, input.uv).rg;
                float mag = length(flow);
                float maxMag = max(_MaxMagnitude, 1e-5);
                float brightness = saturate(mag / maxMag);
                float hue = atan2(flow.y, flow.x) / (2.0 * PI) + 0.5;
                float3 flowColor = HueToRgb(hue) * brightness;
                float3 rgb = lerp(_BaseColor.rgb, flowColor, brightness * _Opacity);
                return half4(rgb, 1);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
