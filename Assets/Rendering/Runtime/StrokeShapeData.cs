using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>One quadratic stroke between authored points: indices into the shape's point list.</summary>
[Serializable]
public struct StrokeConnection
{
    public int start;
    public int control;
    public int end;
}

/// <summary>Width and color shared by every stroke in one draw.</summary>
[Serializable]
public struct StrokeStyle
{
    [Tooltip("World-space stroke half-width at the control point.")]
    public float controlPointRadius;

    [Tooltip("World-space stroke half-width at the start and end points.")]
    public float endRadius;

    [Tooltip("World units added beyond the stroke so the antialiased edge is not clipped by the quad.")]
    public float edgeMargin;

    public Color color;

    public static StrokeStyle Default => new StrokeStyle
    {
        controlPointRadius = 0.08f,
        endRadius = 0.03f,
        edgeMargin = 0.05f,
        color = Color.white
    };
}

/// <summary>
/// Runtime copy of a <see cref="StrokeShape"/>. Owned by one <see cref="StrokeShapeRenderer"/>; changes here never
/// reach the asset. Call <see cref="Dispose"/> when done.
/// </summary>
public sealed class StrokeShapeInstance : IDisposable
{
    /// <summary>Object-space points.</summary>
    public NativeArray<float3> localPoints;
    public NativeArray<StrokeConnection> connections;
    public StrokeStyle style;
    /// <summary>Object-space point whose view depth places the flattening plane.</summary>
    public float3 planeAnchor;

    public int ConnectionCount => connections.Length;

    public static StrokeShapeInstance CopyFrom(StrokeShape shape)
    {
        var instance = new StrokeShapeInstance
        {
            localPoints = new NativeArray<float3>(shape.points.Length, Allocator.Persistent),
            connections = new NativeArray<StrokeConnection>(shape.connections, Allocator.Persistent),
            style = shape.style,
            planeAnchor = shape.planeAnchor
        };
        for (int i = 0; i < shape.points.Length; i++)
            instance.localPoints[i] = shape.points[i];
        return instance;
    }

    public void Dispose()
    {
        localPoints.Dispose();
        connections.Dispose();
    }
}
