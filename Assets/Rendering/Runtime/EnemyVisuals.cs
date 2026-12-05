using System.Runtime.InteropServices;
using Unity.Mathematics;

/// <summary>Quadratic Bézier in world space. Each point fills a 16-byte row to match the HLSL <c>float4</c> layout.</summary>
[StructLayout(LayoutKind.Explicit, Size = 48)]
public struct QuadraticBezier
{
    /// <summary>Hand.</summary>
    [FieldOffset(0)] public float3 p0;
    /// <summary>Control point derived from shoulder and hip.</summary>
    [FieldOffset(16)] public float3 p1;
    /// <summary>Foot.</summary>
    [FieldOffset(32)] public float3 p2;
}

/// <summary>
/// GPU row for <c>BridgeOfBlood/EnemyScreenSpace</c> <c>StructuredBuffer&lt;EnemyVisuals&gt;</c>. All positions are world
/// space; the shader flattens them per camera onto a camera-facing plane through <see cref="planeAnchor"/>.
/// </summary>
/// <remarks>Every field sits in its own 16-byte row so the stride matches on D3D, Metal, and Vulkan.</remarks>
[StructLayout(LayoutKind.Explicit, Size = 144)]
public struct EnemyVisuals
{
    [FieldOffset(0)] public QuadraticBezier stroke1;
    [FieldOffset(48)] public QuadraticBezier stroke2;
    [FieldOffset(96)] public float3 headPosition;
    [FieldOffset(108)] public float headRadius;
    /// <summary>World point whose view depth places the flattening plane (the hip).</summary>
    [FieldOffset(112)] public float3 planeAnchor;
    /// <summary>1 draws the row; 0 collapses its quad (a slot with no humanoid body, such as a map object).</summary>
    [FieldOffset(124)] public float visible;
    /// <summary>World-space center of the inner head circle (the eye).</summary>
    [FieldOffset(128)] public float3 innerHeadPosition;
    /// <summary>World-space radius of the inner head circle. 0 hides the eye (e.g. a dead body).</summary>
    [FieldOffset(140)] public float innerHeadRadius;
}
