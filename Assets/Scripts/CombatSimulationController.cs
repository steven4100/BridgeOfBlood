using System;
using System.Collections.Generic;
using BridgeOfBlood.Data.Inventory;
using BridgeOfBlood.Data.Shared;
using BridgeOfBlood.Data.Spells;
using BridgeOfBlood.Effects;
using BridgeOfBlood.Telemetry;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Configuration for <see cref="CombatSimulationController"/> so callers do not pass MonoBehaviour fields ad hoc.
/// </summary>
public sealed class CombatSimulationControllerConfig
{
    public GameConfig RuntimeGameConfig;
    public SimulationDebugController DebugController;
}

/// <summary>
/// Owns combat simulation coordination: item evaluation, player, casting, time advance, simulation steps,
/// and frame-complete events. Presentation is owned by <see cref="CombatPresentationDriver"/> via the event bus.
/// Cast aims arrive through <see cref="ISpellCastRequestService"/> and are applied on the next <see cref="Tick"/>.
/// </summary>
public sealed class CombatSimulationController : ISpellModificationService, ISpellCastRequestService
{
    static readonly float2 CastForward = new float2(-1f, 0f);

    readonly CombatSimulationControllerConfig _config;
    readonly Player _player;
    readonly GameSimulation _simulation;
    readonly LoopedSpellCaster _loopedSpellCaster;
    readonly SpellEmissionHandler _emissionHandler;
    readonly TelemetryAggregator _telemetryAggregator;
    readonly EnemyEmissionTargetProvider _emissionTargetProvider;
    readonly EffectContext _effectContext = new EffectContext();
    readonly ModificationCatalog _frameModifications = new ModificationCatalog();
    readonly List<ItemEvalResult> _lastItemResults = new List<ItemEvalResult>();
    readonly List<TelemetryStatArgs> _telemetrySubscriptionScratch = new List<TelemetryStatArgs>();
    readonly Queue<SpellCastRequest> _pendingCastRequests = new Queue<SpellCastRequest>(4);
    IInventoryService _boundInventory;
    ISpellInventoryService _boundSpells;

    public GameConfig RuntimeGameConfig => _config.RuntimeGameConfig;
    public GameSimulation Simulation => _simulation;
    public TelemetryAggregator TelemetryAggregator => _telemetryAggregator;
    public LoopedSpellCaster LoopedSpellCaster => _loopedSpellCaster;
    public IReadOnlyList<ItemEvalResult> LastItemResults => _lastItemResults;

    public ModificationSet GetSpellModCollectionForSpell(RuntimeSpell spell)
    {
        return _frameModifications.ResolveFor(spell.spellId);
    }

    public CombatSimulationController(CombatSimulationControllerConfig config)
    {
        _config = config;
        GameConfig runtime = config.RuntimeGameConfig;
        PlayerInventory inventory = runtime.playerInventory;

        _simulation = new GameSimulation(runtime.simulationConfig);
        _simulation.ApplyRoundConfig(runtime, 1);

        Rect playfield = _simulation.State.Playfield;
        _player = new Player(
            new float2(playfield.xMax - 10f, playfield.center.y),
            runtime.playerStartMoveSpeed);

        _emissionTargetProvider = new EnemyEmissionTargetProvider(_simulation.EnemyManager);
        _emissionHandler = new SpellEmissionHandler(_simulation.AttackEntityManager, _emissionTargetProvider);
        _loopedSpellCaster = new LoopedSpellCaster(inventory.SpellCollection, _emissionHandler);

        int initialSpellCount = Mathf.Max(8, inventory.SpellCollection.Count);
        _telemetryAggregator = new TelemetryAggregator(initialSpellCount);
        BindTelemetrySources(inventory);

        if (config.DebugController != null)
            config.DebugController.Initialize(_simulation.StepCount);
    }

    /// <summary>
    /// Swap the active runtime config (e.g. Lose → Retry builds a new <see cref="GameConfig.CreateRuntimeCopy"/>).
    /// </summary>
    public void SetRuntimeGameConfig(GameConfig runtime)
    {
        _config.RuntimeGameConfig = runtime;
        BindTelemetrySources(runtime.playerInventory);
    }

    /// <summary>
    /// Assigns the session playfield/spawner/speed and this round's health multiplier.
    /// Call before <see cref="ResetForNewRound"/>.
    /// </summary>
    public void ApplyRoundConfig(GameConfig gameConfig, int roundNumber)
    {
        _simulation.ApplyRoundConfig(gameConfig, roundNumber);
    }

    /// <summary>
    /// Clears simulation/cast state and repositions the player for a fresh round.
    /// </summary>
    public void ResetForNewRound()
    {
        _simulation.ResetForNewRound();
        _loopedSpellCaster.Reset();
        _loopedSpellCaster.ClearCastState();
        ClearPendingCastRequests();
        _player.PlaceAtRightSide(_simulation.State.Playfield);
    }

    /// <summary>
    /// Fresh-round reset, then one-shot-flushes the noise sheet and reapplies session map modifiers.
    /// </summary>
    public void ResetForNewRoundWithMapModifiers(IReadOnlyList<MapModifier> modifiers)
    {
        ResetForNewRound();
        if (!(_simulation.Spawner is NoiseSheetEnemySpawner))
        {
            throw new InvalidOperationException(
                "Map modifiers require a NoiseSheetEnemySpawner in the map configuration.");
        }

        _simulation.FlushSpawnerNow();
        MapModifierApplicator.ApplyMapModifiers(modifiers, _simulation);
    }

    public void SubmitCastRequest(SpellCastRequest request)
    {
        if (!request.requested)
            return;

        _pendingCastRequests.Enqueue(request);
    }

    void ClearPendingCastRequests()
    {
        _pendingCastRequests.Clear();
    }

    /// <summary>
    /// One combat frame: evaluate items into frame mods, apply one buffered cast, then step and raise frame-complete.
    /// </summary>
    public void Tick(float deltaTime, int spellLoopsPerRound)
    {
        ModificationCatalog mods = _frameModifications;
        mods.ResetForFrame();
        if (_config.RuntimeGameConfig.castModifications != null)
            mods.Global.MergeFrom(_config.RuntimeGameConfig.castModifications.GetModifications());

        EvaluateItems(mods, spellLoopsPerRound);
        mods.FinalizeResolution(_loopedSpellCaster.Spells);

        SimulationDebugController debugCtrl = _config.DebugController;
        bool hasController = debugCtrl != null;
        if (hasController)
            debugCtrl.ProcessInput();

        Rect playfield = _simulation.State.Playfield;
        _player.Update(deltaTime, playfield);

        _emissionHandler.SetFrameModifications(mods);
        _simulation.SetFrameModifications(mods);

        var sim = _simulation.State;
        SpellCastRequest castRequest = DequeueCastRequest();
        bool acceptCast = castRequest.requested && _loopedSpellCaster.LoopCount < spellLoopsPerRound;
        float2 castForward = math.lengthsq(castRequest.direction) > 1e-8f
            ? castRequest.direction
            : CastForward;
        SpellCastResult castResult = _loopedSpellCaster.AttemptToCastNextSpell(
            sim.SimulationTime,
            castRequest.origin,
            castForward,
            acceptCast,
            mods,
            _config.RuntimeGameConfig.totalMana);

        if (castResult.didCast)
        {
            SharedGameEventBus.Bus.Raise(new SpellCastEvent
            {
                castResult = castResult,
                spells = _loopedSpellCaster.Spells,
                origin = _player.Position
            });
        }
        _loopedSpellCaster.Update(sim.SimulationTime);

        bool advanceTime = !hasController || debugCtrl.ShouldAdvanceTime;
        if (advanceTime)
        {
            float dt = hasController ? debugCtrl.DeltaTime : deltaTime;
            _simulation.AdvanceTime(dt);
        }

        CombatReactionContractBuilder.Build(
            _config.RuntimeGameConfig.playerInventory,
            mods,
            _loopedSpellCaster.Spells,
            out List<CombatSpawnContract> combatContracts);
        try
        {
            _simulation.SetFrameCombatReactionContracts(combatContracts);

            for (int i = 0; i < _simulation.StepCount; i++)
            {
                if (!hasController || debugCtrl.ShouldRunPhase(i, _simulation.GetStepName(i)))
                    _simulation.ExecuteStep(i);
            }
        }
        finally
        {
            _simulation.ClearFrameCombatReactionContracts();
            _simulation.ClearFrameModifications();
        }

        float frameDt = hasController ? debugCtrl.DeltaTime : deltaTime;
        SharedGameEventBus.Bus.Raise(new SimulationCompleteEvent
        {
            simulationState = sim,
            deltaTime = frameDt,
            simulationTime = sim.SimulationTime,
            simulationAdvanced = advanceTime,
            spellCastResult = castResult,
            playerPosition = _player.Position,
            frameModifications = mods,
            knockbackEvents = sim.KnockbackEvents
        });

        _simulation.ClearFrameCombatEvents();

        if (hasController)
            debugCtrl.NotifyFrameComplete();
    }

    SpellCastRequest DequeueCastRequest()
    {
        if (_pendingCastRequests.Count == 0)
            return default;

        return _pendingCastRequests.Dequeue();
    }

    void EvaluateItems(ModificationCatalog collection, int spellLoopsPerRound)
    {
        _effectContext.telemetry = _telemetryAggregator;
        _effectContext.spellModificationCollection = collection;

        IReadOnlyList<RuntimeSpell> spells = _loopedSpellCaster.Spells;
        int onDeckIndex = _loopedSpellCaster.NextCastIndex;

        var invocation = new SpellInvocationContext
        {
            totalSpellsCasted = _loopedSpellCaster.TotalInvocationCount,
            spellLoopNumber = _loopedSpellCaster.LoopCount + 1,
            spellLoopSlotCount = _loopedSpellCaster.SpellCount,
            spellLoopsPerRound = spellLoopsPerRound,
            spells = spells,
        };
        _effectContext.spellInvocation = invocation;

        _lastItemResults.Clear();
        IReadOnlyList<Item> items = _config.RuntimeGameConfig.playerInventory.GetPassiveItems();

        for (int slot = 0; slot < spells.Count; slot++)
        {
            RuntimeSpell spell = spells[slot];
            ModificationSet writeTarget = collection.ForSpell(spell.spellId);
            writeTarget.Clear();

            invocation.spellSlotNumber = slot + 1;
            _effectContext.spellModifications = writeTarget;
            _effectContext.spellInvocation = invocation;
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item == null) continue;
                bool applied = item.Apply(_effectContext);
                if (slot == onDeckIndex)
                    _lastItemResults.Add(new ItemEvalResult { itemName = item.name, applied = applied });
            }

            for (int g = 0; g < spell.Gems.SlotCount; g++)
            {
                RuntimeGem runtimeGem = spell.Gems.GetSlot(g);
                if (runtimeGem == null)
                    continue;
                Gem gem = runtimeGem.Definition;
                bool applied = gem.Apply(_effectContext);
                if (slot == onDeckIndex)
                    _lastItemResults.Add(new ItemEvalResult { itemName = gem.name, applied = applied });
            }
        }
    }

    public void DrawGizmos(Transform zone)
    {
        if (_simulation == null)
            return;

        var drawables = _simulation.GetDebugDrawables();
        for (int i = 0; i < drawables.Count; i++)
            drawables[i].DrawGizmos(zone);
    }

    public void Dispose()
    {
        UnbindTelemetrySources();
        _telemetryAggregator?.Dispose();
        _emissionTargetProvider?.Dispose();
        _simulation?.Dispose();
    }

    void BindTelemetrySources(PlayerInventory inventory)
    {
        UnbindTelemetrySources();
        _boundInventory = inventory;
        _boundSpells = inventory.SpellCollection;
        _boundInventory.ItemsUpdated += RebuildTelemetrySubscriptions;
        _boundSpells.SpellsUpdated += RebuildTelemetrySubscriptions;
        RebuildTelemetrySubscriptions();
    }

    void UnbindTelemetrySources()
    {
        if (_boundInventory != null)
            _boundInventory.ItemsUpdated -= RebuildTelemetrySubscriptions;
        if (_boundSpells != null)
            _boundSpells.SpellsUpdated -= RebuildTelemetrySubscriptions;
        _boundInventory = null;
        _boundSpells = null;
    }

    void RebuildTelemetrySubscriptions()
    {
        PlayerInventory inventory = _config.RuntimeGameConfig.playerInventory;
        TelemetryStatSubscriptionCollector.CollectFromInventory(
            inventory.GetPassiveItems(),
            _loopedSpellCaster.Spells,
            _telemetrySubscriptionScratch);
        _telemetryAggregator.SetSubscriptions(_telemetrySubscriptionScratch);
    }
}
