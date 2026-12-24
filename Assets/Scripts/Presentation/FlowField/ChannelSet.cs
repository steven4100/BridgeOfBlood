using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Artist parameters for procedural channel layout. Distances are playfield units.
/// </summary>
[Serializable]
public struct ChannelGenerationParams
{
    [Tooltip("Channels per 100 playfield units along the edge perpendicular to flow.")]
    public float density;
    [Tooltip("Mean channel heading in playfield space.")]
    public Vector2 flowDirection;
    [Tooltip("Random heading offset from the mean, in degrees.")]
    public float directionVarianceDegrees;
    [Tooltip("Heading change per playfield unit from noise, in radians.")]
    public float curvature;
    [Tooltip("Spatial frequency of heading noise, in 1 / playfield units.")]
    public float noiseFrequency;
    public uint seed;

    public static ChannelGenerationParams Default => new ChannelGenerationParams
    {
        density = 1.5f,
        flowDirection = new Vector2(1f, 0f),
        directionVarianceDegrees = 18f,
        curvature = 0.012f,
        noiseFrequency = 0.008f,
        seed = 1
    };
}

/// <summary>
/// Directed polylines packed in playfield space. Each channel is a contiguous point range.
/// Tangents are per-vertex forward headings, interpolated along a segment during queries.
/// </summary>
public sealed class ChannelSet : IDisposable
{
    public NativeList<float2> Points { get; }
    public NativeList<float2> Tangents { get; }
    public NativeList<int2> Ranges { get; }

    public int ChannelCount => Ranges.IsCreated ? Ranges.Length : 0;

    public ChannelSet(Allocator allocator)
    {
        Points = new NativeList<float2>(256, allocator);
        Tangents = new NativeList<float2>(256, allocator);
        Ranges = new NativeList<int2>(16, allocator);
    }

    public void Clear()
    {
        Points.Clear();
        Tangents.Clear();
        Ranges.Clear();
    }

    public void Dispose()
    {
        if (Points.IsCreated)
            Points.Dispose();
        if (Tangents.IsCreated)
            Tangents.Dispose();
        if (Ranges.IsCreated)
            Ranges.Dispose();
    }
}
