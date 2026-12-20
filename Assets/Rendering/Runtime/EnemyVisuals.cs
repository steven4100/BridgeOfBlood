using System.Runtime.InteropServices;
using Unity.Mathematics;

/// <summary>
/// GPU row for <c>BridgeOfBlood/EnemyScreenSpace</c> <c>StructuredBuffer&lt;EnemyVisuals&gt;</c>. The head and the eye.
/// Strokes live in a separate <see cref="Stroke"/> buffer. All positions are world space; the shader flattens them per
/// camera onto a camera-facing plane through <see cref="planeAnchor"/>.
/// </summary>
/// <remarks>Every field sits in its own 16-byte row so the stride matches on D3D, Metal, and Vulkan.</remarks>
[StructLayout(LayoutKind.Explicit, Size = 48)]
public struct EnemyVisuals
{
    [FieldOffset(0)] public float3 headPosition;
    [FieldOffset(12)] public float headRadius;
    /// <summary>World point whose view depth places the flattening plane (the hip).</summary>
    [FieldOffset(16)] public float3 planeAnchor;
    /// <summary>1 draws the row; 0 collapses its quad (a slot with no humanoid body, such as a map object).</summary>
    [FieldOffset(28)] public float visible;
    /// <summary>World-space center of the inner head circle (the eye).</summary>
    [FieldOffset(32)] public float3 innerHeadPosition;
    /// <summary>World-space radius of the inner head circle. 0 hides the eye (e.g. a dead body).</summary>
    [FieldOffset(44)] public float innerHeadRadius;
}
