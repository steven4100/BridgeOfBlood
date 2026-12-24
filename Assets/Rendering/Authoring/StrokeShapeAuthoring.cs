using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Edit-mode authoring root for a <see cref="StrokeShape"/>. Each stroke is a child Transform whose first three
/// <see cref="StrokeShapePoint"/> children are start, control, and end. The manager walks the hierarchy, builds
/// those strokes, and draws them live through <see cref="StrokeRenderer"/> the same way as <see cref="StrokeTestBed"/>.
/// </summary>
[ExecuteAlways]
public class StrokeShapeAuthoring : MonoBehaviour
{
    public const string PlaneAnchorName = "Plane Anchor";
    const int PointsPerStroke = 3;

    [Tooltip("Draws the strokes this shape emits.")]
    [SerializeField] StrokeRenderer strokes;
    [SerializeField] StrokeStyle style = StrokeStyle.Default;
    [Tooltip("World units added to the shape's distance from the camera.")]
    [SerializeField] float depthOffset;
    [Tooltip("World point whose view depth places the flattening plane every stroke is drawn on.")]
    [SerializeField] Transform planeAnchor;
    [Tooltip("Asset this hierarchy bakes into and loads from.")]
    [SerializeField] StrokeShape targetShape;

    readonly StrokeBuffer _strokeBuffer = new StrokeBuffer();
    readonly List<AuthoredStroke> _authoredStrokes = new List<AuthoredStroke>();
    readonly List<Transform> _bakePoints = new List<Transform>();
    readonly Dictionary<Transform, int> _bakeIndex = new Dictionary<Transform, int>();
    readonly List<Transform> _pointScratch = new List<Transform>();

    public StrokeShape TargetShape
    {
        get => targetShape;
        set => targetShape = value;
    }

    public StrokeStyle Style
    {
        get => style;
        set => style = value;
    }

    void OnEnable()
    {
        RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
    }

    void OnDisable()
    {
        RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
        _strokeBuffer.Dispose();
    }

    void OnValidate()
    {
        style.controlPointRadius = Mathf.Max(style.controlPointRadius, 0f);
        style.endRadius = Mathf.Max(style.endRadius, 0f);
        style.edgeMargin = Mathf.Max(style.edgeMargin, 0f);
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

    void Render()
    {
        Debug.Assert(Application.isPlaying == false || (strokes != null && planeAnchor != null),
            "StrokeShapeAuthoring needs a StrokeRenderer and a plane anchor.", this);
        if (strokes == null || planeAnchor == null)
            return;

        CollectStrokes();
        int count = _authoredStrokes.Count;
        if (count == 0)
            return;

        float3 anchor = planeAnchor.position;
        NativeArray<Stroke> rows = _strokeBuffer.Write(count);
        for (int i = 0; i < count; i++)
        {
            AuthoredStroke stroke = _authoredStrokes[i];
            rows[i] = new Stroke
            {
                curve = new QuadraticBezier
                {
                    p0 = (float3)stroke.start.position,
                    p1 = (float3)stroke.control.position,
                    p2 = (float3)stroke.end.position
                },
                planeAnchor = anchor,
                visible = 1f
            };
        }

        GraphicsBuffer buffer = _strokeBuffer.EndWrite(count);
        strokes.Draw(buffer, count, style, depthOffset);
    }

    /// <summary>
    /// Walks the hierarchy and treats every Transform whose first three children are
    /// <see cref="StrokeShapePoint"/>s as one quadratic: child 0 start, child 1 control, child 2 end.
    /// </summary>
    void CollectStrokes()
    {
        _authoredStrokes.Clear();
        CollectStrokes(transform);
    }

    void CollectStrokes(Transform node)
    {
        if (node == planeAnchor)
            return;

        if (node != transform && TryReadStroke(node, out AuthoredStroke stroke))
            _authoredStrokes.Add(stroke);

        for (int i = 0; i < node.childCount; i++)
            CollectStrokes(node.GetChild(i));
    }

    bool TryReadStroke(Transform node, out AuthoredStroke stroke)
    {
        stroke = default;
        CollectPointChildren(node, _pointScratch);
        if (_pointScratch.Count < PointsPerStroke)
            return false;

        stroke.start = _pointScratch[0];
        stroke.control = _pointScratch[1];
        stroke.end = _pointScratch[2];
        return true;
    }

    static void CollectPointChildren(Transform node, List<Transform> points)
    {
        points.Clear();
        for (int i = 0; i < node.childCount; i++)
        {
            Transform child = node.GetChild(i);
            if (child.GetComponent<StrokeShapePoint>() != null)
                points.Add(child);
        }
    }

    void OnDrawGizmos()
    {
        CollectStrokes();
        Gizmos.color = new Color(1f, 1f, 1f, 0.45f);
        for (int i = 0; i < _authoredStrokes.Count; i++)
        {
            AuthoredStroke stroke = _authoredStrokes[i];
            Gizmos.DrawLine(stroke.start.position, stroke.control.position);
            Gizmos.DrawLine(stroke.control.position, stroke.end.position);
        }

        if (planeAnchor == null)
            return;

        Vector3 anchor = planeAnchor.position;
        float size = 0.08f;
        Gizmos.color = new Color(1f, 0.35f, 0.6f, 1f);
        Gizmos.DrawLine(anchor - Vector3.right * size, anchor + Vector3.right * size);
        Gizmos.DrawLine(anchor - Vector3.up * size, anchor + Vector3.up * size);
        Gizmos.DrawLine(anchor - Vector3.forward * size, anchor + Vector3.forward * size);
    }

    [ContextMenu("Add Stroke")]
    public Transform AddStroke()
    {
        int index = CountStrokeRoots();
        var strokeObject = new GameObject($"Stroke {index}");
        strokeObject.transform.SetParent(transform, false);

        CreatePoint(strokeObject.transform, "Point 0", new Vector3(-0.6f, 0f, 0f));
        CreatePoint(strokeObject.transform, "Point 1", new Vector3(0f, 0.4f, 0f));
        CreatePoint(strokeObject.transform, "Point 2", new Vector3(0.6f, 0f, 0f));

#if UNITY_EDITOR
        Undo.RegisterCreatedObjectUndo(strokeObject, "Add Stroke");
        Selection.activeGameObject = strokeObject;
#endif
        return strokeObject.transform;
    }

    int CountStrokeRoots()
    {
        CollectStrokes();
        return _authoredStrokes.Count;
    }

    static StrokeShapePoint CreatePoint(Transform parent, string name, Vector3 localPosition)
    {
        var pointObject = new GameObject(name);
        pointObject.transform.SetParent(parent, false);
        pointObject.transform.localPosition = localPosition;
        return pointObject.AddComponent<StrokeShapePoint>();
    }

    void PlaceLoadedPoint(Transform parent, string name, Vector3 objectSpacePosition)
    {
        StrokeShapePoint point = CreatePoint(parent, name, Vector3.zero);
        point.transform.position = transform.TransformPoint(objectSpacePosition);
    }

    /// <summary>
    /// Rebuilds the child hierarchy from <paramref name="shape"/>. Each connection becomes a stroke Transform
    /// with three point children at the asset's object-space positions.
    /// </summary>
    public void LoadFrom(StrokeShape shape)
    {
        targetShape = shape;
        style = shape.style;

        Transform anchor = EnsurePlaneAnchor();
        ClearStrokeChildren();

        for (int i = 0; i < shape.connections.Length; i++)
        {
            StrokeConnection connection = shape.connections[i];
            var strokeObject = new GameObject($"Stroke {i}");
            strokeObject.transform.SetParent(transform, false);
            PlaceLoadedPoint(strokeObject.transform, "Point 0", shape.points[connection.start]);
            PlaceLoadedPoint(strokeObject.transform, "Point 1", shape.points[connection.control]);
            PlaceLoadedPoint(strokeObject.transform, "Point 2", shape.points[connection.end]);
        }

        anchor.position = transform.TransformPoint(shape.planeAnchor);
        planeAnchor = anchor;
    }

    /// <summary>
    /// Writes this hierarchy into <paramref name="shape"/>: object-space points, connection indices, style, and
    /// plane anchor. Point order follows stroke traversal, then sibling order of each stroke's three points.
    /// </summary>
    public void BakeTo(StrokeShape shape)
    {
        CollectStrokes();
        CollectBakePoints();

        var points = new Vector3[_bakePoints.Count];
        for (int i = 0; i < _bakePoints.Count; i++)
            points[i] = transform.InverseTransformPoint(_bakePoints[i].position);

        var connections = new StrokeConnection[_authoredStrokes.Count];
        for (int i = 0; i < _authoredStrokes.Count; i++)
        {
            AuthoredStroke stroke = _authoredStrokes[i];
            connections[i] = new StrokeConnection
            {
                start = _bakeIndex[stroke.start],
                control = _bakeIndex[stroke.control],
                end = _bakeIndex[stroke.end]
            };
        }

        shape.points = points;
        shape.connections = connections;
        shape.style = style;
        shape.planeAnchor = transform.InverseTransformPoint(planeAnchor.position);
        targetShape = shape;
    }

    void CollectBakePoints()
    {
        _bakePoints.Clear();
        _bakeIndex.Clear();
        for (int i = 0; i < _authoredStrokes.Count; i++)
        {
            AuthoredStroke stroke = _authoredStrokes[i];
            AddBakePoint(stroke.start);
            AddBakePoint(stroke.control);
            AddBakePoint(stroke.end);
        }
    }

    void AddBakePoint(Transform point)
    {
        if (_bakeIndex.ContainsKey(point))
            return;
        _bakeIndex[point] = _bakePoints.Count;
        _bakePoints.Add(point);
    }

    Transform EnsurePlaneAnchor()
    {
        if (planeAnchor != null)
            return planeAnchor;

        Transform existing = transform.Find(PlaneAnchorName);
        if (existing != null)
        {
            planeAnchor = existing;
            return planeAnchor;
        }

        var anchorObject = new GameObject(PlaneAnchorName);
        anchorObject.transform.SetParent(transform, false);
        planeAnchor = anchorObject.transform;
#if UNITY_EDITOR
        Undo.RegisterCreatedObjectUndo(anchorObject, "Create Plane Anchor");
#endif
        return planeAnchor;
    }

    void ClearStrokeChildren()
    {
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            if (child == planeAnchor)
                continue;

            GameObject childObject = child.gameObject;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                Undo.DestroyObjectImmediate(childObject);
                continue;
            }
#endif
            Destroy(childObject);
        }
    }

    struct AuthoredStroke
    {
        public Transform start;
        public Transform control;
        public Transform end;
    }
}
