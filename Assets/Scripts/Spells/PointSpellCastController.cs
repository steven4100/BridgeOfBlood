using UnityEngine;

/// <summary>
/// Aim control for <see cref="PointSpellEmitter"/>. One click commits the origin with zero direction.
/// Draws the origin ring only.
/// </summary>
public sealed class PointSpellCastController : SpellCastController<PointSpellEmitter>
{
    protected override void OnCastClick(Vector2 simulationPoint)
    {
        if (Spell == null || !IsPresented)
            return;

        SetOrigin(simulationPoint);
        Commit(Vector2.zero);
    }
}
