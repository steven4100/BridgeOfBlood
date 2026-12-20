using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Shader iteration harness: draws one <see cref="Stroke"/> from <see cref="start"/> to <see cref="end"/> through
/// <see cref="StrokeRenderer"/>. Move the Transforms in the Scene view and tune <c>Stroke.mat</c> live.
/// </summary>
/// <remarks>Draws in edit mode too, the same way as <see cref="StrokeShapeRenderer"/>.</remarks>
[ExecuteAlways]
public class StrokeTestBed : MonoBehaviour
{
    const int GizmoSegments = 16;

    [SerializeField] StrokeRenderer strokes;
    [SerializeField] Transform start;
    [SerializeField] Transform end;
    [Tooltip("Optional. When unset the control point is the start-end midpoint plus Control Offset.")]
    [SerializeField] Transform control;
    [Tooltip("World offset from the start-end midpoint, used when Control is unset.")]
    [SerializeField] Vector3 controlOffset = new Vector3(0f, 0.3f, 0f);
    [SerializeField] StrokeStyle style = StrokeStyle.Default;
    [Tooltip("World units added to the stroke's distance from the camera.")]
    [SerializeField] float depthOffset;

    readonly StrokeBuffer _strokeBuffer = new StrokeBuffer();

    void OnEnable()
    {
        RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
    }

    void OnDisable()
    {
        RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
        _strokeBuffer.Dispose();
    }

    void LateUpdate()
    {
        if (Application.isPlaying)
            Render();
    }

    void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
    {
        if (Application.isPlaying)
            return;

        foreach (Camera camera in cameras)
        {
            if (camera.cameraType == CameraType.SceneView || camera.cameraType == CameraType.Game)
            {
                Render();
                return;
            }
        }
    }

    Vector3 ControlPoint() =>
        control != null ? control.position : (start.position + end.position) * 0.5f + controlOffset;

    void Render()
    {
        float3 p0 = start.position;
        float3 p2 = end.position;
        NativeArray<Stroke> rows = _strokeBuffer.Write(1);
        rows[0] = new Stroke
        {
            curve = new QuadraticBezier { p0 = p0, p1 = ControlPoint(), p2 = p2 },
            planeAnchor = (p0 + p2) * 0.5f,
            visible = 1f
        };
        GraphicsBuffer buffer = _strokeBuffer.EndWrite(1);
        strokes.Draw(buffer, 1, style, depthOffset);
    }

    void OnDrawGizmosSelected()
    {
        Vector3 p0 = start.position;
        Vector3 p1 = ControlPoint();
        Vector3 p2 = end.position;
        Gizmos.color = new Color(1f, 1f, 1f, 0.3f);
        Gizmos.DrawLine(p0, p1);
        Gizmos.DrawLine(p1, p2);
        Gizmos.DrawWireSphere(p1, style.endRadius);

        Gizmos.color = Color.yellow;
        Vector3 previous = p0;
        for (int i = 1; i <= GizmoSegments; i++)
        {
            float t = i / (float)GizmoSegments;
            float u = 1f - t;
            Vector3 next = u * u * p0 + 2f * u * t * p1 + t * t * p2;
            Gizmos.DrawLine(previous, next);
            previous = next;
        }
    }
}
