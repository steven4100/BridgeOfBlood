using BridgeOfBlood.Data.Enemies;
using BridgeOfBlood.Data.Shared;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Spawns a burst of Verlet enemies over a floor rectangle, steps them every frame, and hands them to the debug and
/// stroke renderers (each can be toggled off). Bodies live in world space; press R or use the context menu to respawn.
/// </summary>
public class EnemyRigidBodyTestBed : MonoBehaviour
{
    [SerializeField] EnemyVisualPreset preset;

    [Header("Rendering")]
    [SerializeField] EnemyRigidBodyDebugRenderer debugRenderer;
    [SerializeField] bool drawDebug = true;
    [SerializeField] EnemyScreenSpaceRenderer strokeRenderer;
    [SerializeField] bool drawStrokes = true;
    [Tooltip("World units added to each stroke quad's distance from the camera. Negative draws strokes in front of the debug view.")]
    [SerializeField] float strokeDepthOffset = -0.5f;

    [Header("Spawn")]
    [Min(0)]
    [SerializeField] int enemyCount = 500;
    [Tooltip("Spawn area on the floor, X by Z, centered on this transform.")]
    [SerializeField] Vector2 floorSize = new Vector2(20f, 20f);
    [Tooltip("Hip height above the floor at spawn.")]
    [SerializeField] FloatRange spawnHeight = new FloatRange { min = 1f, max = 3f };
    [Tooltip("Pitch and roll are each random within this angle; yaw is random over a full turn.")]
    [Range(0f, 90f)]
    [SerializeField] float maxTiltDegrees = 30f;
    [Tooltip("The same seed spawns the same layout.")]
    [SerializeField] uint seed = 1;

    [Header("Verlet")]
    [SerializeField] bool simulateVerlet = true;
    [SerializeField] Vector3 gravity = new Vector3(0f, -9.81f, 0f);
    [Tooltip("World Y of the floor plane particles rest on.")]
    [SerializeField] float floorY;
    [Min(1)]
    [SerializeField] int solverIterations = 8;
    [Tooltip("Fraction of velocity kept each step.")]
    [Range(0f, 1f)]
    [SerializeField] float damping = 0.98f;
    [Tooltip("Fraction of horizontal velocity removed each step while a particle rests on the floor. 0 slides, 1 sticks.")]
    [Range(0f, 1f)]
    [SerializeField] float friction;

    EnemyRigidBodyBuffers _bodies;
    NativeArray<DistanceConstraint> _constraints;

    void OnEnable()
    {
        _bodies = new EnemyRigidBodyBuffers(enemyCount, Allocator.Persistent);
        Respawn();
    }

    void OnDisable()
    {
        _bodies.Dispose();
        if (_constraints.IsCreated)
            _constraints.Dispose();
    }

    void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.rKey.wasPressedThisFrame)
            Respawn();

        if (simulateVerlet)
            EnemyVerletSolver.SolveEnemies(_bodies, _constraints, Time.deltaTime, gravity, floorY, solverIterations, damping, friction);

        NativeArray<float3> positions = _bodies.positions.AsArray();
        NativeArray<byte> active = _bodies.active.AsArray();
        if (drawDebug)
            debugRenderer.Draw(positions, active, _constraints);
        if (drawStrokes)
            strokeRenderer.Draw(positions, active, active, strokeDepthOffset);
    }

    [ContextMenu("Respawn")]
    void Respawn()
    {
        // The context menu can run outside play mode, before OnEnable has allocated the buffers.
        if (!_bodies.IsCreated)
            return;

        // Rebuilt so preset edits (such as scale) apply on respawn.
        if (_constraints.IsCreated)
            _constraints.Dispose();
        _constraints = EnemyRigidBodyFactory.CreateConstraints(preset.ScaledSkeleton, preset.ScaledOriginalPose, preset.jointLimits, Allocator.Persistent);

        var rng = new Unity.Mathematics.Random(math.max(seed, 1u));
        Vector3 center = transform.position;
        _bodies.Resize(enemyCount);
        for (int i = 0; i < enemyCount; i++)
        {
            Vector3 position = new Vector3(
                center.x + rng.NextFloat(-0.5f, 0.5f) * floorSize.x,
                floorY + spawnHeight.ResolveUniform(ref rng),
                center.z + rng.NextFloat(-0.5f, 0.5f) * floorSize.y);
            Quaternion rotation = Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f)
                * Quaternion.Euler(rng.NextFloat(-maxTiltDegrees, maxTiltDegrees), 0f, rng.NextFloat(-maxTiltDegrees, maxTiltDegrees));

            EnemyRigidBodyFactory.WriteUprightPose(ref _bodies, i, preset.ScaledSkeleton, preset.ScaledOriginalPose, preset.jointLimits,
                Matrix4x4.TRS(position, rotation, Vector3.one), rng.NextUInt() | 1u);
        }
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Vector3 center = transform.position;
        Gizmos.DrawWireCube(new Vector3(center.x, floorY, center.z), new Vector3(floorSize.x, 0f, floorSize.y));
    }
}
