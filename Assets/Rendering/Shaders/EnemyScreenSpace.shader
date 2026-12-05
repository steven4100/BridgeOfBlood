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

            // Matches C# EnemyVisuals (144-byte stride, one float4 row per field). World-space positions.
            struct EnemyVisuals
            {
                float4 stroke1P0;
                float4 stroke1P1;
                float4 stroke1P2;
                float4 stroke2P0;
                float4 stroke2P1;
                float4 stroke2P2;
                float4 head;        // xyz = position, w = radius
                float4 planeAnchor; // xyz = hip; its view depth places the flattening plane. w = visible (0 or 1)
                float4 innerHead;   // xyz = inner circle position, w = radius (0 hides the eye)
            };

            // 2D curve on the flattening plane, in view-space units.
            struct QuadraticBezier
            {
                float2 p0;
                float2 p1;
                float2 p2;
            };

            StructuredBuffer<EnemyVisuals> _EnemyVisuals;
            // World units. x = stroke radius at the control point, y = radius at the far end.
            float4 _EnemyStrokeRadii;
            // World units added to the anchor's view depth. Negative moves the plane toward the camera.
            float _EnemyDepthOffset;
            // World units the quad extends past the curve control points: at least the larger stroke radius.
            float _EnemyBoundsPadding;
            float4 _EnemyLimbColor;
            float4 _EnemyHeadColor;
            float4 _EnemyInnerHeadColor;

            // Six chords of the quadratic. The gap to the true arc stays inside the antialiased stroke edge.
            static const int StrokeSegments = 2;

            float2 BezierPoint(float2 p0, float2 p1, float2 p2, float t)
            {
                float u = 1.0 - t;
                return u * u * p0 + 2.0 * u * t * p1 + t * t * p2;
            }

            float DistanceSqToSegment(float2 position, float2 a, float2 b)
            {
                float2 ap = position - a;
                float2 ab = b - a;
                float t = saturate(dot(ap, ab) / max(dot(ab, ab), 1e-12));
                float2 closest = ap - ab * t;
                return dot(closest, closest);
            }

            // Unsigned distance to the quadratic, approximated by the nearest chord. One sqrt for the closest chord.
            float DistanceToQuadraticBezier(float2 position, QuadraticBezier curve)
            {
                float2 previous = curve.p0;
                float distSq = 1e20;
                [unroll]
                for (int i = 1; i <= StrokeSegments; i++)
                {
                    float t = i * (1.0 / StrokeSegments);
                    float2 next = BezierPoint(curve.p0, curve.p1, curve.p2, t);
                    distSq = min(distSq, DistanceSqToSegment(position, previous, next));
                    previous = next;
                }
                return sqrt(distSq);
            }

            // Radius blends from the control-point width at p1 to the end width at the farther of p0 and p2,
            // by this pixel's distance to p1.
            float StrokeRadius(float2 position, QuadraticBezier curve)
            {
                float reach = max(length(curve.p0 - curve.p1), length(curve.p2 - curve.p1));
                float t = saturate(length(position - curve.p1) / max(reach, 1e-6));
                return lerp(_EnemyStrokeRadii.x, _EnemyStrokeRadii.y, t);
            }

            float StrokeDistance(float2 position, QuadraticBezier curve)
            {
                return DistanceToQuadraticBezier(position, curve) - StrokeRadius(position, curve);
            }

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                // Position on the flattening plane, the same space as the curves below.
                float2 positionPlane : TEXCOORD0;
                nointerpolation float4 stroke1P0P1 : TEXCOORD1;
                nointerpolation float4 stroke1P2Stroke2P0 : TEXCOORD2;
                nointerpolation float4 stroke2P1P2 : TEXCOORD3;
                nointerpolation float3 head : TEXCOORD4; // xy = position, z = radius
                nointerpolation float3 innerHead : TEXCOORD5; // xy = position, z = radius (0 hides)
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

                float2 a0 = ProjectOntoPlane(visuals.stroke1P0.xyz, planeDepth);
                float2 a1 = ProjectOntoPlane(visuals.stroke1P1.xyz, planeDepth);
                float2 a2 = ProjectOntoPlane(visuals.stroke1P2.xyz, planeDepth);
                float2 b0 = ProjectOntoPlane(visuals.stroke2P0.xyz, planeDepth);
                float2 b1 = ProjectOntoPlane(visuals.stroke2P1.xyz, planeDepth);
                float2 b2 = ProjectOntoPlane(visuals.stroke2P2.xyz, planeDepth);
                float2 headPosition = ProjectOntoPlane(visuals.head.xyz, planeDepth);
                float2 innerHeadPosition = ProjectOntoPlane(visuals.innerHead.xyz, planeDepth);
                float headRadius = visuals.head.w;

                // Control-point hull of both curves plus the head circle.
                float2 rectMin = min(min(min(a0, a1), min(a2, b0)), min(b1, b2));
                float2 rectMax = max(max(max(a0, a1), max(a2, b0)), max(b1, b2));
                rectMin = min(rectMin, headPosition - headRadius) - _EnemyBoundsPadding;
                rectMax = max(rectMax, headPosition + headRadius) + _EnemyBoundsPadding;

                float2 positionPlane = lerp(rectMin, rectMax, QuadCorners[vertexID]);

                output.positionCS = TransformWViewToHClip(float3(positionPlane, -planeDepth));
                output.positionPlane = positionPlane;
                output.stroke1P0P1 = float4(a0, a1);
                output.stroke1P2Stroke2P0 = float4(a2, b0);
                output.stroke2P1P2 = float4(b1, b2);
                output.head = float3(headPosition, headRadius);
                output.innerHead = float3(innerHeadPosition, visuals.innerHead.w);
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

                QuadraticBezier stroke1;
                stroke1.p0 = input.stroke1P0P1.xy;
                stroke1.p1 = input.stroke1P0P1.zw;
                stroke1.p2 = input.stroke1P2Stroke2P0.xy;
                QuadraticBezier stroke2;
                stroke2.p0 = input.stroke1P2Stroke2P0.zw;
                stroke2.p1 = input.stroke2P1P2.xy;
                stroke2.p2 = input.stroke2P1P2.zw;

                float strokeDistance = min(StrokeDistance(position, stroke1), StrokeDistance(position, stroke2));

                float headRadius = input.head.z;
                float headDistance = length(position - input.head.xy);
                float innerHeadDistance = length(position - input.innerHead.xy);
                float4 color = Over(float4(0, 0, 0, 0), _EnemyLimbColor, Coverage(strokeDistance));
                color = Over(color, _EnemyHeadColor, Coverage(headDistance - headRadius));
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
