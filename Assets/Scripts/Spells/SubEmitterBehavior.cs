using System;
using BridgeOfBlood.Data.Shared;
using BridgeOfBlood.Data.Spells;
using UnityEngine;

/// <summary>
/// Optional behavior on <see cref="AttackEntityData"/> that causes each live instance to periodically
/// sub-emit child attack entities from its current position. The emission pattern is a
/// <see cref="ISpellEmitter"/> (spread via <see cref="PointSpellEmitter"/> or <see cref="DirectedSpellEmitter"/>,
/// <see cref="NearestEnemyEmitter"/>, or <see cref="GridSpellEmitter"/>), and the child entity is a separate <see cref="AttackEntityData"/>.
/// Count and speed are authored on this behavior and injected into the emitter at fire time.
/// <para>
/// <see cref="ApplyTo"/> is a no-op: sub-emitter data is an emission concern handled by
/// <see cref="SpellEmissionHandler"/>, not a property of the parent entity's spawn payload.
/// </para>
/// </summary>
[Serializable]
public class SubEmitterBehavior : FixedAttackEntityBehavior, IPresentableSpellAttribute
{
    [SerializeReference, SerializeInterface]
    [Tooltip("Emission pattern for sub-emitted children. Pick PointSpellEmitter or DirectedSpellEmitter for spread, NearestEnemyEmitter to spawn on nearby enemies, or GridSpellEmitter for a directed grid.")]
    public ISpellEmitter subEmitter;

    [Tooltip("Number of child projectiles per sub-emission. Injected into the emitter at fire time.")]
    [Min(1)]
    public int baseEmitCount = 1;

    [Tooltip("Speed of each sub-emitted projectile (units per second). Injected into the emitter at fire time.")]
    [Min(0f)]
    public float speed = 1f;

    [Tooltip("Entity to spawn as sub-emission.")]
    public AttackEntityData subAttackEntityData;

    [Tooltip("Seconds between sub-emissions. Each fire evaluates context fresh.")]
    [Min(0.01f)]
    public float emitInterval = 0.5f;

    [Tooltip("Seconds after parent spawns before first sub-emission.")]
    [Min(0f)]
    public float startDelay = 0f;

    public override void ApplyTo(AttackEntityManager manager, int index, ModificationSet mods, SpellAttributeMask mask, ref Unity.Mathematics.Random rng) { }

    public string GetDisplayDescription(ModificationSet mods, SpellAttributeMask mask)
    {
        return $"Sub-emits every {emitInterval:0.##}s";
    }

    public override AttackEntityBehavior Clone() => new SubEmitterBehavior
    {
        subEmitter = CloneEmitter(subEmitter),
        baseEmitCount = baseEmitCount,
        speed = speed,
        subAttackEntityData = subAttackEntityData,
        emitInterval = emitInterval,
        startDelay = startDelay
    };

    static ISpellEmitter CloneEmitter(ISpellEmitter source)
    {
        switch (source)
        {
            case null:
                return null;
            case NearestEnemyEmitter nearest:
                return new NearestEnemyEmitter { targetRange = nearest.targetRange };
            case DirectedSpellEmitter directed:
                return CopySpread(new DirectedSpellEmitter(), directed);
            case PointSpellEmitter point:
                return CopySpread(new PointSpellEmitter(), point);
            case GridSpellEmitter grid:
                return new GridSpellEmitter
                {
                    cellWidth = grid.cellWidth,
                    cellHeight = grid.cellHeight,
                    startRowWidth = grid.startRowWidth,
                    rowWidthIncrease = grid.rowWidthIncrease,
                    rowInterval = grid.rowInterval
                };
            default:
                throw new InvalidOperationException(
                    $"SubEmitterBehavior cannot clone emitter type {source.GetType().Name}.");
        }
    }

    static T CopySpread<T>(T clone, AttackEntityEmitter source) where T : AttackEntityEmitter
    {
        clone.spreadDegrees = source.spreadDegrees;
        clone.forwardDegrees = source.forwardDegrees;
        clone.emitDuration = source.emitDuration;
        clone.relativeToPlayerSpawnCriteria = source.relativeToPlayerSpawnCriteria;
        return clone;
    }
}
