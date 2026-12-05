using BridgeOfBlood.Data.Shared;
using BridgeOfBlood.Data.Spells;
using Unity.Collections;
using Unity.Mathematics;

/// <summary>
/// Raised after all simulation steps have completed for a frame and before transient combat buffers are cleared.
/// Subscribers may read the native event arrays on <see cref="simulationState"/> during the callback only.
/// </summary>
public struct SimulationCompleteEvent : IEvent
{
    public GameSimulation.SimulationState simulationState;
    public float deltaTime;
    public float simulationTime;
    public bool simulationAdvanced;
    /// <summary>The paid slot press, an automatic multicast recast, or a loop-boundary with no invocation.</summary>
    public SpellCastResult spellCastResult;
    /// <summary>Player position in simulation-local space for presentation sync.</summary>
    public float2 playerPosition;
    /// <summary>Resolved spell modifications for this frame. Valid only during the event callback.</summary>
    public ModificationCatalog frameModifications;
    /// <summary>
    /// Knockback impulses applied this frame. Valid only during the event callback. Present even when
    /// <see cref="simulationState"/> is null (e.g. the knockback test bed).
    /// </summary>
    public NativeArray<KnockbackEvent> knockbackEvents;
}
