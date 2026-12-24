using Unity.Collections;
using Unity.Mathematics;

/// <summary>
/// Closest-point queries against packed channel polylines. Burst-safe; no managed types.
/// </summary>
public static class ChannelGeometry
{
    /// <summary>
    /// Finds the closest point on one channel that lies within <paramref name="maxDistance"/>.
    /// </summary>
    public static bool TryClosestPointOnChannel(
        float2 p,
        NativeArray<float2> points,
        NativeArray<float2> tangents,
        int start,
        int count,
        float maxDistance,
        out float2 closest,
        out float2 tangent,
        out float distance)
    {
        closest = default;
        tangent = default;
        distance = maxDistance;
        if (count < 2 || maxDistance <= 0f)
            return false;

        float best = maxDistance * maxDistance;
        bool found = false;
        int last = start + count - 1;
        for (int i = start; i < last; i++)
        {
            float2 a = points[i];
            float2 b = points[i + 1];
            float2 ab = b - a;
            float abLenSq = math.lengthsq(ab);
            float t;
            float2 c;
            float2 segmentTangent;
            if (abLenSq < 1e-12f)
            {
                t = 0f;
                c = a;
                segmentTangent = tangents[i];
            }
            else
            {
                t = math.saturate(math.dot(p - a, ab) / abLenSq);
                c = a + t * ab;
                segmentTangent = math.normalizesafe(
                    math.lerp(tangents[i], tangents[i + 1], t),
                    ab * math.rsqrt(abLenSq));
            }

            float d2 = math.lengthsq(p - c);
            if (d2 >= best)
                continue;

            best = d2;
            closest = c;
            tangent = segmentTangent;
            found = true;
        }

        if (!found)
            return false;

        distance = math.sqrt(best);
        return true;
    }

    public static float2 PlayfieldPointFromTexel(int x, int y, int resolutionX, int resolutionY, float2 playfieldMin, float2 playfieldSize)
    {
        float u = (x + 0.5f) / resolutionX;
        float v = (y + 0.5f) / resolutionY;
        return playfieldMin + playfieldSize * new float2(u, v);
    }

    public static float2 PlayfieldToUv(float2 playfieldPoint, float2 playfieldMin, float2 playfieldSize)
    {
        return (playfieldPoint - playfieldMin) / playfieldSize;
    }
}
