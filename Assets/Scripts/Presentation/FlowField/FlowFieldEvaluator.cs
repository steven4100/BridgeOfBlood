using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Evaluation parameters. Distances and vector magnitudes are playfield units.
/// </summary>
[Serializable]
public struct FlowFieldParams
{
    public float attractionStrength;
    public float longitudinalStrength;
    public float influenceRadius;
    [Tooltip("Full width of the flow ribbon in playfield units. Gather pulls in from outside; inside the ribbon radial force is zero.")]
    public float channelWidth;
    public Vector2Int resolution;

    public static FlowFieldParams Default => new FlowFieldParams
    {
        attractionStrength = 80f,
        longitudinalStrength = 120f,
        influenceRadius = 80f,
        channelWidth = 40f,
        resolution = new Vector2Int(256, 128)
    };

    public int2 ResolutionClamped =>
        new int2(math.max(1, resolution.x), math.max(1, resolution.y));
}

/// <summary>
/// Per-texel flow: gather toward a ribbon of <see cref="ChannelWidth"/>, then along-channel tangent inside it.
/// Overlapping channels are combined with a partition-of-unity blend.
/// </summary>
[BurstCompile]
public struct EvaluateFlowFieldJob : IJobParallelFor
{
    public const int LutSize = 256;

    [ReadOnly] public NativeArray<float2> Points;
    [ReadOnly] public NativeArray<float2> Tangents;
    [ReadOnly] public NativeArray<int2> Ranges;
    [ReadOnly] public NativeArray<float> AttractionLut;
    [ReadOnly] public NativeArray<float> LongitudinalLut;
    [WriteOnly] public NativeArray<float2> Flow;
    public int ResolutionX;
    public int ResolutionY;
    public float2 PlayfieldMin;
    public float2 PlayfieldSize;
    public float AttractionStrength;
    public float LongitudinalStrength;
    public float InfluenceRadius;
    public float ChannelWidth;

    public void Execute(int index)
    {
        if (InfluenceRadius <= 0f)
        {
            Flow[index] = default;
            return;
        }

        int x = index % ResolutionX;
        int y = index / ResolutionX;
        float2 p = ChannelGeometry.PlayfieldPointFromTexel(
            x, y, ResolutionX, ResolutionY, PlayfieldMin, PlayfieldSize);

        float2 accum = default;
        float weightSum = 0f;
        for (int c = 0; c < Ranges.Length; c++)
        {
            int2 range = Ranges[c];
            if (!ChannelGeometry.TryClosestPointOnChannel(
                    p, Points, Tangents, range.x, range.y, InfluenceRadius,
                    out float2 closest, out float2 tangent, out float distance))
                continue;

            float n = math.saturate(distance / InfluenceRadius);
            float weight = 1f - n;
            weight *= weight;
            if (weight <= 0f)
                continue;

            float halfWidth = math.min(math.max(ChannelWidth, 0f) * 0.5f, InfluenceRadius);
            float2 attraction = RadialFlow(p, closest, distance, n, halfWidth);

            float nLong = LongitudinalNormalized(distance, halfWidth);
            float longitudinalMag = LongitudinalStrength * SampleLut(LongitudinalLut, nLong);
            float2 longitudinal = tangent * longitudinalMag;

            accum += weight * (attraction + longitudinal);
            weightSum += weight;
        }

        Flow[index] = weightSum > 0f ? accum / weightSum : default;
    }

    float2 RadialFlow(float2 p, float2 closest, float distance, float n, float halfWidth)
    {
        if (distance <= halfWidth || distance <= 1e-5f)
            return default;
        return (closest - p) * (AttractionStrength * SampleLut(AttractionLut, n) / distance);
    }

    float LongitudinalNormalized(float distance, float halfWidth)
    {
        float span = InfluenceRadius - halfWidth;
        if (span <= 1e-5f)
            return distance > halfWidth ? 1f : 0f;
        return math.saturate((distance - halfWidth) / span);
    }

    static float SampleLut(NativeArray<float> lut, float t)
    {
        t = math.saturate(t);
        float x = t * (lut.Length - 1);
        int i = (int)math.floor(x);
        int j = math.min(i + 1, lut.Length - 1);
        return math.lerp(lut[i], lut[j], x - i);
    }
}

/// <summary>
/// Owns the native flow buffer and the RG float texture uploaded from a Burst fill.
/// Regenerates only when the caller asks.
/// </summary>
public sealed class FlowFieldEvaluator : IDisposable
{
    NativeArray<float2> _flow;
    NativeArray<float> _attractionLut;
    NativeArray<float> _longitudinalLut;
    Texture2D _texture;
    int2 _resolution;
    float2 _playfieldMin;
    float2 _playfieldSize;

    public Texture2D Texture => _texture;
    public NativeArray<float2> Flow => _flow;
    public int2 Resolution => _resolution;
    public float MaxMagnitude { get; private set; }

    public void Evaluate(
        ChannelSet channels,
        in FlowFieldParams field,
        Rect playfield,
        AnimationCurve attractionFalloff,
        AnimationCurve longitudinalFalloff)
    {
        int2 resolution = field.ResolutionClamped;
        int count = resolution.x * resolution.y;
        EnsureFlow(count);
        EnsureLuts();
        BakeCurve(attractionFalloff, _attractionLut);
        BakeCurve(longitudinalFalloff, _longitudinalLut);

        _resolution = resolution;
        _playfieldMin = new float2(playfield.xMin, playfield.yMin);
        _playfieldSize = new float2(playfield.width, playfield.height);

        var job = new EvaluateFlowFieldJob
        {
            Points = channels.Points.AsArray(),
            Tangents = channels.Tangents.AsArray(),
            Ranges = channels.Ranges.AsArray(),
            AttractionLut = _attractionLut,
            LongitudinalLut = _longitudinalLut,
            Flow = _flow,
            ResolutionX = resolution.x,
            ResolutionY = resolution.y,
            PlayfieldMin = _playfieldMin,
            PlayfieldSize = _playfieldSize,
            AttractionStrength = field.attractionStrength,
            LongitudinalStrength = field.longitudinalStrength,
            InfluenceRadius = field.influenceRadius,
            ChannelWidth = field.channelWidth
        };
        int batch = math.max(1, count / 32);
        job.Schedule(count, batch).Complete();

        MaxMagnitude = ComputeMaxMagnitude();
        UploadTexture(resolution);
    }

    public float2 SampleBilinear(float2 playfieldPosition)
    {
        if (!_flow.IsCreated || _resolution.x <= 0 || _playfieldSize.x <= 0f || _playfieldSize.y <= 0f)
            return default;

        float2 uv = ChannelGeometry.PlayfieldToUv(playfieldPosition, _playfieldMin, _playfieldSize);
        uv = math.saturate(uv);
        float fx = uv.x * _resolution.x - 0.5f;
        float fy = uv.y * _resolution.y - 0.5f;
        int x0 = math.clamp((int)math.floor(fx), 0, _resolution.x - 1);
        int y0 = math.clamp((int)math.floor(fy), 0, _resolution.y - 1);
        int x1 = math.min(x0 + 1, _resolution.x - 1);
        int y1 = math.min(y0 + 1, _resolution.y - 1);
        float tx = math.saturate(fx - x0);
        float ty = math.saturate(fy - y0);
        float2 a = _flow[y0 * _resolution.x + x0];
        float2 b = _flow[y0 * _resolution.x + x1];
        float2 c = _flow[y1 * _resolution.x + x0];
        float2 d = _flow[y1 * _resolution.x + x1];
        return math.lerp(math.lerp(a, b, tx), math.lerp(c, d, tx), ty);
    }

    public void Dispose()
    {
        if (_flow.IsCreated)
            _flow.Dispose();
        if (_attractionLut.IsCreated)
            _attractionLut.Dispose();
        if (_longitudinalLut.IsCreated)
            _longitudinalLut.Dispose();
        if (_texture != null)
        {
            UnityEngine.Object.Destroy(_texture);
            _texture = null;
        }
    }

    void EnsureFlow(int count)
    {
        if (_flow.IsCreated && _flow.Length == count)
            return;
        if (_flow.IsCreated)
            _flow.Dispose();
        _flow = new NativeArray<float2>(count, Allocator.Persistent);
    }

    void EnsureLuts()
    {
        if (!_attractionLut.IsCreated)
            _attractionLut = new NativeArray<float>(EvaluateFlowFieldJob.LutSize, Allocator.Persistent);
        if (!_longitudinalLut.IsCreated)
            _longitudinalLut = new NativeArray<float>(EvaluateFlowFieldJob.LutSize, Allocator.Persistent);
    }

    static void BakeCurve(AnimationCurve curve, NativeArray<float> lut)
    {
        int n = lut.Length;
        float denom = n - 1;
        for (int i = 0; i < n; i++)
            lut[i] = curve.Evaluate(i / denom);
    }

    float ComputeMaxMagnitude()
    {
        float max = 0f;
        for (int i = 0; i < _flow.Length; i++)
            max = math.max(max, math.length(_flow[i]));
        return max;
    }

    void UploadTexture(int2 resolution)
    {
        if (_texture == null || _texture.width != resolution.x || _texture.height != resolution.y)
        {
            if (_texture != null)
                UnityEngine.Object.Destroy(_texture);

            _texture = new Texture2D(resolution.x, resolution.y, TextureFormat.RGFloat, 1, true)
            {
                name = "BloodFlowField",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        _texture.SetPixelData(_flow, 0);
        _texture.Apply(false, false);
    }
}
