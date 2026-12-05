using System.Collections.Generic;
using BridgeOfBlood.Data.Enemies;
using BridgeOfBlood.Data.Shared;
using EZServiceLocation;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Knockback animation test scene. Fills a circle with enemies; a left click pushes every enemy whose hurtbox overlaps
/// the hit circle away from the click, the same radial impulse <see cref="KnockbackSystem"/> gives a sphere hit. The
/// impulse is written straight into <see cref="EnemyMotion.knockbackVelocity"/> and a matching <see cref="KnockbackEvent"/>
/// is raised, so there is no attack entity, damage event, or health change. R or the Reset button respawns the circle.
/// </summary>
/// <remarks>
/// Owns only an <see cref="EnemyManager"/> and <see cref="EnemyMovementSystemLinear"/>. Registers <see cref="IMapService"/>
/// and <see cref="IEnemyQuery"/>, then raises <see cref="SimulationCompleteEvent"/> every frame so
/// <see cref="EnemyRigidBodyPresenter"/> animates the bodies the same way it does in a round.
/// </remarks>
[DefaultExecutionOrder(-110)]
public sealed class EnemyKnockbackTestBed : MonoBehaviour
{
    static readonly Rect PanelRect = new Rect(10f, 10f, 260f, 190f);
    const float GoldenAngle = 2.39996323f;

    [SerializeField] SimulationRectRenderer simulationRect;
    [Tooltip("Camera for map pointer rays (registered on IMapService).")]
    [SerializeField] Camera renderCamera;
    [SerializeField] EnemyAuthoringData enemy;

    [Header("Playfield")]
    [Tooltip("Width and height in simulation units.")]
    [SerializeField] Vector2 playfieldSize = new Vector2(600f, 400f);

    [Header("Spawn")]
    [Min(0)]
    [SerializeField] int enemyCount = 150;
    [Tooltip("Radius of the filled circle, centered on the playfield, in simulation units.")]
    [SerializeField] float circleRadius = 150f;
    [Tooltip("Multiplies the authored move speed. 0 keeps the enemies standing so only knockback moves them.")]
    [SerializeField] float moveSpeedMultiplier;

    [Header("Hit")]
    [Tooltip("Velocity added along the push direction, in simulation units per second (KnockbackRuntime.strength).")]
    [SerializeField] float knockbackStrength = 450f;
    [Tooltip("Hit circle radius in simulation units. An enemy is hit when its hurtbox overlaps this circle.")]
    [SerializeField] float hitRadius = 100f;

    [Header("Time")]
    [Range(0f, 2f)]
    [SerializeField] float timeScale = 1f;

    readonly List<Vector2> _spawnPositions = new List<Vector2>();
    EnemyManager _enemies;
    EnemyMovementSystemLinear _movement;
    MapService _map;
    Rect _playfield;
    float _simulationTime;
    NativeList<KnockbackEvent> _knockbackEvents;

    void Awake()
    {
        _playfield = new Rect(0f, -playfieldSize.y * 0.5f, playfieldSize.x, playfieldSize.y);
        _enemies = new EnemyManager(_playfield);
        _movement = new EnemyMovementSystemLinear();
        _map = new MapService(new Map(playfieldSize.x, playfieldSize.y), renderCamera);
        _knockbackEvents = new NativeList<KnockbackEvent>(64, Allocator.Persistent);

        ServiceLocator.Current.RegisterInstance<IMapService>(_map);
        ServiceLocator.Current.RegisterInstance<IEnemyQuery>(_enemies);
        ServicesRegisteredEvent.Raise();
        simulationRect.SyncFrom(_playfield);
        Respawn();
    }

    void OnDestroy()
    {
        _enemies.Dispose();
        if (_knockbackEvents.IsCreated)
            _knockbackEvents.Dispose();
    }

    void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.rKey.wasPressedThisFrame)
            Respawn();

        _knockbackEvents.Clear();
        float deltaTime = Time.deltaTime * timeScale;
        _simulationTime += deltaTime;
        _movement.MoveEnemies(_enemies.GetBuffers(), deltaTime);

        Mouse mouse = Mouse.current;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame && !IsOverPanel(mouse.position.ReadValue())
            && _map.TryScreenPositionToMapPosition(Map.MapCoordinateSystem.CENTER_LEFT, out Vector2 click))
        {
            ApplyKnockback(click);
        }

        SharedGameEventBus.Bus.Raise(new SimulationCompleteEvent
        {
            deltaTime = deltaTime,
            simulationTime = _simulationTime,
            simulationAdvanced = deltaTime > 0f,
            knockbackEvents = _knockbackEvents.AsArray()
        });
    }

    /// <summary>Clears every slot and refills the circle with an even sunflower spread.</summary>
    [ContextMenu("Respawn")]
    void Respawn()
    {
        // The context menu can run outside play mode, before Awake has created the manager.
        if (_enemies == null)
            return;

        _enemies.Clear();
        _spawnPositions.Clear();
        Vector2 center = _playfield.center;
        for (int i = 0; i < enemyCount; i++)
        {
            float radius = circleRadius * Mathf.Sqrt((i + 0.5f) / enemyCount);
            float angle = i * GoldenAngle;
            _spawnPositions.Add(center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
        }
        _enemies.CreateEnemies(_spawnPositions, enemy, 1f, moveSpeedMultiplier);
    }

    void ApplyKnockback(float2 center)
    {
        EnemyBuffers enemies = _enemies.GetBuffers();
        for (int i = 0; i < enemies.SlotCount; i++)
        {
            if (!enemies.IsLive(i) || enemies.IsMapObject(i))
                continue;

            EnemyMotion motion = enemies.Motion[i];
            float2 delta = motion.position - center;
            float reach = hitRadius + enemies.Hurtboxes[i].radius;
            if (math.lengthsq(delta) > reach * reach)
                continue;

            float2 direction = math.lengthsq(delta) > 1e-12f ? math.normalize(delta) : new float2(-1f, 0f);
            motion.knockbackVelocity += direction * knockbackStrength;
            enemies.Motion[i] = motion;
            _knockbackEvents.Add(new KnockbackEvent
            {
                enemyEntityId = enemies.GetEntityId(i),
                strength = knockbackStrength
            });
        }
    }

    static bool IsOverPanel(Vector2 screenPosition) =>
        PanelRect.Contains(new Vector2(screenPosition.x, Screen.height - screenPosition.y));

    void OnGUI()
    {
        GUILayout.BeginArea(PanelRect, GUI.skin.box);
        GUILayout.Label("LMB: knock back    R: reset");
        GUILayout.Label($"Strength {knockbackStrength:0}");
        knockbackStrength = GUILayout.HorizontalSlider(knockbackStrength, 0f, 2000f);
        GUILayout.Label($"Hit radius {hitRadius:0}");
        hitRadius = GUILayout.HorizontalSlider(hitRadius, 0f, 400f);
        GUILayout.Label($"Time scale {timeScale:0.00}");
        timeScale = GUILayout.HorizontalSlider(timeScale, 0f, 2f);
        if (GUILayout.Button("Reset"))
            Respawn();
        GUILayout.EndArea();
    }

    void OnDrawGizmos()
    {
        if (_map == null || !_map.HasPlayfieldTransform)
            return;

        Gizmos.color = Color.yellow;
        DrawPlayfieldCircle(_playfield.center, circleRadius);
        if (_map.TryScreenPositionToMapPosition(Map.MapCoordinateSystem.CENTER_LEFT, out Vector2 hover))
        {
            Gizmos.color = Color.red;
            DrawPlayfieldCircle(hover, hitRadius);
        }
    }

    void DrawPlayfieldCircle(Vector2 center, float radius)
    {
        const int segments = 48;
        Matrix4x4 localToWorld = _map.LocalToWorld;
        Vector3 previous = localToWorld.MultiplyPoint3x4(center + new Vector2(radius, 0f));
        for (int i = 1; i <= segments; i++)
        {
            float angle = i * (2f * Mathf.PI / segments);
            Vector3 next = localToWorld.MultiplyPoint3x4(center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
            Gizmos.DrawLine(previous, next);
            previous = next;
        }
    }
}
