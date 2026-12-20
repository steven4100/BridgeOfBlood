Shader "BridgeOfBlood/Stroke"
{
    Properties
    {
        [Normal] _StrokeNormalMap ("Normal Map (shared by every stroke)", 2D) = "bump" {}
        _NormalSection ("Normal Section (UV size of each stroke's window)", Vector) = (0.4, 0.5, 0, 0)
        _StrokeLightDir ("Light Direction (view space)", Vector) = (-0.4, 0.5, 0.75, 0)
        _NormalStrength ("Normal Strength", Range(0, 1)) = 1
        _HighlightColor ("Highlight Color (added where the normal faces the light)", Color) = (0.5, 0.5, 0.5, 1)
        _NoiseFrequency ("Noise Frequency (base cycles per world unit)", Float) = 4
        _EdgeNoiseStrength ("Edge Noise Strength (fraction of radius)", Range(0, 1)) = 0.6
        _TipMaskLength ("Tip Mask Length (fraction of stroke at each end)", Range(0, 0.5)) = 0.2
        _TipPerforationStrength ("Tip Perforation Strength", Range(0, 2)) = 0.8
        _TipPerforationScale ("Tip Perforation Scale (cycles per world unit)", Float) = 24
    }

    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" }

        Pass
        {
            Name "Stroke"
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

            // Matches C# Stroke (64-byte stride, one float4 row per field). World-space positions.
            struct Stroke
            {
                float4 p0;
                float4 p1;
                float4 p2;
                float4 planeAnchor; // xyz = depth anchor, w = visible (0 or 1)
            };

            // 2D curve on the flattening plane, in view-space units.
            struct QuadraticBezier
            {
                float2 p0;
                float2 p1;
                float2 p2;
            };

            StructuredBuffer<Stroke> _Strokes;
            // World units. x = stroke radius at the control point, y = radius at the far end.
            float4 _StrokeRadii;
            // World units added to the anchor's view depth. Negative moves the plane toward the camera.
            float _StrokeDepthOffset;
            // World units the quad extends past the curve control points: at least the larger stroke radius.
            float _StrokeBoundsPadding;
            float4 _StrokeColor;

            TEXTURE2D(_StrokeNormalMap);
            SAMPLER(sampler_StrokeNormalMap);
            // Texture-space size of the window each stroke stretches along its length (x) and across its width (y).
            float4 _NormalSection;
            // View space. Need not be normalized.
            float4 _StrokeLightDir;
            float _NormalStrength;
            float4 _HighlightColor;

            float _NoiseFrequency;
            // Noise moves the edge by up to this fraction of the local radius, either way. StrokeRenderer pads by it.
            float _EdgeNoiseStrength;
            // Fraction of the stroke's length at each end that can be perforated.
            float _TipMaskLength;
            // Perforation shrinks the radius by up to this fraction at full mask; above 1 the tip splits apart.
            float _TipPerforationStrength;
            float _TipPerforationScale;

            // Chords of the quadratic. Enough that the texture does not visibly kink where a bent limb changes chord.
            static const int StrokeSegments = 8;
            // Perlin octaves for the edge, each at double the frequency and half the amplitude of the last.
            static const int EdgeNoiseOctaves = 3;
            static const int TipNoiseOctaves = 2;
            // Along-stroke frequency relative to across, so perforations streak along the stroke like bristle gaps.
            static const float TipNoiseAlongStretch = 0.25;

            float2 BezierPoint(float2 p0, float2 p1, float2 p2, float t)
            {
                float u = 1.0 - t;
                return u * u * p0 + 2.0 * u * t * p1 + t * t * p2;
            }

            // Closest point on the chord approximation of the curve.
            struct StrokeSample
            {
                // Unsigned distance to the centerline.
                float distance;
                // Plane units from p0 to the closest point, and the whole chord length.
                float arcLength;
                float totalLength;
                // Signed offset from the closest chord's line; positive to the left of the tangent.
                float side;
                // Unit direction of the closest chord, p0 toward p2.
                float2 tangent;
            };

            StrokeSample SampleStroke(float2 position, QuadraticBezier curve)
            {
                float2 previous = curve.p0;
                float distSq = 1e20;
                float traveled = 0;
                float closestArc = 0;
                float closestSide = 0;
                float2 closestTangent = float2(1, 0);
                [unroll]
                for (int i = 1; i <= StrokeSegments; i++)
                {
                    float t = i * (1.0 / StrokeSegments);
                    float2 next = BezierPoint(curve.p0, curve.p1, curve.p2, t);
                    float2 ab = next - previous;
                    float2 ap = position - previous;
                    float abLength = length(ab);
                    float h = saturate(dot(ap, ab) / max(abLength * abLength, 1e-12));
                    float2 offset = ap - ab * h;
                    float segmentDistSq = dot(offset, offset);
                    if (segmentDistSq < distSq)
                    {
                        float2 tangent = abLength > 1e-6 ? ab / abLength : closestTangent;
                        distSq = segmentDistSq;
                        closestArc = traveled + abLength * h;
                        closestTangent = tangent;
                        closestSide = tangent.x * ap.y - tangent.y * ap.x;
                    }
                    traveled += abLength;
                    previous = next;
                }

                StrokeSample result;
                result.distance = sqrt(distSq);
                result.arcLength = closestArc;
                result.totalLength = traveled;
                result.side = closestSide;
                result.tangent = closestTangent;
                return result;
            }

            // 0 at p0, 1 at p2.
            float Along(StrokeSample stroke)
            {
                return stroke.totalLength > 1e-6 ? stroke.arcLength / stroke.totalLength : 0;
            }

            uint Pcg(uint value)
            {
                uint state = value * 747796405u + 2891336453u;
                uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
                return (word >> 22u) ^ word;
            }

            // [0, 1) from the top 24 bits.
            float UnitFloat(uint value)
            {
                return (value >> 8u) * (1.0 / 16777216.0);
            }

            // 1D gradient noise in [-0.5, 0.5]: a slope of +1 or -1 at each integer, blended with the quintic fade.
            float Perlin1D(float x, uint seed)
            {
                float cell = floor(x);
                float f = x - cell;
                uint lattice = asuint((int)cell);
                float g0 = (Pcg(lattice ^ seed) & 1u) ? 1.0 : -1.0;
                float g1 = (Pcg((lattice + 1u) ^ seed) & 1u) ? 1.0 : -1.0;
                float fade = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                return lerp(g0 * f, g1 * (f - 1.0), fade);
            }

            // Radius blends from the control-point width at p1 to the end width at the farther of p0 and p2,
            // by this pixel's distance to p1.
            float StrokeRadius(float2 position, QuadraticBezier curve)
            {
                float reach = max(length(curve.p0 - curve.p1), length(curve.p2 - curve.p1));
                float t = saturate(length(position - curve.p1) / max(reach, 1e-6));
                return lerp(_StrokeRadii.x, _StrokeRadii.y, t);
            }

            // Edge noise in [-1, 1] at this arc length. Each side has its own seed so the two edges wobble independently.
            float EdgeNoise(StrokeSample stroke, uint seed)
            {
                uint sideSeed = stroke.side >= 0 ? seed : Pcg(seed);
                float x = stroke.arcLength * _NoiseFrequency;
                float sum = 0;
                float amplitude = 1;
                float amplitudeSq = 0;
                [unroll]
                for (int octave = 0; octave < EdgeNoiseOctaves; octave++)
                {
                    sum += Perlin1D(x, sideSeed + (uint)octave) * amplitude;
                    amplitudeSq += amplitude * amplitude;
                    x *= 2.0;
                    amplitude *= 0.5;
                }
                // Octaves are uncorrelated, so their spread adds in quadrature; dividing by the plain sum would flatten the edge.
                return clamp(sum * 2.0 * rsqrt(amplitudeSq), -1.0, 1.0);
            }

            // 1 at both tips, fading to 0 by _TipMaskLength of the stroke from each end.
            float TipMask(StrokeSample stroke)
            {
                float along = Along(stroke);
                float tipLength = max(saturate(_TipMaskLength), 1e-4);
                float start = 1.0 - smoothstep(0.0, tipLength, along);
                float end = smoothstep(1.0 - tipLength, 1.0, along);
                return max(start, end);
            }

            float2 LatticeGradient(int2 cell, uint seed)
            {
                uint hash = Pcg(asuint(cell.x) ^ Pcg(asuint(cell.y) ^ seed));
                float angle = UnitFloat(hash) * 6.2831853;
                return float2(cos(angle), sin(angle));
            }

            // 2D gradient noise, roughly [-0.7, 0.7].
            float Perlin2D(float2 p, uint seed)
            {
                float2 cellF = floor(p);
                int2 cell = (int2)cellF;
                float2 f = p - cellF;
                float n00 = dot(LatticeGradient(cell, seed), f);
                float n10 = dot(LatticeGradient(cell + int2(1, 0), seed), f - float2(1, 0));
                float n01 = dot(LatticeGradient(cell + int2(0, 1), seed), f - float2(0, 1));
                float n11 = dot(LatticeGradient(cell + int2(1, 1), seed), f - float2(1, 1));
                float2 fade = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                return lerp(lerp(n00, n10, fade.x), lerp(n01, n11, fade.x), fade.y);
            }

            // How much of the radius to eat at this point, in [0, 1]. Sampled over arc length and signed side so the
            // tip breaks into streaks and holes rather than uniform rings.
            float TipPerforation(StrokeSample stroke, uint seed)
            {
                float2 p = float2(stroke.arcLength * TipNoiseAlongStretch, stroke.side) * _TipPerforationScale;
                float sum = 0;
                float amplitude = 1;
                float amplitudeTotal = 0;
                [unroll]
                for (int octave = 0; octave < TipNoiseOctaves; octave++)
                {
                    sum += Perlin2D(p, seed + (uint)octave) * amplitude;
                    amplitudeTotal += amplitude;
                    p *= 2.0;
                    amplitude *= 0.5;
                }
                return saturate(0.5 + sum / amplitudeTotal);
            }

            // Lighting from this stroke's window of the normal map, relative to a flat normal (which gives (1, 0)).
            // x multiplies the stroke color where the normal turns away from the light. y scales _HighlightColor, added
            // where it turns toward the light, so dark strokes catch light too.
            float2 NormalLighting(StrokeSample stroke, float radius, float2 random)
            {
                float2 section = saturate(_NormalSection.xy);
                float2 origin = random * (1.0 - section);
                float across = saturate(0.5 + stroke.side / max(2.0 * radius, 1e-6));
                float2 uv = origin + float2(Along(stroke), across) * section;
                float3 normalTS = UnpackNormal(SAMPLE_TEXTURE2D(_StrokeNormalMap, sampler_StrokeNormalMap, uv));

                // The plane faces the camera: view +Z. U runs along the chord, V toward positive side.
                float3 tangentVS = float3(stroke.tangent, 0);
                float3 bitangentVS = float3(-stroke.tangent.y, stroke.tangent.x, 0);
                float3 normalVS = normalize(tangentVS * normalTS.x + bitangentVS * normalTS.y + float3(0, 0, normalTS.z));

                float3 light = normalize(_StrokeLightDir.xyz);
                float lit = dot(normalVS, light) * 0.5 + 0.5;
                float flatLit = light.z * 0.5 + 0.5;
                float shadow = min(lit / max(flatLit, 1e-4), 1.0);
                float highlight = saturate((lit - flatLit) / max(1.0 - flatLit, 1e-4));
                return float2(lerp(1.0, shadow, _NormalStrength), highlight * _NormalStrength);
            }

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                // Position on the flattening plane, the same space as the curve below.
                float2 positionPlane : TEXCOORD0;
                nointerpolation float4 p0p1 : TEXCOORD1;
                nointerpolation float2 p2 : TEXCOORD2;
                // Fixed per stroke row, so a limb keeps its normal window and edge shape while it moves.
                nointerpolation float2 normalRandom : TEXCOORD3;
                nointerpolation uint noiseSeed : TEXCOORD4;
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
                Stroke stroke = _Strokes[instanceID];

                // Every vertex at the same clip position: a zero-area quad that rasterizes nothing.
                Varyings output = (Varyings)0;
                if (stroke.planeAnchor.w == 0)
                    return output;

                // Keep the plane past the near clip so the quad is never clipped away.
                float anchorDepth = -TransformWorldToView(stroke.planeAnchor.xyz).z;
                float planeDepth = max(anchorDepth + _StrokeDepthOffset, _ProjectionParams.y * 1.01);

                float2 p0 = ProjectOntoPlane(stroke.p0.xyz, planeDepth);
                float2 p1 = ProjectOntoPlane(stroke.p1.xyz, planeDepth);
                float2 p2 = ProjectOntoPlane(stroke.p2.xyz, planeDepth);

                float2 rectMin = min(min(p0, p1), p2) - _StrokeBoundsPadding;
                float2 rectMax = max(max(p0, p1), p2) + _StrokeBoundsPadding;
                float2 positionPlane = lerp(rectMin, rectMax, QuadCorners[vertexID]);

                output.positionCS = TransformWViewToHClip(float3(positionPlane, -planeDepth));
                output.positionPlane = positionPlane;
                output.p0p1 = float4(p0, p1);
                output.p2 = p2;
                uint hashA = Pcg(instanceID);
                uint hashB = Pcg(hashA);
                output.normalRandom = float2(UnitFloat(hashA), UnitFloat(hashB));
                output.noiseSeed = Pcg(hashB);
                return output;
            }

            float Coverage(float distance)
            {
                return saturate(0.5 - distance / max(fwidth(distance), 1e-6));
            }

            float4 Frag(Varyings input) : SV_Target
            {
                QuadraticBezier curve;
                curve.p0 = input.p0p1.xy;
                curve.p1 = input.p0p1.zw;
                curve.p2 = input.p2;

                StrokeSample stroke = SampleStroke(input.positionPlane, curve);
                float radius = StrokeRadius(input.positionPlane, curve);
                float brushRadius = radius * (1.0 + EdgeNoise(stroke, input.noiseSeed) * _EdgeNoiseStrength);
                float perforation = TipMask(stroke) * _TipPerforationStrength * TipPerforation(stroke, Pcg(input.noiseSeed ^ 0x9E3779B9u));
                float perforatedRadius = brushRadius * (1.0 - perforation);

                float4 color = _StrokeColor;
                float2 lighting = NormalLighting(stroke, radius, input.normalRandom);
                color.rgb = color.rgb * lighting.x + _HighlightColor.rgb * lighting.y;
                color.a *= Coverage(stroke.distance - perforatedRadius);
                clip(color.a - 0.001);
                return color;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
