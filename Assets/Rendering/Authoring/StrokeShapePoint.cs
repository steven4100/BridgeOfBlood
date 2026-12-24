using UnityEngine;

/// <summary>
/// Scene marker for one <see cref="StrokeShape"/> point. The sphere gizmo makes the empty Transform pickable so
/// Unity's Move tool can drag it. Sibling index 1 under a stroke is the control point.
/// </summary>
public class StrokeShapePoint : MonoBehaviour
{
    const float GizmoRadius = 0.04f;

    static readonly Color PointColor = Color.white;
    static readonly Color ControlPointColor = new Color(0.35f, 0.85f, 1f, 1f);

    void OnDrawGizmos()
    {
        Gizmos.color = IsControlPoint() ? ControlPointColor : PointColor;
        Gizmos.DrawSphere(transform.position, GizmoRadius);
    }

    bool IsControlPoint()
    {
        Transform parent = transform.parent;
        if (parent == null)
            return false;

        int pointIndex = 0;
        for (int i = 0; i < parent.childCount; i++)
        {
            Transform child = parent.GetChild(i);
            if (child.GetComponent<StrokeShapePoint>() == null)
                continue;
            if (child == transform)
                return pointIndex == 1;
            pointIndex++;
        }
        return false;
    }
}
