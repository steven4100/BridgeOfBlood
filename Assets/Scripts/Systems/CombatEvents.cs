using BridgeOfBlood.Data.Shared;
using Unity.Mathematics;

/// <summary>
/// One resolved hit: attack/enemy ids, contact position, and the attack's base damage/crit/provenance
/// copied at resolve time. Hit modifiers edit the damage/crit fields in place; DamageSystem commits them.
/// Blittable for NativeList.
/// </summary>
public struct HitEvent
{
    public EntityId attackEntityId;
    public EntityId enemyEntityId;
    public float2 hitPosition;

    public float physicalDamage;
    public float coldDamage;
    public float fireDamage;
    public float lightningDamage;

    public bool critIsActive;
    public float critChance;
    public float critMultiplier;

    public int spellId;
    public int spellInvocationId;
    public AudioUnitRuntime onDamageSound;
    public EffectSpriteConfigRuntime onHitEffect;
    public EffectSpriteConfigRuntime onKillEffect;
}

/// <summary>
/// Reason a projectile is being removed. Used for telemetry, VFX, or debugging.
/// </summary>
public enum AttackEntityRemovalReason
{
    PierceLimitReached,
    ExpiredByTime,
    ExpiredByDistance,
    ExpiredByFrames,
    ChainLimitReached,
    CulledOffScreen
}

/// <summary>
/// Request to remove an attack entity at end of simulation. Projectile systems (pierce, expiration, etc.)
/// append to a shared list; the list is resolved once at the end of the frame.
/// </summary>
public struct AttackEntityRemovalEvent
{
    public EntityId entityId;
    public AttackEntityRemovalReason reason;
}

/// <summary>
/// Why an enemy row is being removed from the live enemy buffer. Used to bucket removals in <see cref="EnemyRemovalBatch"/>.
/// </summary>
public enum EnemyRemovalReason
{
    CulledPastBounds,
    HealthDepleted
}

/// <summary>
/// Emitted by DamageSystem for each hit that deals damage. Single source of truth for telemetry aggregation
/// and damage number rendering. Per-type damage values include crit scaling and sum to damageDealt.
/// Blittable for NativeList.
/// </summary>
public struct DamageEvent
{
    public float2 position;
    public float damageDealt;
    public EntityId enemyEntityId;
    public EntityId attackEntityId;
    public bool isCrit;

    public float physicalDamage;
    public float fireDamage;
    public float coldDamage;
    public float lightningDamage;
    public int spellId;
    public int spellInvocationId;
    public bool wasKill;
    public float overkillDamage;
    /// <summary>Blood collected from this hit. Currently damageDealt + overkillDamage; future blood multipliers apply here.</summary>
    public float bloodExtracted;
    /// <summary>Snapshotted at hit time for centralized audio playback.</summary>
    public AudioUnitRuntime onDamageSound;
    /// <summary>Snapshotted at hit time so VFX work after the attack entity slot is tombstoned / expired.</summary>
    public EffectSpriteConfigRuntime onHitEffectForVfx;
    /// <summary>Snapshotted at hit time; use with <see cref="wasKill"/>.</summary>
    public EffectSpriteConfigRuntime onKillEffectForVfx;
    /// <summary>Enemy ailments at hit time (before this hit's application pass).</summary>
    public StatusAilmentFlag enemyStatusAilments;
}

/// <summary>
/// Emitted by KnockbackSystem for each applied knockback impulse. Strength is the
/// <see cref="KnockbackRuntime.strength"/> added to the enemy this application.
/// Blittable for NativeList.
/// </summary>
public struct KnockbackEvent
{
    public EntityId enemyEntityId;
    public float strength;
}

/// <summary>
/// Emitted by per-ailment application systems when a status ailment is applied to an enemy.
/// One event per ailment per hit (so a hit that triggers two ailments emits two events).
/// Blittable for NativeList.
/// </summary>
public struct StatusAilmentAppliedEvent
{
    public int spellId;
    public int spellInvocationId;
    public EntityId enemyEntityId;
    public float2 position;
    public StatusAilmentFlag ailmentFlag;
    /// <summary>Hit damage when the ailment was applied from a hit; 0 for tick-only or unknown.</summary>
    public float triggeringHitDamage;
}

/// <summary>Which ailment produced a resolved <see cref="TickDamageEvent"/>.</summary>
public enum TickDamageSource : byte
{
    Fire,
    Poison,
    Bleed
}

/// <summary>
/// Resolved DoT damage for telemetry and numbers. Not a projectile hit (no attack entity).
/// </summary>
public struct TickDamageEvent
{
    public float2 position;
    public float damageDealt;
    public EntityId enemyEntityId;
    public int spellId;
    public int spellInvocationId;
    public bool wasKill;
    public float overkillDamage;
    public float bloodExtracted;
    public float physicalDamage;
    public float fireDamage;
    public float coldDamage;
    public float lightningDamage;
    public TickDamageSource source;
    /// <summary>Enemy ailments at tick time.</summary>
    public StatusAilmentFlag enemyStatusAilments;
}
