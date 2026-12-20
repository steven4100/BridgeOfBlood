using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Authors <see cref="StrokeShape"/> assets. Edits an in-memory working copy, renders it in the window's bottom
/// preview panes (<see cref="StrokeShapePreviewPanel"/>), and writes it out on Save. Points are edited with Scene view
/// handles at the world origin; connections are built from the point selection.
/// </summary>
public sealed class StrokeShapeEditorWindow : EditorWindow
{
    const string StrokeMaterialGuid = "b7e4c8a21d5f4e90a3c6b8d1f0e2a457";
    const float MirrorEpsilon = 1e-4f;

    internal static readonly Color PointColor = Color.white;
    internal static readonly Color ControlPointColor = new Color(0.35f, 0.85f, 1f, 1f);
    internal static readonly Color SelectedColor = new Color(1f, 0.85f, 0.2f, 1f);
    internal static readonly Color HullColor = new Color(1f, 1f, 1f, 0.5f);
    internal static readonly Color AnchorColor = new Color(1f, 0.35f, 0.6f, 1f);

    [SerializeField] StrokeShape _working;
    [SerializeField] StrokeShape _target;
    [SerializeField] List<int> _selection = new List<int>();
    [SerializeField] bool _snapEnabled;
    [SerializeField] float _snapSize = 0.05f;
    [SerializeField] float _pointSize = 0.08f;
    [SerializeField] float _previewHeight = 280f;

    const float MinPreviewHeight = 120f;
    // Window height left for the editing panels above the preview.
    const float MinPanelHeight = 160f;
    const float SplitterHeight = 6f;

    readonly List<Vector3> _dragOrigins = new List<Vector3>();
    Vector3 _dragPivot;
    int _dragUndoGroup;

    // Hidden host for the StrokeRenderer the preview panes draw through. Never drawn in the scene.
    GameObject _strokeRendererHost;
    StrokeRenderer _previewStrokeRenderer;
    StrokeShapePreviewPanel _previewPanel;
    SerializedObject _workingObject;
    Vector2 _scroll;
    bool _toolsWereHidden;

    [MenuItem("Window/Bridge of Blood/Stroke Shape Editor")]
    public static void Open()
    {
        var window = GetWindow<StrokeShapeEditorWindow>("Stroke Shape Editor");
        window.minSize = new Vector2(420f, 640f);
    }

    void OnEnable()
    {
        if (_working == null)
            _working = CreateWorkingShape();
        CreatePreview();
        _previewPanel = new StrokeShapePreviewPanel
        {
            PointClicked = OnPreviewPointClicked,
            PointDragStarted = OnPreviewDragStarted,
            PointDragged = OnPreviewDragged,
            PointDragEnded = OnPreviewDragEnded,
            EmptyClicked = ClearSelection
        };
        _previewPanel.Frame(_working);
        SceneView.duringSceneGui += OnSceneGUI;
        Undo.undoRedoPerformed += OnUndoRedo;
        _toolsWereHidden = Tools.hidden;
        Tools.hidden = true;
    }

    void OnDisable()
    {
        SceneView.duringSceneGui -= OnSceneGUI;
        Undo.undoRedoPerformed -= OnUndoRedo;
        Tools.hidden = _toolsWereHidden;
        _previewPanel.Dispose();
        _previewPanel = null;
        DestroyPreview();
        SceneView.RepaintAll();
    }

    void OnDestroy()
    {
        if (_working != null)
            DestroyImmediate(_working);
    }

    // ----- Session -----

    static StrokeShape CreateWorkingShape()
    {
        var shape = CreateInstance<StrokeShape>();
        shape.name = "StrokeShape";
        shape.hideFlags = HideFlags.DontSave;
        return shape;
    }

    void NewShape()
    {
        ReplaceWorking(CreateWorkingShape());
        _target = null;
    }

    void LoadTarget()
    {
        StrokeShape copy = Instantiate(_target);
        copy.name = _target.name;
        copy.hideFlags = HideFlags.DontSave;
        ReplaceWorking(copy);
    }

    void ReplaceWorking(StrokeShape shape)
    {
        Undo.ClearUndo(_working);
        DestroyImmediate(_working);
        _working = shape;
        _workingObject = null;
        _selection.Clear();
        _previewPanel.Frame(_working);
        ApplyEdit();
    }

    void Save()
    {
        string assetName = _target.name;
        EditorUtility.CopySerialized(_working, _target);
        _target.name = assetName;
        _target.hideFlags = HideFlags.None;
        EditorUtility.SetDirty(_target);
        AssetDatabase.SaveAssets();
    }

    void SaveAs()
    {
        string path = EditorUtility.SaveFilePanelInProject("Save Stroke Shape", _working.name, "asset", "Choose where to save the stroke shape.");
        if (string.IsNullOrEmpty(path))
            return;

        StrokeShape asset = Instantiate(_working);
        asset.hideFlags = HideFlags.None;
        AssetDatabase.CreateAsset(asset, path);
        AssetDatabase.SaveAssets();
        _target = asset;
        _working.name = asset.name;
    }

    // ----- Preview -----

    void CreatePreview()
    {
        Material material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(StrokeMaterialGuid));

        _strokeRendererHost = new GameObject("Stroke Shape Editor Renderer") { hideFlags = HideFlags.HideAndDontSave };
        _strokeRendererHost.SetActive(false);
        _previewStrokeRenderer = _strokeRendererHost.AddComponent<StrokeRenderer>();

        var strokeRendererObject = new SerializedObject(_previewStrokeRenderer);
        strokeRendererObject.FindProperty("material").objectReferenceValue = material;
        strokeRendererObject.ApplyModifiedPropertiesWithoutUndo();

        _strokeRendererHost.SetActive(true);
    }

    void DestroyPreview()
    {
        if (_strokeRendererHost != null)
            DestroyImmediate(_strokeRendererHost);
        _strokeRendererHost = null;
        _previewStrokeRenderer = null;
    }

    /// <summary>Repaints the preview panes and Scene view handles. Call after every change to <see cref="_working"/>.</summary>
    void ApplyEdit()
    {
        _selection.RemoveAll(i => i >= _working.points.Length);
        SceneView.RepaintAll();
        Repaint();
    }

    void OnUndoRedo()
    {
        _workingObject?.Update();
        ApplyEdit();
    }

    void RecordUndo(string label) => Undo.RecordObject(_working, label);

    // ----- Edits -----

    int AddPoint(Vector3 localPosition)
    {
        RecordUndo("Add Stroke Point");
        int index = _working.points.Length;
        _working.points = Append(_working.points, Snap(localPosition));
        return index;
    }

    void DeleteSelected()
    {
        if (_selection.Count == 0)
            return;

        RecordUndo("Delete Stroke Points");
        var deleted = new HashSet<int>(_selection);
        int[] remap = new int[_working.points.Length];
        var points = new List<Vector3>();
        for (int i = 0; i < _working.points.Length; i++)
        {
            if (deleted.Contains(i))
            {
                remap[i] = -1;
                continue;
            }
            remap[i] = points.Count;
            points.Add(_working.points[i]);
        }

        var connections = new List<StrokeConnection>();
        foreach (StrokeConnection connection in _working.connections)
        {
            if (remap[connection.start] < 0 || remap[connection.control] < 0 || remap[connection.end] < 0)
                continue;
            connections.Add(new StrokeConnection
            {
                start = remap[connection.start],
                control = remap[connection.control],
                end = remap[connection.end]
            });
        }

        _working.points = points.ToArray();
        _working.connections = connections.ToArray();
        _selection.Clear();
        ApplyEdit();
    }

    /// <summary>Two selected points become start and end; a new control point is added at their midpoint and selected.</summary>
    void ConnectTwo()
    {
        int start = _selection[0];
        int end = _selection[1];
        RecordUndo("Connect Stroke Points");
        int control = _working.points.Length;
        _working.points = Append(_working.points, (_working.points[start] + _working.points[end]) * 0.5f);
        _working.connections = Append(_working.connections, new StrokeConnection { start = start, control = control, end = end });
        _selection.Clear();
        _selection.Add(control);
        ApplyEdit();
    }

    /// <summary>Three selected points, in selection order, become start, control, end.</summary>
    void ConnectThree()
    {
        RecordUndo("Connect Stroke Points");
        _working.connections = Append(_working.connections, new StrokeConnection
        {
            start = _selection[0],
            control = _selection[1],
            end = _selection[2]
        });
        ApplyEdit();
    }

    /// <summary>
    /// Duplicates the selected points reflected across X, plus every connection whose points are all selected.
    /// Points on the X = 0 plane are shared rather than duplicated.
    /// </summary>
    void MirrorSelectedX()
    {
        if (_selection.Count == 0)
            return;

        RecordUndo("Mirror Stroke Points");
        var mirrorOf = new Dictionary<int, int>();
        var points = new List<Vector3>(_working.points);
        foreach (int index in _selection)
        {
            Vector3 point = _working.points[index];
            if (Mathf.Abs(point.x) < MirrorEpsilon)
            {
                mirrorOf[index] = index;
                continue;
            }
            mirrorOf[index] = points.Count;
            points.Add(new Vector3(-point.x, point.y, point.z));
        }

        var connections = new List<StrokeConnection>(_working.connections);
        foreach (StrokeConnection connection in _working.connections)
        {
            if (!mirrorOf.TryGetValue(connection.start, out int start)
                || !mirrorOf.TryGetValue(connection.control, out int control)
                || !mirrorOf.TryGetValue(connection.end, out int end))
                continue;
            if (start == connection.start && control == connection.control && end == connection.end)
                continue;
            connections.Add(new StrokeConnection { start = start, control = control, end = end });
        }

        _working.points = points.ToArray();
        _working.connections = connections.ToArray();
        _selection.Clear();
        foreach (int mirrored in mirrorOf.Values)
            _selection.Add(mirrored);
        ApplyEdit();
    }

    void DeleteConnection(int index)
    {
        RecordUndo("Delete Stroke Connection");
        var connections = new List<StrokeConnection>(_working.connections);
        connections.RemoveAt(index);
        _working.connections = connections.ToArray();
        ApplyEdit();
    }

    void ReverseConnection(int index)
    {
        RecordUndo("Reverse Stroke Connection");
        StrokeConnection connection = _working.connections[index];
        (connection.start, connection.end) = (connection.end, connection.start);
        _working.connections[index] = connection;
        ApplyEdit();
    }

    void Select(int index, bool additive)
    {
        if (!additive)
            _selection.Clear();
        if (_selection.Contains(index))
            _selection.Remove(index);
        else
            _selection.Add(index);
        Repaint();
    }

    void ClearSelection()
    {
        _selection.Clear();
        Repaint();
        SceneView.RepaintAll();
    }

    /// <summary>Shift toggles; a plain click on an already-selected point keeps the group so it can be dragged together.</summary>
    void OnPreviewPointClicked(int index, bool additive)
    {
        if (additive)
        {
            Select(index, true);
        }
        else if (_selection.Contains(index))
        {
            _selection.Remove(index);
            _selection.Add(index);
        }
        else
        {
            Select(index, false);
        }
        SceneView.RepaintAll();
    }

    void OnPreviewDragStarted()
    {
        Undo.IncrementCurrentGroup();
        _dragUndoGroup = Undo.GetCurrentGroup();
        _dragOrigins.Clear();
        foreach (int index in _selection)
            _dragOrigins.Add(_working.points[index]);
        _dragPivot = _selection.Count > 0 ? _working.points[_selection[_selection.Count - 1]] : Vector3.zero;
    }

    /// <summary>Moves the whole selection by the drag offset; with snapping on, the pivot point lands on the grid.</summary>
    void OnPreviewDragged(Vector3 offset)
    {
        if (_selection.Count == 0)
            return;

        RecordUndo("Move Stroke Points");
        Vector3 delta = Snap(_dragPivot + offset) - _dragPivot;
        for (int i = 0; i < _selection.Count; i++)
            _working.points[_selection[i]] = _dragOrigins[i] + delta;
        ApplyEdit();
    }

    void OnPreviewDragEnded() => Undo.CollapseUndoOperations(_dragUndoGroup);

    Vector3 Snap(Vector3 position)
    {
        if (!_snapEnabled || _snapSize <= 0f)
            return position;
        return new Vector3(
            Mathf.Round(position.x / _snapSize) * _snapSize,
            Mathf.Round(position.y / _snapSize) * _snapSize,
            Mathf.Round(position.z / _snapSize) * _snapSize);
    }

    bool IsControlPoint(int index)
    {
        foreach (StrokeConnection connection in _working.connections)
        {
            if (connection.control == index)
                return true;
        }
        return false;
    }

    static T[] Append<T>(T[] array, T item)
    {
        var result = new T[array.Length + 1];
        Array.Copy(array, result, array.Length);
        result[array.Length] = item;
        return result;
    }

    // ----- Scene view -----

    void OnSceneGUI(SceneView view)
    {
        Event e = Event.current;
        Matrix4x4 localToWorld = Matrix4x4.identity;

        // Owns clicks on empty space so they clear the point selection instead of selecting scene objects.
        int passiveControl = GUIUtility.GetControlID(FocusType.Passive);
        if (e.type == EventType.Layout)
            HandleUtility.AddDefaultControl(passiveControl);

        using (new Handles.DrawingScope(localToWorld))
        {
            DrawHulls();
            DrawAnchor();
            DrawPoints(e);
            DrawMoveHandle();
        }

        HandleClickToAdd(e, view, localToWorld, passiveControl);
        HandleShortcuts(e);
    }

    void DrawHulls()
    {
        Handles.color = HullColor;
        foreach (StrokeConnection connection in _working.connections)
        {
            Vector3 control = _working.points[connection.control];
            Handles.DrawDottedLine(_working.points[connection.start], control, 4f);
            Handles.DrawDottedLine(control, _working.points[connection.end], 4f);
        }
    }

    void DrawAnchor()
    {
        Vector3 anchor = _working.planeAnchor;
        float size = HandleUtility.GetHandleSize(anchor) * _pointSize;
        Handles.color = AnchorColor;
        Handles.DrawLine(anchor - Vector3.right * size, anchor + Vector3.right * size);
        Handles.DrawLine(anchor - Vector3.up * size, anchor + Vector3.up * size);
        Handles.DrawLine(anchor - Vector3.forward * size, anchor + Vector3.forward * size);
    }

    void DrawPoints(Event e)
    {
        for (int i = 0; i < _working.points.Length; i++)
        {
            Vector3 point = _working.points[i];
            bool control = IsControlPoint(i);
            float size = HandleUtility.GetHandleSize(point) * _pointSize * (control ? 0.7f : 1f);
            Handles.color = _selection.Contains(i) ? SelectedColor : control ? ControlPointColor : PointColor;
            if (Handles.Button(point, Quaternion.identity, size, size, Handles.SphereHandleCap))
                Select(i, e.shift);
        }
    }

    /// <summary>Moves every selected point by the drag of a handle on the most recently selected one.</summary>
    void DrawMoveHandle()
    {
        if (_selection.Count == 0)
            return;

        Vector3 pivot = _working.points[_selection[_selection.Count - 1]];
        EditorGUI.BeginChangeCheck();
        Vector3 moved = Handles.PositionHandle(pivot, Quaternion.identity);
        if (!EditorGUI.EndChangeCheck())
            return;

        Vector3 delta = Snap(moved) - pivot;
        RecordUndo("Move Stroke Points");
        foreach (int index in _selection)
            _working.points[index] += delta;
        ApplyEdit();
    }

    /// <summary>
    /// Action-key click (Ctrl, or Cmd on macOS) adds a point on the camera-facing plane through the last selected point
    /// (or the world origin). A plain click on empty space clears the selection.
    /// </summary>
    void HandleClickToAdd(Event e, SceneView view, Matrix4x4 localToWorld, int passiveControl)
    {
        if (e.type != EventType.MouseDown || e.button != 0 || HandleUtility.nearestControl != passiveControl)
            return;

        if (!EditorGUI.actionKey)
        {
            _selection.Clear();
            Repaint();
            e.Use();
            return;
        }

        Vector3 planePoint = _selection.Count > 0
            ? localToWorld.MultiplyPoint3x4(_working.points[_selection[_selection.Count - 1]])
            : localToWorld.MultiplyPoint3x4(Vector3.zero);
        var plane = new Plane(-view.camera.transform.forward, planePoint);
        Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
        if (!plane.Raycast(ray, out float distance))
            return;

        int index = AddPoint(localToWorld.inverse.MultiplyPoint3x4(ray.GetPoint(distance)));
        Select(index, e.shift);
        ApplyEdit();
        e.Use();
    }

    void HandleShortcuts(Event e)
    {
        // Delete arrives as an editor command; consuming it keeps the Scene view from deleting a selected GameObject.
        if ((e.type == EventType.ValidateCommand || e.type == EventType.ExecuteCommand)
            && (e.commandName == "SoftDelete" || e.commandName == "Delete")
            && _selection.Count > 0)
        {
            if (e.type == EventType.ExecuteCommand)
                DeleteSelected();
            e.Use();
            return;
        }

        if (e.type != EventType.KeyDown)
            return;

        switch (e.keyCode)
        {
            case KeyCode.C:
                if (_selection.Count == 2)
                    ConnectTwo();
                else if (_selection.Count == 3)
                    ConnectThree();
                else
                    return;
                break;
            case KeyCode.M:
                if (_selection.Count == 0)
                    return;
                MirrorSelectedX();
                break;
            case KeyCode.Escape:
                if (_selection.Count == 0)
                    return;
                _selection.Clear();
                Repaint();
                SceneView.RepaintAll();
                break;
            default:
                return;
        }
        e.Use();
    }

    // ----- Window panel -----

    void OnGUI()
    {
        _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
        DrawSessionPanel();
        EditorGUILayout.Space(8f);
        DrawStylePanel();
        EditorGUILayout.Space(8f);
        DrawToolsPanel();
        EditorGUILayout.Space(8f);
        DrawPointList();
        EditorGUILayout.Space(8f);
        DrawConnectionList();
        EditorGUILayout.EndScrollView();
        DrawPreviewSection();
    }

    /// <summary>
    /// Orbit previews pinned to the bottom of the window: 3D points and connections, and the rendered strokes. The bar
    /// above them drags to resize.
    /// </summary>
    void DrawPreviewSection()
    {
        DrawPreviewSplitter();

        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            GUILayout.Label("Click point: select (Shift adds) · Drag point: move · Drag empty: orbit · Scroll: zoom", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            _previewPanel.Orthographic = GUILayout.Toggle(_previewPanel.Orthographic, "Orthographic", EditorStyles.toolbarButton);
            if (GUILayout.Button("Frame", EditorStyles.toolbarButton))
                _previewPanel.Frame(_working);
        }

        Rect rect = GUILayoutUtility.GetRect(0f, ClampPreviewHeight(_previewHeight), GUILayout.ExpandWidth(true));
        _previewPanel.HandleInput(rect, this, _working);
        _previewPanel.Draw(rect, _working, _selection, _previewStrokeRenderer);
    }

    void DrawPreviewSplitter()
    {
        Rect splitter = GUILayoutUtility.GetRect(0f, SplitterHeight, GUILayout.ExpandWidth(true));
        EditorGUI.DrawRect(new Rect(splitter.x, splitter.y + 2f, splitter.width, 2f), new Color(0f, 0f, 0f, 0.4f));
        EditorGUIUtility.AddCursorRect(splitter, MouseCursor.ResizeVertical);

        int id = GUIUtility.GetControlID(FocusType.Passive);
        Event e = Event.current;
        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown when e.button == 0 && splitter.Contains(e.mousePosition):
                GUIUtility.hotControl = id;
                e.Use();
                break;
            case EventType.MouseDrag when GUIUtility.hotControl == id:
                _previewHeight = ClampPreviewHeight(_previewHeight - e.delta.y);
                e.Use();
                Repaint();
                break;
            case EventType.MouseUp when GUIUtility.hotControl == id:
                GUIUtility.hotControl = 0;
                e.Use();
                break;
        }
    }

    float ClampPreviewHeight(float height) =>
        Mathf.Clamp(height, MinPreviewHeight, Mathf.Max(MinPreviewHeight, position.height - MinPanelHeight));

    void DrawSessionPanel()
    {
        EditorGUILayout.LabelField("Asset", EditorStyles.boldLabel);
        _target = (StrokeShape)EditorGUILayout.ObjectField("Target", _target, typeof(StrokeShape), false);
        _working.name = EditorGUILayout.TextField("Name", _working.name);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("New"))
                NewShape();
            using (new EditorGUI.DisabledScope(_target == null))
            {
                if (GUILayout.Button("Load Target"))
                    LoadTarget();
                if (GUILayout.Button("Save"))
                    Save();
            }
            if (GUILayout.Button("Save As..."))
                SaveAs();
        }
    }

    void DrawStylePanel()
    {
        EditorGUILayout.LabelField("Style", EditorStyles.boldLabel);
        if (_workingObject == null || _workingObject.targetObject != _working)
            _workingObject = new SerializedObject(_working);

        _workingObject.Update();
        EditorGUI.BeginChangeCheck();
        EditorGUILayout.PropertyField(_workingObject.FindProperty("style"), true);
        EditorGUILayout.PropertyField(_workingObject.FindProperty("planeAnchor"));
        if (EditorGUI.EndChangeCheck())
        {
            _workingObject.ApplyModifiedProperties();
            ApplyEdit();
        }
    }

    void DrawToolsPanel()
    {
        EditorGUILayout.LabelField("Tools", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            _snapEnabled = EditorGUILayout.ToggleLeft("Snap", _snapEnabled, GUILayout.Width(60f));
            using (new EditorGUI.DisabledScope(!_snapEnabled))
                _snapSize = Mathf.Max(0f, EditorGUILayout.FloatField(_snapSize));
        }
        _pointSize = EditorGUILayout.Slider("Point Size", _pointSize, 0.02f, 0.3f);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Add Point"))
            {
                SceneView sceneView = SceneView.lastActiveSceneView;
                int index = AddPoint(sceneView != null ? sceneView.pivot : Vector3.zero);
                Select(index, false);
                ApplyEdit();
            }
            using (new EditorGUI.DisabledScope(_selection.Count != 2))
            {
                if (GUILayout.Button("Connect (2)"))
                    ConnectTwo();
            }
            using (new EditorGUI.DisabledScope(_selection.Count != 3))
            {
                if (GUILayout.Button("Connect (3)"))
                    ConnectThree();
            }
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(_selection.Count == 0))
            {
                if (GUILayout.Button("Mirror X"))
                    MirrorSelectedX();
                if (GUILayout.Button("Delete"))
                    DeleteSelected();
                if (GUILayout.Button("Clear Selection"))
                {
                    _selection.Clear();
                    SceneView.RepaintAll();
                }
            }
        }

        EditorGUILayout.HelpBox(
            "Scene view: click a point to select it, Shift+click to add to the selection. Ctrl/Cmd+click adds a point. " +
            "C connects the selection (2 points: adds a control point at the midpoint; 3 points: start, control, end). " +
            "M mirrors across X. Delete removes points. Esc clears the selection.",
            MessageType.None);
    }

    void DrawPointList()
    {
        EditorGUILayout.LabelField($"Points ({_working.points.Length})", EditorStyles.boldLabel);
        for (int i = 0; i < _working.points.Length; i++)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool selected = _selection.Contains(i);
                string label = IsControlPoint(i) ? $"{i} (ctrl)" : i.ToString();
                if (GUILayout.Button(label, selected ? EditorStyles.boldLabel : EditorStyles.label, GUILayout.Width(64f)))
                {
                    Select(i, Event.current.shift);
                    SceneView.RepaintAll();
                }

                EditorGUI.BeginChangeCheck();
                Vector3 position = EditorGUILayout.Vector3Field(GUIContent.none, _working.points[i]);
                if (EditorGUI.EndChangeCheck())
                {
                    RecordUndo("Edit Stroke Point");
                    _working.points[i] = position;
                    ApplyEdit();
                }
            }
        }
    }

    void DrawConnectionList()
    {
        EditorGUILayout.LabelField($"Connections ({_working.connections.Length})", EditorStyles.boldLabel);
        int lastPoint = _working.points.Length - 1;
        for (int i = 0; i < _working.connections.Length; i++)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                StrokeConnection connection = _working.connections[i];
                EditorGUILayout.LabelField(i.ToString(), GUILayout.Width(24f));
                EditorGUI.BeginChangeCheck();
                connection.start = Mathf.Clamp(EditorGUILayout.IntField(connection.start), 0, lastPoint);
                connection.control = Mathf.Clamp(EditorGUILayout.IntField(connection.control), 0, lastPoint);
                connection.end = Mathf.Clamp(EditorGUILayout.IntField(connection.end), 0, lastPoint);
                if (EditorGUI.EndChangeCheck())
                {
                    RecordUndo("Edit Stroke Connection");
                    _working.connections[i] = connection;
                    ApplyEdit();
                }

                if (GUILayout.Button("Reverse", GUILayout.Width(60f)))
                {
                    ReverseConnection(i);
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button("X", GUILayout.Width(22f)))
                {
                    DeleteConnection(i);
                    GUIUtility.ExitGUI();
                }
            }
        }
    }
}
