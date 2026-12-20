using BridgeOfBlood.Data.Enemies;
using BridgeOfBlood.Data.Shared;
using EZServiceLocation;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Gives every enemy slot a Verlet humanoid and draws them through the debug and stroke renderers.
/// Reads enemies only through <see cref="IEnemyQuery.Buffers"/> and places bodies through <see cref="IMapService"/>; the
/// simulation never references this type.
///
/// Body <c>i</c> represents slot <c>i</c> for the whole round (slots are not recycled until the round resets). Each frame
/// a live slot's hip XZ is written to the enemy; limbs are left alone so the solver pulls them. Knockback events kick the
/// hip upward; gravity owns Y. Dead slots and map-object slots hold an inactive body that is neither solved nor drawn.
/// </summary>
/// <remarks>
/// Bodies are built with the playfield's rotation and no scale, so preset lengths, stroke radii, and gravity are all in
/// world units. The floor is the playfield's bottom edge.
/// </remarks>
[DefaultExecutionOrder(50)]
public sealed class EnemyRigidBodyPresenter : MonoBehaviour
{
	[SerializeField] EnemyVisualPreset preset;

	[Header("Rendering")]
	[SerializeField] EnemyRigidBodyDebugRenderer debugRenderer;
	[SerializeField] bool drawDebug;
	[SerializeField] EnemyScreenSpaceRenderer strokeRenderer;
	[SerializeField] bool drawStrokes = true;
	[Tooltip("World units added to each stroke quad's distance from the camera. Negative draws strokes in front of the debug view.")]
	[SerializeField] float strokeDepthOffset = -0.5f;

	[Header("Verlet")]
	[SerializeField] bool simulateVerlet = true;
	[Tooltip("Writes each live hip to the enemy and applies knockback hops. Off leaves bodies where they spawned.")]
	[SerializeField] bool trackHips = true;
	[SerializeField] Vector3 gravity = new Vector3(0f, -9.81f, 0f);
	[Min(1)]
	[SerializeField] int solverIterations = 8;
	[Tooltip("Fraction of velocity kept each step.")]
	[Range(0f, 1f)]
	[SerializeField] float damping = 0.98f;
	[Tooltip("Fraction of horizontal velocity removed each step while a particle rests on the floor. 0 slides, 1 sticks.")]
	[Range(0f, 1f)]
	[SerializeField] float friction;
	[Tooltip("World-space upward speed (units/sec) applied to the hip per unit of knockback strength.")]
	[SerializeField] float upSpeedPerStrength = 0.01f;

	IEnemyQuery _enemies;
	IMapService _map;
	int _resetCount;

	EnemyRigidBodyBuffers _bodies;
	NativeArray<DistanceConstraint> _constraints;
	/// <summary>1 while the slot still tracks a live enemy.</summary>
	NativeList<byte> _tracking;
	NativeList<float2> _hipLockXZ;

	void OnEnable()
	{
		_bodies = new EnemyRigidBodyBuffers(0, Allocator.Persistent);
		_tracking = new NativeList<byte>(Allocator.Persistent);
		_hipLockXZ = new NativeList<float2>(Allocator.Persistent);
		SharedGameEventBus.Bus.SubscribeTo<SimulationCompleteEvent>(OnSimulationComplete);
		ServicesRegisteredEvent.SubscribeAndCatchUp(OnServicesRegistered);
	}

	void OnDisable()
	{
		SharedGameEventBus.Bus.UnsubscribeFrom<SimulationCompleteEvent>(OnSimulationComplete);
		ServicesRegisteredEvent.Unsubscribe(OnServicesRegistered);
		_bodies.Dispose();
		if (_constraints.IsCreated)
			_constraints.Dispose();
		_tracking.Dispose();
		_hipLockXZ.Dispose();
		_enemies = null;
		_map = null;
	}

	void OnServicesRegistered(ref ServicesRegisteredEvent _)
	{
		_enemies = ServiceLocator.Current.GetService<IEnemyQuery>();
		_map = ServiceLocator.Current.GetService<IMapService>();
		_resetCount = _enemies.ResetCount;
		ClearBodies();
	}

	void OnSimulationComplete(ref SimulationCompleteEvent @event)
	{
		if (_enemies == null || !_map.HasPlayfieldTransform)
			return;

		Matrix4x4 localToWorld = _map.LocalToWorld;
		EnemyBuffers enemies = _enemies.Buffers;
		SyncSlots(localToWorld, enemies);
		float deltaTime = @event.simulationAdvanced ? @event.deltaTime : 0f;
		if (trackHips)
			ApplyHips(localToWorld, enemies, @event.knockbackEvents, deltaTime);

		if (simulateVerlet && @event.simulationAdvanced)
		{
			float floorY = localToWorld.MultiplyPoint3x4(new Vector3(0f, -_map.Map.height * 0.5f, 0f)).y;
			EnemyVerletSolver.SolveEnemies(
				_bodies,
				_constraints,
				@event.deltaTime,
				gravity,
				floorY,
				solverIterations,
				damping,
				friction,
				_hipLockXZ.AsArray(),
				_tracking.AsArray());
		}

		NativeArray<float3> positions = _bodies.positions.AsArray();
		NativeArray<byte> active = _bodies.active.AsArray();
		if (drawDebug)
			debugRenderer.Draw(positions, active, _constraints);
		if (drawStrokes)
			strokeRenderer.Draw(positions, active, _tracking.AsArray(), strokeDepthOffset);
	}

	/// <summary>Starts over when the round resets, then appends a body for every slot allocated since last frame.</summary>
	void SyncSlots(Matrix4x4 localToWorld, EnemyBuffers enemies)
	{
		int slotCount = enemies.SlotCount;
		if (_enemies.ResetCount != _resetCount || slotCount < _bodies.BodyCount)
		{
			_resetCount = _enemies.ResetCount;
			ClearBodies();
		}

		NativeArray<EnemyId> ids = enemies.Ids;
		NativeArray<EnemyMotion> motion = enemies.Motion;
		Quaternion rotation = localToWorld.rotation;
		for (int i = _bodies.BodyCount; i < slotCount; i++)
		{
			float2 position = motion[i].position;
			int bodyIndex = _bodies.AddBodySlot();
			if (ids[i].IsMapObject != 0)
			{
				_tracking.Add(0);
				continue;
			}

			EnemyRigidBodyFactory.WriteUprightPose(ref _bodies, bodyIndex, preset.ScaledSkeleton, preset.ScaledOriginalPose, preset.jointLimits,
				Matrix4x4.TRS(HipTarget(localToWorld, position), rotation, Vector3.one), (uint)(i + 1));
			_tracking.Add(1);
		}

		_hipLockXZ.ResizeUninitialized(slotCount);
	}

	/// <summary>
	/// Writes each live hip's XZ to the enemy. Limbs stay put so the solver swings them. Knockback strength kicks Y.
	/// </summary>
	void ApplyHips(Matrix4x4 localToWorld, EnemyBuffers enemies, NativeArray<KnockbackEvent> knockbackEvents, float deltaTime)
	{
		NativeArray<EnemyId> ids = enemies.Ids;
		NativeArray<EnemyMotion> motion = enemies.Motion;
		int bodyCount = _bodies.BodyCount;
		for (int i = 0; i < bodyCount; i++)
		{
			if (_tracking[i] == 0)
				continue;

			if (ids[i].IsAlive == 0)
			{
				_bodies.active[i] = 0;
				_tracking[i] = 0;
				continue;
			}

			float3 target = HipTarget(localToWorld, motion[i].position);
			_hipLockXZ[i] = new float2(target.x, target.z);

			int hipIndex = i * HumanoidTopology.ParticleCount + HumanoidTopology.Hip;
			float3 pos = _bodies.positions[hipIndex];
			pos.x = target.x;
			pos.z = target.z;
			_bodies.positions[hipIndex] = pos;

			float3 prev = _bodies.previousPositions[hipIndex];
			prev.x = target.x;
			prev.z = target.z;
			_bodies.previousPositions[hipIndex] = prev;
		}

		if (deltaTime <= 0f || !knockbackEvents.IsCreated)
			return;

		for (int i = 0; i < knockbackEvents.Length; i++)
		{
			KnockbackEvent knockback = knockbackEvents[i];
			if (!enemies.IsValid(knockback.enemyEntityId))
				continue;

			int index = knockback.enemyEntityId.Index;
			if (index < 0 || index >= bodyCount || _tracking[index] == 0)
				continue;

			int hipIndex = index * HumanoidTopology.ParticleCount + HumanoidTopology.Hip;
			float3 prev = _bodies.previousPositions[hipIndex];
			prev.y -= knockback.strength * upSpeedPerStrength * deltaTime;
			_bodies.previousPositions[hipIndex] = prev;
		}
	}

	static float3 HipTarget(Matrix4x4 localToWorld, float2 position)
	{
		return localToWorld.MultiplyPoint3x4(new Vector3(position.x, position.y, 0f));
	}

	/// <summary>Also rebuilds the constraints, so preset edits (such as <c>scale</c>) apply from the next round.</summary>
	void ClearBodies()
	{
		_bodies.Clear();
		_tracking.Clear();
		if (_constraints.IsCreated)
			_constraints.Dispose();
		_constraints = EnemyRigidBodyFactory.CreateConstraints(preset.ScaledSkeleton, preset.ScaledOriginalPose, preset.jointLimits, Allocator.Persistent);
	}
}
