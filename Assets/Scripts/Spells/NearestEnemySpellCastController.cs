using UnityEngine;

/// <summary>
/// Aim control for <see cref="NearestEnemyEmitter"/>. One click commits the search origin with zero direction.
/// Draws the origin ring and the emitter's <see cref="NearestEnemyEmitter.targetRange"/> region.
/// </summary>
public sealed class NearestEnemySpellCastController : SpellCastController<NearestEnemyEmitter>
{
    protected override void OnCastClick(Vector2 simulationPoint)
    {
        if (Spell == null || !IsPresented)
            return;

        SetOrigin(simulationPoint);
        Commit(Vector2.zero);
    }

    protected override void RebuildVisual()
    {
        ClearMeshBuffers();
        AddRing(OriginRadius);
        AddRing(Emitter.targetRange);
        UploadMesh();
    }
}
