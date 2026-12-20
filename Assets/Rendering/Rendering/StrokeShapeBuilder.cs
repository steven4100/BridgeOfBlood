using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>Writes one world-space <see cref="Stroke"/> per connection; row <c>i</c> is connection <c>i</c>.</summary>
[BurstCompile]
public struct BuildStrokeShapeJob : IJobParallelFor
{
    [ReadOnly] public NativeArray<float3> LocalPoints;
    [ReadOnly] public NativeArray<StrokeConnection> Connections;
    public float4x4 LocalToWorld;
    /// <summary>World-space flattening-plane anchor shared by every stroke of the shape.</summary>
    public float3 PlaneAnchor;
    [WriteOnly] public NativeArray<Stroke> OutStrokes;

    public void Execute(int index)
    {
        StrokeConnection connection = Connections[index];
        OutStrokes[index] = new Stroke
        {
            curve = new QuadraticBezier
            {
                p0 = math.transform(LocalToWorld, LocalPoints[connection.start]),
                p1 = math.transform(LocalToWorld, LocalPoints[connection.control]),
                p2 = math.transform(LocalToWorld, LocalPoints[connection.end])
            },
            planeAnchor = PlaneAnchor,
            visible = 1f
        };
    }
}
