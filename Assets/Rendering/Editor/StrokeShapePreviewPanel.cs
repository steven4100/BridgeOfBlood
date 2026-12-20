using System;
using System.Collections.Generic;
using Unity.Collections.LowLevel.Unsafe;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Bottom-of-window previews for <see cref="StrokeShapeEditorWindow"/>, both seen from one orbit camera. The left
/// pane draws points, curves, and control hulls; the right pane renders the shape through
/// <see cref="StrokeRenderer"/>, which is the flattened 2D output a camera at that angle sees.
/// </summary>
/// <remarks>
/// Clicking near a point in either pane reports it through <see cref="PointClicked"/>; dragging after that reports a
/// world-space offset in the camera plane. Dragging empty space orbits. The window owns selection and edits.
/// </remarks>
sealed class StrokeShapePreviewPanel : IDisposable
{
    // Preview-scene layer the stroke draw is tagged with; only the stroke camera renders it.
    const int PreviewLayer = 31;
    const float FieldOfView = 30f;
    const int CurveSegments = 16;
    const float PointSizeInPoints = 8f;
    const float PickRadiusInPoints = 8f;
    const float OrbitDegreesPerPoint = 0.4f;
    const int GridHalfLines = 20;

    enum DragMode { None, Orbit, Point }

    static readonly Color BackgroundColor = new Color(0.13f, 0.13f, 0.14f, 1f);
    static readonly Color GridColor = new Color(1f, 1f, 1f, 0.07f);
    static readonly Color CurveColor = new Color(1f, 1f, 1f, 0.9f);
    static readonly Color HullColor = new Color(1f, 1f, 1f, 0.3f);

    readonly PreviewRenderUtility _pointView = new PreviewRenderUtility();
    readonly PreviewRenderUtility _strokeView = new PreviewRenderUtility();
    readonly List<Stroke> _rows = new List<Stroke>();
    readonly HashSet<int> _controlPoints = new HashSet<int>();
    readonly Material _lineMaterial = CreateLineMaterial();
    GraphicsBuffer _strokes;

    Vector3 _pivot;
    float _yaw = 30f;
    float _pitch = 15f;
    float _distance = 4f;

    DragMode _dragMode;
    bool _dragMoved;
    Rect _dragPane;
    Vector3 _dragPoint;
    Vector3 _dragOffset;

    public bool Orthographic { get; set; }

    /// <summary>A point was clicked: index, and whether Shift was held.</summary>
    public Action<int, bool> PointClicked;
    /// <summary>The first drag after clicking a point.</summary>
    public Action PointDragStarted;
    /// <summary>World-space offset in the camera plane since the drag started.</summary>
    public Action<Vector3> PointDragged;
    public Action PointDragEnded;
    /// <summary>A click (no drag) on empty space without Shift.</summary>
    public Action EmptyClicked;

    public void Dispose()
    {
        _pointView.Cleanup();
        _strokeView.Cleanup();
        _strokes?.Release();
        UnityEngine.Object.DestroyImmediate(_lineMaterial);
    }

    /// <summary>Centers the orbit on the shape and backs off until it fits.</summary>
    public void Frame(StrokeShape shape)
    {
        Bounds bounds = ComputeBounds(shape);
        _pivot = bounds.center;
        float radius = Mathf.Max(bounds.extents.magnitude, 0.25f);
        _distance = radius / Mathf.Sin(FieldOfView * 0.5f * Mathf.Deg2Rad) * 1.1f;
    }

    /// <summary>
    /// Click a point to select it, drag it to move, drag empty space to orbit, scroll to zoom. Call before
    /// <see cref="Draw"/> for every event.
    /// </summary>
    public void HandleInput(Rect rect, EditorWindow window, StrokeShape shape)
    {
        int id = GUIUtility.GetControlID(FocusType.Passive, rect);
        Event e = Event.current;
        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown when e.button == 0 && rect.Contains(e.mousePosition):
            {
                SplitPanes(rect, out Rect left, out Rect right);
                _dragPane = left.Contains(e.mousePosition) ? left : right;
                _dragMoved = false;
                _dragOffset = Vector3.zero;
                int picked = PickPoint(shape, _dragPane, e.mousePosition);
                if (picked >= 0)
                {
                    _dragMode = DragMode.Point;
                    _dragPoint = shape.points[picked];
                    PointClicked(picked, e.shift);
                }
                else
                {
                    _dragMode = DragMode.Orbit;
                }
                GUIUtility.hotControl = id;
                e.Use();
                window.Repaint();
                break;
            }
            case EventType.MouseDrag when GUIUtility.hotControl == id:
                if (_dragMode == DragMode.Point)
                {
                    if (!_dragMoved)
                        PointDragStarted();
                    Camera camera = PrepareCamera(_dragPane);
                    float worldPerPoint = WorldPerPoint(camera, _dragPane, _dragPoint);
                    _dragOffset += (camera.transform.right * e.delta.x - camera.transform.up * e.delta.y) * worldPerPoint;
                    PointDragged(_dragOffset);
                }
                else
                {
                    _yaw += e.delta.x * OrbitDegreesPerPoint;
                    _pitch = Mathf.Clamp(_pitch + e.delta.y * OrbitDegreesPerPoint, -89f, 89f);
                }
                _dragMoved = true;
                e.Use();
                window.Repaint();
                break;
            case EventType.MouseUp when GUIUtility.hotControl == id:
                GUIUtility.hotControl = 0;
                if (_dragMode == DragMode.Point && _dragMoved)
                    PointDragEnded();
                else if (_dragMode == DragMode.Orbit && !_dragMoved && !e.shift)
                    EmptyClicked();
                _dragMode = DragMode.None;
                e.Use();
                window.Repaint();
                break;
            case EventType.ScrollWheel when rect.Contains(e.mousePosition):
                _distance = Mathf.Max(0.05f, _distance * (1f + e.delta.y * 0.05f));
                e.Use();
                window.Repaint();
                break;
        }
    }

    public void Draw(Rect rect, StrokeShape shape, IReadOnlyList<int> selection, StrokeRenderer strokes)
    {
        if (Event.current.type != EventType.Repaint)
            return;

        SplitPanes(rect, out Rect left, out Rect right);
        DrawPointView(left, shape, selection);
        DrawStrokeView(right, shape, strokes);

        GUI.Label(new Rect(left.x + 4f, left.y + 2f, left.width - 8f, 16f), "Points & Connections", EditorStyles.whiteMiniLabel);
        GUI.Label(new Rect(right.x + 4f, right.y + 2f, right.width - 8f, 16f), "Stroke Output", EditorStyles.whiteMiniLabel);
    }

    /// <summary>Vertex-colored, alpha-blended, always on top: GL overlay lines and point quads.</summary>
    static Material CreateLineMaterial()
    {
        var material = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
        material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        material.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
        material.SetInt("_ZWrite", 0);
        material.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        return material;
    }

    static void SplitPanes(Rect rect, out Rect left, out Rect right)
    {
        float half = Mathf.Floor(rect.width * 0.5f);
        left = new Rect(rect.x, rect.y, half - 1f, rect.height);
        right = new Rect(rect.x + half + 1f, rect.y, rect.width - half - 1f, rect.height);
    }

    /// <summary>Both panes share one view, so the point-view camera answers picking for either pane.</summary>
    Camera PrepareCamera(Rect pane)
    {
        SetupCamera(_pointView, 0, pane);
        return _pointView.camera;
    }

    /// <summary>Index of the point nearest the mouse within <see cref="PickRadiusInPoints"/>, or -1.</summary>
    int PickPoint(StrokeShape shape, Rect pane, Vector2 mouse)
    {
        Camera camera = PrepareCamera(pane);
        Matrix4x4 viewProjection = camera.projectionMatrix * camera.worldToCameraMatrix;
        int best = -1;
        float bestDistanceSq = PickRadiusInPoints * PickRadiusInPoints;
        for (int i = 0; i < shape.points.Length; i++)
        {
            Vector4 clip = viewProjection * new Vector4(shape.points[i].x, shape.points[i].y, shape.points[i].z, 1f);
            if (clip.w <= 0f)
                continue;

            var gui = new Vector2(
                pane.x + (clip.x / clip.w * 0.5f + 0.5f) * pane.width,
                pane.y + (0.5f - clip.y / clip.w * 0.5f) * pane.height);
            float distanceSq = (gui - mouse).sqrMagnitude;
            if (distanceSq < bestDistanceSq)
            {
                bestDistanceSq = distanceSq;
                best = i;
            }
        }
        return best;
    }

    void SetupCamera(PreviewRenderUtility view, int cullingMask, Rect pane)
    {
        Camera camera = view.camera;
        camera.aspect = pane.width / Mathf.Max(pane.height, 1f);
        Quaternion rotation = Quaternion.Euler(_pitch, _yaw, 0f);
        camera.transform.SetPositionAndRotation(_pivot - rotation * Vector3.forward * _distance, rotation);
        camera.orthographic = Orthographic;
        camera.orthographicSize = _distance * Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad);
        view.cameraFieldOfView = FieldOfView;
        camera.nearClipPlane = Mathf.Max(0.001f, _distance * 0.01f);
        camera.farClipPlane = _distance * 10f + 100f;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = BackgroundColor;
        camera.cullingMask = cullingMask;
    }

    // ----- Points and connections -----

    void DrawPointView(Rect rect, StrokeShape shape, IReadOnlyList<int> selection)
    {
        _pointView.BeginPreview(rect, GUIStyle.none);
        SetupCamera(_pointView, 0, rect);
        _pointView.Render(true);

        Camera camera = _pointView.camera;
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = camera.targetTexture;
        GL.PushMatrix();
        GL.LoadProjectionMatrix(camera.projectionMatrix);
        GL.modelview = camera.worldToCameraMatrix;
        _lineMaterial.SetPass(0);

        GL.Begin(GL.LINES);
        DrawGridAndAxes();
        DrawConnections(shape);
        DrawAnchor(camera, rect, shape.planeAnchor);
        GL.End();

        GL.Begin(GL.QUADS);
        DrawPoints(camera, rect, shape, selection);
        GL.End();

        GL.PopMatrix();
        RenderTexture.active = previous;
        GUI.DrawTexture(rect, _pointView.EndPreview(), ScaleMode.StretchToFill, false);
    }

    void DrawGridAndAxes()
    {
        float spacing = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(_distance)) - 1f);
        float extent = spacing * GridHalfLines;
        GL.Color(GridColor);
        for (int i = -GridHalfLines; i <= GridHalfLines; i++)
        {
            float offset = i * spacing;
            Line(new Vector3(offset, 0f, -extent), new Vector3(offset, 0f, extent));
            Line(new Vector3(-extent, 0f, offset), new Vector3(extent, 0f, offset));
        }

        float axis = spacing * 5f;
        GL.Color(Handles.xAxisColor);
        Line(Vector3.zero, Vector3.right * axis);
        GL.Color(Handles.yAxisColor);
        Line(Vector3.zero, Vector3.up * axis);
        GL.Color(Handles.zAxisColor);
        Line(Vector3.zero, Vector3.forward * axis);
    }

    void DrawConnections(StrokeShape shape)
    {
        foreach (StrokeConnection connection in shape.connections)
        {
            Vector3 p0 = shape.points[connection.start];
            Vector3 p1 = shape.points[connection.control];
            Vector3 p2 = shape.points[connection.end];

            GL.Color(HullColor);
            Line(p0, p1);
            Line(p1, p2);

            GL.Color(CurveColor);
            Vector3 previous = p0;
            for (int i = 1; i <= CurveSegments; i++)
            {
                float t = i / (float)CurveSegments;
                float u = 1f - t;
                Vector3 next = u * u * p0 + 2f * u * t * p1 + t * t * p2;
                Line(previous, next);
                previous = next;
            }
        }
    }

    void DrawAnchor(Camera camera, Rect rect, Vector3 anchor)
    {
        float size = WorldPerPoint(camera, rect, anchor) * PointSizeInPoints;
        GL.Color(StrokeShapeEditorWindow.AnchorColor);
        Line(anchor - Vector3.right * size, anchor + Vector3.right * size);
        Line(anchor - Vector3.up * size, anchor + Vector3.up * size);
        Line(anchor - Vector3.forward * size, anchor + Vector3.forward * size);
    }

    void DrawPoints(Camera camera, Rect rect, StrokeShape shape, IReadOnlyList<int> selection)
    {
        _controlPoints.Clear();
        foreach (StrokeConnection connection in shape.connections)
            _controlPoints.Add(connection.control);

        Vector3 right = camera.transform.right;
        Vector3 up = camera.transform.up;
        for (int i = 0; i < shape.points.Length; i++)
        {
            Vector3 point = shape.points[i];
            if (!camera.orthographic && Vector3.Dot(point - camera.transform.position, camera.transform.forward) <= 0f)
                continue;

            bool control = _controlPoints.Contains(i);
            float half = WorldPerPoint(camera, rect, point) * PointSizeInPoints * (control ? 0.35f : 0.5f);
            Vector3 r = right * half;
            Vector3 u = up * half;
            GL.Color(Contains(selection, i) ? StrokeShapeEditorWindow.SelectedColor
                : control ? StrokeShapeEditorWindow.ControlPointColor
                : StrokeShapeEditorWindow.PointColor);
            GL.Vertex(point - r - u);
            GL.Vertex(point - r + u);
            GL.Vertex(point + r + u);
            GL.Vertex(point + r - u);
        }
    }

    /// <summary>World units covered by one GUI point at <paramref name="position"/>'s depth.</summary>
    static float WorldPerPoint(Camera camera, Rect rect, Vector3 position)
    {
        float viewHeight = camera.orthographic
            ? 2f * camera.orthographicSize
            : 2f * Vector3.Dot(position - camera.transform.position, camera.transform.forward)
                * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
        return viewHeight / Mathf.Max(rect.height, 1f);
    }

    static void Line(Vector3 a, Vector3 b)
    {
        GL.Vertex(a);
        GL.Vertex(b);
    }

    static bool Contains(IReadOnlyList<int> list, int value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
                return true;
        }
        return false;
    }

    // ----- Stroke output -----

    void DrawStrokeView(Rect rect, StrokeShape shape, StrokeRenderer strokes)
    {
        _strokeView.BeginPreview(rect, GUIStyle.none);
        SetupCamera(_strokeView, 1 << PreviewLayer, rect);

        int count = shape.connections.Length;
        if (count > 0)
        {
            UploadStrokes(shape);
            strokes.Draw(_strokes, count, shape.style, 0f, _strokeView.camera, PreviewLayer);
        }

        _strokeView.Render(true);
        GUI.DrawTexture(rect, _strokeView.EndPreview(), ScaleMode.StretchToFill, false);
    }

    void UploadStrokes(StrokeShape shape)
    {
        _rows.Clear();
        foreach (StrokeConnection connection in shape.connections)
        {
            _rows.Add(new Stroke
            {
                curve = new QuadraticBezier
                {
                    p0 = shape.points[connection.start],
                    p1 = shape.points[connection.control],
                    p2 = shape.points[connection.end]
                },
                planeAnchor = shape.planeAnchor,
                visible = 1f
            });
        }

        if (_strokes == null || _strokes.count < _rows.Count)
        {
            _strokes?.Release();
            _strokes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(_rows.Count), UnsafeUtility.SizeOf<Stroke>());
        }
        _strokes.SetData(_rows);
    }

    static Bounds ComputeBounds(StrokeShape shape)
    {
        var bounds = new Bounds(shape.planeAnchor, Vector3.zero);
        foreach (Vector3 point in shape.points)
            bounds.Encapsulate(point);
        return bounds;
    }
}
