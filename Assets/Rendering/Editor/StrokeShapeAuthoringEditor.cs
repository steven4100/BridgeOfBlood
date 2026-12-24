using UnityEditor;
using UnityEngine;

/// <summary>
/// Inspector for <see cref="StrokeShapeAuthoring"/>: load a <see cref="StrokeShape"/> into the scene hierarchy,
/// or bake the hierarchy back into an asset.
/// </summary>
[CustomEditor(typeof(StrokeShapeAuthoring))]
public class StrokeShapeAuthoringEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var authoring = (StrokeShapeAuthoring)target;
        EditorGUILayout.Space(8f);

        using (new EditorGUILayout.HorizontalScope())
        {
            using (new EditorGUI.DisabledScope(authoring.TargetShape == null))
            {
                if (GUILayout.Button("Load Target"))
                    LoadTarget(authoring);
                if (GUILayout.Button("Bake"))
                    Bake(authoring);
            }
            if (GUILayout.Button("Bake As..."))
                BakeAs(authoring);
        }

        EditorGUILayout.HelpBox(
            "Add Stroke from the component context menu. Each stroke is a parent with three Point children " +
            "(start, control, end). Move those points with the Transform gizmos. Bake writes the hierarchy into the target asset.",
            MessageType.None);
    }

    static void LoadTarget(StrokeShapeAuthoring authoring)
    {
        Undo.RegisterFullObjectHierarchyUndo(authoring.gameObject, "Load Stroke Shape");
        authoring.LoadFrom(authoring.TargetShape);
        EditorUtility.SetDirty(authoring);
    }

    static void Bake(StrokeShapeAuthoring authoring)
    {
        StrokeShape shape = authoring.TargetShape;
        Undo.RecordObject(shape, "Bake Stroke Shape");
        authoring.BakeTo(shape);
        EditorUtility.SetDirty(shape);
        AssetDatabase.SaveAssets();
    }

    static void BakeAs(StrokeShapeAuthoring authoring)
    {
        string defaultName = authoring.TargetShape != null ? authoring.TargetShape.name : authoring.name;
        string path = EditorUtility.SaveFilePanelInProject(
            "Bake Stroke Shape",
            defaultName,
            "asset",
            "Choose where to save the stroke shape.");
        if (string.IsNullOrEmpty(path))
            return;

        var shape = ScriptableObject.CreateInstance<StrokeShape>();
        authoring.BakeTo(shape);
        AssetDatabase.CreateAsset(shape, path);
        AssetDatabase.SaveAssets();

        Undo.RecordObject(authoring, "Assign Stroke Shape Target");
        authoring.TargetShape = shape;
        EditorUtility.SetDirty(authoring);
    }
}
