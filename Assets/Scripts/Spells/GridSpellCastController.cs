using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Aim control for <see cref="GridSpellEmitter"/>. First click sets origin; second click commits direction.
/// Draws the origin ring, a direction arrow, and an outline of the packed rows.
/// </summary>
public sealed class GridSpellCastController : SpellCastController<GridSpellEmitter>
{
    readonly List<EmitPoint> _previewPoints = new List<EmitPoint>();

    protected override void OnCastClick(Vector2 simulationPoint)
    {
        if (Spell == null || !IsPresented)
            return;

        if (Phase == AimPhase.TrackingOrigin)
        {
            BeginTrackingDirection(simulationPoint);
            return;
        }

        Vector2 delta = simulationPoint - Origin;
        if (delta.sqrMagnitude <= MinDirectionSqr)
            return;

        Commit(delta.normalized);
    }

    protected override void RebuildVisual()
    {
        ClearMeshBuffers();
        AddRing(OriginRadius);

        if (TryGetArrow(out Vector2 arrow))
        {
            AddArrow(arrow);
            DrawGridOutline(arrow);
        }

        UploadMesh();
    }

    void DrawGridOutline(Vector2 arrow)
    {
        Vector2 forward = arrow.normalized;
        Vector2 right = new Vector2(-forward.y, forward.x);
        int count = Spell.Definition.baseEmitCount;

        _previewPoints.Clear();
        _previewPoints.AddRange(Emitter.GetEmitPoints(new SpellEmissionContext
        {
            origin = float2.zero,
            forward = new float2(forward.x, forward.y),
            count = count
        }));

        if (_previewPoints.Count == 0)
            return;

        int index = 0;
        Vector2 previousLeft = default;
        Vector2 previousRight = default;
        bool hasPreviousRow = false;
        float2 forward2 = new float2(forward.x, forward.y);

        while (index < _previewPoints.Count)
        {
            int row = RowIndex(_previewPoints[index].position, forward2);
            int rowStart = index;
            while (index < _previewPoints.Count && RowIndex(_previewPoints[index].position, forward2) == row)
                index++;

            Vector2 left = ToVector2(_previewPoints[rowStart].position);
            Vector2 rowRight = ToVector2(_previewPoints[index - 1].position);
            float halfCell = Emitter.cellWidth * 0.5f;
            left -= right * halfCell;
            rowRight += right * halfCell;

            AddLine(left, rowRight);

            if (hasPreviousRow)
            {
                AddLine(previousLeft, left);
                AddLine(previousRight, rowRight);
            }

            previousLeft = left;
            previousRight = rowRight;
            hasPreviousRow = true;
        }
    }

    int RowIndex(float2 position, float2 forward)
    {
        return (int)math.round(math.dot(position, forward) / Emitter.cellHeight);
    }

    static Vector2 ToVector2(float2 value)
    {
        return new Vector2(value.x, value.y);
    }
}
