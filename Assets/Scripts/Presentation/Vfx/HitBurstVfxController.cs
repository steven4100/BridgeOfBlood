using BridgeOfBlood.Data.Enemies;
using BridgeOfBlood.Data.Shared;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Burst VFX for committed hits. Writes each hit position once per droplet so a hit that removes
/// a larger fraction of max health occupies more buffer slots. BloodBurst samples
/// <c>particleId % count</c> and spawns <c>numParticles</c> per slot, so slot repeats scale the spew.
/// </summary>
public sealed class HitBurstVfxController : EnemyPositionVfxController
{
    [SerializeField] int numParticles = 1;
    [SerializeField] float particleSize = 10f;
    [Tooltip("Buffer slots written for a hit that deals 100% of max health. The graph multiplies this by numParticles.")]
    [SerializeField] int particlesAtFullHealth = 10;

    int _numParticlesId;
    int _particleSizeId;

    protected override void Awake()
    {
        base.Awake();

        _numParticlesId = Shader.PropertyToID("numParticles");
        _particleSizeId = Shader.PropertyToID("particleSize");

        effect.SetInt(_numParticlesId, numParticles);
        effect.SetFloat(_particleSizeId, particleSize);
    }

    void OnEnable()
    {
        SharedGameEventBus.Bus.SubscribeTo<SimulationCompleteEvent>(OnSimulationComplete);
    }

    protected override void OnDisable()
    {
        SharedGameEventBus.Bus.UnsubscribeFrom<SimulationCompleteEvent>(OnSimulationComplete);
        base.OnDisable();
    }

    void OnSimulationComplete(ref SimulationCompleteEvent @event)
    {
        SpawnFromDamageEvents(@event.simulationState.DamageEvents, @event.simulationState.EnemyBuffers);
    }

    public void SpawnFromDamageEvents(NativeArray<DamageEvent> damageEvents, EnemyBuffers enemies)
    {
        if (damageEvents.Length == 0 || particlesAtFullHealth <= 0)
            return;

        int total = 0;
        for (int i = 0; i < damageEvents.Length; i++)
        {
            if (TryGetCopyCount(damageEvents[i], enemies, out int copies))
                total += copies;
        }

        if (total == 0)
            return;

        EnsureCpuCapacity(total);

        int selectedCount = 0;
        for (int i = 0; i < damageEvents.Length; i++)
        {
            DamageEvent hit = damageEvents[i];
            if (!TryGetCopyCount(hit, enemies, out int copies))
                continue;

            WriteCopies(hit.position, copies, ref selectedCount);
        }

        UploadAndPlay(selectedCount);
    }

    /// <summary>
    /// Spawns the same hit burst as a combat <see cref="DamageEvent"/> without an enemy slot.
    /// Copy count still scales with <paramref name="damageDealt"/> / <paramref name="maxHealth"/>.
    /// </summary>
    public void SpawnMockHit(float2 position, float damageDealt, float maxHealth)
    {
        if (!TryGetCopyCount(damageDealt, maxHealth, out int copies))
            return;

        EnsureCpuCapacity(copies);
        int selectedCount = 0;
        WriteCopies(position, copies, ref selectedCount);
        UploadAndPlay(selectedCount);
    }

    bool TryGetCopyCount(DamageEvent hit, EnemyBuffers enemies, out int copies)
    {
        copies = 0;

        int index = hit.enemyEntityId.Index;
        if ((uint)index >= (uint)enemies.SlotCount)
            return false;
        if (enemies.Ids[index].Generation != hit.enemyEntityId.Generation)
            return false;

        return TryGetCopyCount(hit.damageDealt, enemies.Vitality[index].maxHealth, out copies);
    }

    bool TryGetCopyCount(float damageDealt, float maxHealth, out int copies)
    {
        copies = 0;
        if (particlesAtFullHealth <= 0 || maxHealth <= 0f)
            return false;

        int count = Mathf.RoundToInt(particlesAtFullHealth * (damageDealt / maxHealth));
        if (count <= 0)
            return false;

        copies = count;
        return true;
    }

    void WriteCopies(float2 position, int copies, ref int selectedCount)
    {
        var spawnPosition = new Vector3(position.x, 0f, position.y);
        for (int c = 0; c < copies; c++)
            _positions[selectedCount++] = spawnPosition;
    }
}
