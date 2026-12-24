using System;
using UnityEngine;

/// <summary>
/// Authored static stroke figure: object-space points and the quadratic connections between them. Drawn by
/// <see cref="StrokeShapeRenderer"/>, which copies this into its own <see cref="StrokeShapeInstance"/>. Author in
/// <c>Assets/Scenes/StrokeShapeScene.unity</c> with <see cref="StrokeShapeAuthoring"/>.
/// </summary>
[CreateAssetMenu(fileName = "StrokeShape", menuName = "BridgeOfBlood/Rendering/Stroke Shape")]
public class StrokeShape : ScriptableObject
{
    [Tooltip("Object-space points. Any point can be a start, end, or control point.")]
    public Vector3[] points = Array.Empty<Vector3>();

    [Tooltip("Each connection draws one quadratic stroke: start, control, end.")]
    public StrokeConnection[] connections = Array.Empty<StrokeConnection>();

    public StrokeStyle style = StrokeStyle.Default;

    [Tooltip("Object-space point whose view depth places the flattening plane every stroke is drawn on.")]
    public Vector3 planeAnchor;

    void OnValidate()
    {
        style.controlPointRadius = Mathf.Max(style.controlPointRadius, 0f);
        style.endRadius = Mathf.Max(style.endRadius, 0f);
        style.edgeMargin = Mathf.Max(style.edgeMargin, 0f);

        for (int i = 0; i < connections.Length; i++)
        {
            StrokeConnection connection = connections[i];
            Debug.Assert(
                IsPointIndex(connection.start) && IsPointIndex(connection.control) && IsPointIndex(connection.end),
                $"{name}: connection {i} references a point outside 0..{points.Length - 1}.",
                this);
        }
    }

    bool IsPointIndex(int index) => index >= 0 && index < points.Length;
}
