using UnityEngine;

/// <summary>
/// Aim control for <see cref="DirectedSpellEmitter"/>. First click sets origin; second click commits direction.
/// Draws the origin ring and a direction arrow while aiming.
/// </summary>
public sealed class DirectedSpellCastController : SpellCastController<DirectedSpellEmitter>
{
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
            AddArrow(arrow);

        UploadMesh();
    }
}
