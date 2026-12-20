using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Draws an authored <see cref="StrokeShape"/> through <see cref="StrokeRenderer"/>. On enable the asset is copied into
/// this component's own <see cref="StrokeShapeInstance"/>; each frame the instance's object-space points are moved by
/// this Transform into world-space <see cref="Stroke"/> rows in a <see cref="StrokeBuffer"/>.
/// </summary>
/// <remarks>
/// Play mode draws from <c>LateUpdate</c>. Edit mode draws from <see cref="RenderPipelineManager.beginContextRendering"/>
/// so the shape shows in the Scene view without a player loop update (used by the Stroke Shape Editor preview).
/// </remarks>
[ExecuteAlways]
public class StrokeShapeRenderer : MonoBehaviour
{
    const int JobBatchSize = 64;

    [SerializeField] StrokeShape shape;
    [Tooltip("Draws the strokes this shape emits.")]
    [SerializeField] StrokeRenderer strokes;
    [Tooltip("World units added to the shape's distance from the camera. Negative draws it in front without shifting it on screen.")]
    [SerializeField] float depthOffset;

    StrokeShapeInstance _instance;
    StrokeShape _boundShape;
    readonly StrokeBuffer _strokeBuffer = new StrokeBuffer();

    public StrokeShapeInstance Instance => _instance;

    void OnEnable()
    {
        Bind();
        RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
    }

    void OnDisable()
    {
        RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
        Release();
        _strokeBuffer.Dispose();
    }

    /// <summary>Replaces the runtime instance with a fresh copy of <paramref name="newShape"/>.</summary>
    public void SetShape(StrokeShape newShape)
    {
        shape = newShape;
        Bind();
    }

    [ContextMenu("Reload Shape")]
    void ReloadShape() => Bind();

    void LateUpdate()
    {
        if (Application.isPlaying)
            Render();
    }

    void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
    {
        if (Application.isPlaying)
            return;

        // Editor previews (inspector thumbnails, the Stroke Shape Editor panes) render their own context; skip them.
        foreach (Camera camera in cameras)
        {
            if (camera.cameraType == CameraType.SceneView || camera.cameraType == CameraType.Game)
            {
                Render();
                return;
            }
        }
    }

    void Render()
    {
        if (shape != _boundShape)
            Bind();
        if (_instance == null)
            return;

        int count = _instance.ConnectionCount;
        if (count == 0)
            return;

        float4x4 localToWorld = transform.localToWorldMatrix;
        NativeArray<Stroke> rows = _strokeBuffer.Write(count);
        JobHandle build = new BuildStrokeShapeJob
        {
            LocalPoints = _instance.localPoints,
            Connections = _instance.connections,
            LocalToWorld = localToWorld,
            PlaneAnchor = math.transform(localToWorld, _instance.planeAnchor),
            OutStrokes = rows
        }.Schedule(count, JobBatchSize);
        build.Complete();
        GraphicsBuffer buffer = _strokeBuffer.EndWrite(count);
        strokes.Draw(buffer, count, _instance.style, depthOffset);
    }

    void Bind()
    {
        Release();
        _boundShape = shape;
        // Edit mode tolerates an unwired component while it is being set up in the Inspector.
        Debug.Assert(Application.isPlaying == false || (shape != null && strokes != null),
            "StrokeShapeRenderer needs a StrokeShape and a StrokeRenderer.", this);
        if (shape == null || strokes == null)
            return;

        _instance = StrokeShapeInstance.CopyFrom(shape);
    }

    void Release()
    {
        if (_instance == null)
            return;

        _instance.Dispose();
        _instance = null;
    }
}
