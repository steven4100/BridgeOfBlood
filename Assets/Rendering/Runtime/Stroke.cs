using System.Runtime.InteropServices;
using Unity.Mathematics;

/// <summary>Quadratic Bézier in world space. Each point fills a 16-byte row to match the HLSL <c>float4</c> layout.</summary>
[StructLayout(LayoutKind.Explicit, Size = 48)]
public struct QuadraticBezier
{
    [FieldOffset(0)] public float3 p0;
    [FieldOffset(16)] public float3 p1;
    [FieldOffset(32)] public float3 p2;
}

/// <summary>
/// GPU row for <c>BridgeOfBlood/Stroke</c> <c>StructuredBuffer&lt;Stroke&gt;</c>. One camera-facing ribbon.
/// Any system can write these and hand the buffer to <see cref="StrokeRenderer"/>.
/// </summary>
/// <remarks>Every field sits in its own 16-byte row so the stride matches on D3D, Metal, and Vulkan.</remarks>
[StructLayout(LayoutKind.Explicit, Size = 64)]
public struct Stroke
{
    [FieldOffset(0)] public QuadraticBezier curve;
    /// <summary>World point whose view depth places the flattening plane.</summary>
    [FieldOffset(48)] public float3 planeAnchor;
    /// <summary>1 draws the stroke; 0 collapses its quad.</summary>
    [FieldOffset(60)] public float visible;
}
