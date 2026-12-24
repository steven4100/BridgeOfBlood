using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Seeds channels along the upstream playfield edge and integrates noisy headings downstream.
/// </summary>
public sealed class NoiseDirectedChannelGenerator : IChannelGenerator
{
    const float SpacingDivisor = 80f;
    const float MinStep = 8f;
    const float MarginFraction = 0.08f;
    const float EdgeJitter = 0.8f;
    const int MinResampledPoints = 3;

    public void Generate(in ChannelGenerationParams parameters, Rect playfield, ChannelSet destination)
    {
        destination.Clear();

        float2 dir = math.normalizesafe((float2)parameters.flowDirection, new float2(1f, 0f));
        float2 min = new float2(playfield.xMin, playfield.yMin);
        float2 max = new float2(playfield.xMax, playfield.yMax);
        float longSide = math.max(playfield.width, playfield.height);
        float margin = MarginFraction * longSide;
        float step = math.max(MinStep, math.min(playfield.width, playfield.height) / SpacingDivisor);
        float resampleSpacing = step;
        float minLength = step * (MinResampledPoints - 1);
        int maxSteps = (int)math.ceil((math.length(max - min) + margin * 2f) / step) + 8;
        float2 expandedMin = min - margin;
        float2 expandedMax = max + margin;
        float varianceRad = math.radians(parameters.directionVarianceDegrees);
        var rng = Unity.Mathematics.Random.CreateFromIndex(parameters.seed);

        GetUpstreamEdge(playfield, dir, margin, out float2 edgeOrigin, out float2 edgeSpan);
        float edgeLength = math.length(edgeSpan);
        int channelCount = math.max(0, (int)math.round(parameters.density * math.max(edgeLength, 1e-4f) / 100f));
        if (channelCount == 0 || edgeLength < 1e-4f)
            return;

        float2 edgeDir = edgeSpan / edgeLength;
        var raw = new NativeList<float2>(64, Allocator.Temp);
        for (int i = 0; i < channelCount; i++)
        {
            float t = (i + 0.5f) / channelCount;
            float jitterT = (rng.NextFloat() - 0.5f) * EdgeJitter / channelCount;
            t = math.saturate(t + jitterT);
            float2 origin = edgeOrigin + edgeDir * (t * edgeLength);
            float heading = math.atan2(dir.y, dir.x) + rng.NextFloat(-varianceRad, varianceRad);
            float2 noiseOffset = new float2(i * 19.17f + 3.1f, rng.NextFloat() * 64f);

            raw.Clear();
            raw.Add(origin);
            float2 pos = origin;
            bool enteredPlayfield = Contains(pos, min, max);
            for (int stepIndex = 0; stepIndex < maxSteps; stepIndex++)
            {
                float2 noisePos = pos * parameters.noiseFrequency + noiseOffset;
                heading += noise.snoise(noisePos) * parameters.curvature * step;
                float2 headingDir = new float2(math.cos(heading), math.sin(heading));
                pos += headingDir * step;
                raw.Add(pos);

                if (Contains(pos, min, max))
                    enteredPlayfield = true;
                else if (enteredPlayfield && !Contains(pos, expandedMin, expandedMax))
                    break;
            }

            if (!enteredPlayfield)
                continue;

            AppendResampled(raw, resampleSpacing, minLength, destination);
        }

        raw.Dispose();
    }

    static void GetUpstreamEdge(Rect playfield, float2 dir, float margin, out float2 edgeOrigin, out float2 edgeSpan)
    {
        if (math.abs(dir.x) >= math.abs(dir.y))
        {
            float x = dir.x >= 0f ? playfield.xMin - margin : playfield.xMax + margin;
            edgeOrigin = new float2(x, playfield.yMin);
            edgeSpan = new float2(0f, playfield.height);
            return;
        }

        float y = dir.y >= 0f ? playfield.yMin - margin : playfield.yMax + margin;
        edgeOrigin = new float2(playfield.xMin, y);
        edgeSpan = new float2(playfield.width, 0f);
    }

    static bool Contains(float2 p, float2 min, float2 max) =>
        p.x >= min.x && p.y >= min.y && p.x <= max.x && p.y <= max.y;

    static void AppendResampled(NativeList<float2> raw, float spacing, float minLength, ChannelSet destination)
    {
        if (raw.Length < 2)
            return;

        int start = destination.Points.Length;
        destination.Points.Add(raw[0]);
        float accumulated = 0f;
        for (int i = 1; i < raw.Length; i++)
        {
            float2 a = raw[i - 1];
            float2 b = raw[i];
            float2 delta = b - a;
            float length = math.length(delta);
            if (length < 1e-6f)
                continue;

            float2 unit = delta / length;
            float remaining = length;
            float2 cursor = a;
            while (accumulated + remaining >= spacing)
            {
                float need = spacing - accumulated;
                cursor += unit * need;
                destination.Points.Add(cursor);
                remaining -= need;
                accumulated = 0f;
            }

            accumulated += remaining;
        }

        float2 last = raw[raw.Length - 1];
        if (math.lengthsq(destination.Points[destination.Points.Length - 1] - last) > 1e-6f)
            destination.Points.Add(last);

        int count = destination.Points.Length - start;
        if (count < MinResampledPoints || ResampledLength(destination.Points, start, count) < minLength)
        {
            destination.Points.Resize(start, NativeArrayOptions.UninitializedMemory);
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (i < count - 1)
            {
                float2 segment = destination.Points[start + i + 1] - destination.Points[start + i];
                destination.Tangents.Add(math.normalizesafe(segment, new float2(1f, 0f)));
            }
            else
                destination.Tangents.Add(destination.Tangents[destination.Tangents.Length - 1]);
        }

        destination.Ranges.Add(new int2(start, count));
    }

    static float ResampledLength(NativeList<float2> points, int start, int count)
    {
        float length = 0f;
        int last = start + count - 1;
        for (int i = start; i < last; i++)
            length += math.length(points[i + 1] - points[i]);
        return length;
    }
}
