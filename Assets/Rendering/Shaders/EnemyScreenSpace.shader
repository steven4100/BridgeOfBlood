Shader "BridgeOfBlood/EnemyScreenSpace"
{
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }

        Pass
        {
            Name "EnemyScreenSpace"
            Tags { "LightMode"="UniversalForward" }

            Cull Off
            ZWrite On
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // Matches C# EnemyVisuals (48-byte stride, one float4 row per field). World-space positions.
            struct EnemyVisuals
            {
                float4 head;        // xyz = position, w = radius
                float4 planeAnchor; // xyz = hip; its view depth places the flattening plane. w = visible (0 or 1)
                float4 innerHead;   // xyz = inner circle position, w = radius (0 hides the eye)
            };

            StructuredBuffer<EnemyVisuals> _EnemyVisuals;
            // World units added to the anchor's view depth. Negative moves the plane toward the camera.
            float _EnemyDepthOffset;
            // World units the quad extends past the circles so the antialiased edge is not clipped.
            float _EnemyBoundsPadding;
            float4 _EnemyHeadColor;
            float4 _EnemyInnerHeadColor;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                // Position on the flattening plane, the same space as the circles below.
                float2 positionPlane : TEXCOORD0;
                nointerpolation float3 head : TEXCOORD1; // xy = position, z = radius
                nointerpolation float3 innerHead : TEXCOORD2; // xy = position, z = radius (0 hides)
            };

            // View XY on the camera-facing plane at planeDepth. Orthographic keeps view XY; perspective slides the point
            // along its view ray to where the ray crosses the plane, so it covers the same pixel as the 3D point.
            float2 ProjectOntoPlane(float3 positionWS, float planeDepth)
            {
                float3 positionVS = TransformWorldToView(positionWS);
                if (unity_OrthoParams.w > 0.5)
                    return positionVS.xy;
                return positionVS.xy * (planeDepth / max(-positionVS.z, 1e-4));
            }

            // Two triangles over the unit square.
            static const float2 QuadCorners[6] =
            {
                float2(0, 0), float2(0, 1), float2(1, 0),
                float2(1, 0), float2(0, 1), float2(1, 1)
            };

            Varyings Vert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                EnemyVisuals visuals = _EnemyVisuals[instanceID];

                // Every vertex at the same clip position: a zero-area quad that rasterizes nothing.
                Varyings output = (Varyings)0;
                if (visuals.planeAnchor.w == 0)
                    return output;

                // Keep the plane past the near clip so the quad is never clipped away.
                float anchorDepth = -TransformWorldToView(visuals.planeAnchor.xyz).z;
                float planeDepth = max(anchorDepth + _EnemyDepthOffset, _ProjectionParams.y * 1.01);

                float2 headPosition = ProjectOntoPlane(visuals.head.xyz, planeDepth);
                float2 innerHeadPosition = ProjectOntoPlane(visuals.innerHead.xyz, planeDepth);
                float headRadius = visuals.head.w;
                float innerRadius = visuals.innerHead.w;

                float2 rectMin = min(headPosition - headRadius, innerHeadPosition - innerRadius) - _EnemyBoundsPadding;
                float2 rectMax = max(headPosition + headRadius, innerHeadPosition + innerRadius) + _EnemyBoundsPadding;
                float2 positionPlane = lerp(rectMin, rectMax, QuadCorners[vertexID]);

                output.positionCS = TransformWViewToHClip(float3(positionPlane, -planeDepth));
                output.positionPlane = positionPlane;
                output.head = float3(headPosition, headRadius);
                output.innerHead = float3(innerHeadPosition, innerRadius);
                return output;
            }

            float Coverage(float distance)
            {
                return saturate(0.5 - distance / max(fwidth(distance), 1e-6));
            }

            // src over dst. coverage is the antialiased shape mask.
            float4 Over(float4 dst, float4 src, float coverage)
            {
                float srcA = src.a * coverage;
                float outA = srcA + dst.a * (1.0 - srcA);
                float3 rgb = (src.rgb * srcA + dst.rgb * dst.a * (1.0 - srcA)) / max(outA, 1e-4);
                return float4(rgb, outA);
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float2 position = input.positionPlane;
                float headDistance = length(position - input.head.xy);
                float innerHeadDistance = length(position - input.innerHead.xy);
                float4 color = Over(float4(0, 0, 0, 0), _EnemyHeadColor, Coverage(headDistance - input.head.z));
                // Radius 0 (dead bodies) contributes no coverage.
                color = Over(color, _EnemyInnerHeadColor, Coverage(innerHeadDistance - input.innerHead.z));
                clip(color.a - 0.001);
                return color;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
