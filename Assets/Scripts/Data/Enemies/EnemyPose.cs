using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace BridgeOfBlood.Data.Enemies
{
	using Random = Unity.Mathematics.Random;

	/// <summary>
	/// Particle indices of the humanoid rigid body. Left is the character's left (-X in the bind pose). The torso is the
	/// hip and both shoulders, braced as a triangle; the head hangs from both shoulders. The pelvis is the hip plus a left
	/// and right hip joint, each braced to the hip and both shoulders; each leg hangs from its own hip joint.
	/// </summary>
	public static class HumanoidTopology
	{
		public const int ParticleCount = 14;
		public const int BoneCount = 20;
		public const int JointLimitCount = 6;
		public const int ConstraintCount = BoneCount + JointLimitCount;

		public const int Hip = 0;
		public const int LeftShoulder = 1;
		public const int RightShoulder = 2;
		public const int Head = 3;

		public const int LeftElbow = 4;
		public const int LeftHand = 5;
		public const int RightElbow = 6;
		public const int RightHand = 7;

		public const int LeftKnee = 8;
		public const int LeftFoot = 9;
		public const int RightKnee = 10;
		public const int RightFoot = 11;

		public const int LeftHip = 12;
		public const int RightHip = 13;
	}

	/// <summary>
	/// Keeps the distance between two particles within [<see cref="minLength"/>, <see cref="maxLength"/>]. Bones use equal
	/// bounds; joint limits use a range and only push back once the distance leaves it.
	/// </summary>
	public struct DistanceConstraint
	{
		public int particle1;
		public int particle2;
		public float minLength;
		public float maxLength;

		public bool IsRange => minLength < maxLength;
	}

	/// <summary>
	/// Parallel particle buffers for all enemy rigid bodies, laid out body-major: body <c>b</c>'s particle <c>p</c> lives
	/// at <c>b * HumanoidTopology.ParticleCount + p</c>. Inactive bodies (<see cref="active"/> == 0) stay in slot order and
	/// are skipped by the solver and renderers.
	/// </summary>
	public struct EnemyRigidBodyBuffers : IDisposable
	{
		public NativeList<float3> positions;
		public NativeList<float3> previousPositions;
		public NativeList<float> inverseMasses;
		public NativeList<byte> active;

		public bool IsCreated => active.IsCreated;
		public int BodyCount => active.Length;

		public EnemyRigidBodyBuffers(int initialBodyCapacity, Allocator allocator)
		{
			int particleCapacity = initialBodyCapacity * HumanoidTopology.ParticleCount;
			positions = new NativeList<float3>(particleCapacity, allocator);
			previousPositions = new NativeList<float3>(particleCapacity, allocator);
			inverseMasses = new NativeList<float>(particleCapacity, allocator);
			active = new NativeList<byte>(initialBodyCapacity, allocator);
		}

		public int AddBodySlot(byte isActive = 0)
		{
			int bodyIndex = active.Length;
			int newParticleCount = (bodyIndex + 1) * HumanoidTopology.ParticleCount;
			positions.ResizeUninitialized(newParticleCount);
			previousPositions.ResizeUninitialized(newParticleCount);
			inverseMasses.ResizeUninitialized(newParticleCount);
			active.Add(isActive);
			return bodyIndex;
		}

		public void Resize(int bodyCount)
		{
			int particleCount = bodyCount * HumanoidTopology.ParticleCount;
			positions.ResizeUninitialized(particleCount);
			previousPositions.ResizeUninitialized(particleCount);
			inverseMasses.ResizeUninitialized(particleCount);
			active.ResizeUninitialized(bodyCount);
		}

		public void Clear()
		{
			positions.Clear();
			previousPositions.Clear();
			inverseMasses.Clear();
			active.Clear();
		}

		public void Dispose()
		{
			if (positions.IsCreated) positions.Dispose();
			if (previousPositions.IsCreated) previousPositions.Dispose();
			if (inverseMasses.IsCreated) inverseMasses.Dispose();
			if (active.IsCreated) active.Dispose();
		}
	}

	[System.Serializable]
	public struct EnemySkeletonConfig
	{
		public float neckLength;
		public float shoulderWidth;
		public float torsoLength;
		[Tooltip("Full distance between the left and right hip joints.")]
		public float pelvisWidth;
		public float shoulderToElbowLength;
		public float elbowToHandLength;
		public float hipToKneeLength;
		public float kneeToFootLength;

		public static EnemySkeletonConfig Default => new EnemySkeletonConfig
		{
			neckLength = 0.15f,
			shoulderWidth = 0.4f,
			torsoLength = 0.55f,
			pelvisWidth = 0.2f,
			shoulderToElbowLength = 0.3f,
			elbowToHandLength = 0.28f,
			hipToKneeLength = 0.42f,
			kneeToFootLength = 0.4f
		};

		/// <summary>Every length multiplied by <paramref name="scale"/>.</summary>
		public EnemySkeletonConfig Scaled(float scale) => new EnemySkeletonConfig
		{
			neckLength = neckLength * scale,
			shoulderWidth = shoulderWidth * scale,
			torsoLength = torsoLength * scale,
			pelvisWidth = pelvisWidth * scale,
			shoulderToElbowLength = shoulderToElbowLength * scale,
			elbowToHandLength = elbowToHandLength * scale,
			hipToKneeLength = hipToKneeLength * scale,
			kneeToFootLength = kneeToFootLength * scale
		};
	}

	/// <summary>How far elbows, knees, and hips may fold, as the inner angle at the joint (180 is a straight limb).</summary>
	[System.Serializable]
	public struct EnemyJointLimitConfig
	{
		[Tooltip("Smallest inner angle at the elbow, in degrees. 0 lets the forearm fold flat onto the upper arm.")]
		[Range(0f, 180f)]
		public float minElbowAngle;

		[Tooltip("Smallest inner angle at the knee, in degrees. 0 lets the shin fold flat onto the thigh.")]
		[Range(0f, 180f)]
		public float minKneeAngle;

		[Tooltip("Smallest inner angle at the hip between the shoulder and the knee, in degrees. Caps how far the thigh swings away from the torso in any direction. Must stay below the bind-pose angle (about 145 with the default preset).")]
		[Range(0f, 180f)]
		public float minHipAngle;

		public static EnemyJointLimitConfig Default => new EnemyJointLimitConfig
		{
			minElbowAngle = 30f,
			minKneeAngle = 30f,
			minHipAngle = 90f
		};
	}

	public static class EnemyVerletSolver
	{
		/// <summary>Longer frames are simulated as this step so a hitch does not overshoot the constraints.</summary>
		public const float MaxDeltaTime = 1f / 30f;
		const int JobBatchSize = 16;

		public static void SolveEnemies(
			EnemyRigidBodyBuffers buffers,
			NativeArray<DistanceConstraint> constraints,
			float deltaTime,
			float3 gravity,
			float floorY,
			int iterations,
			float damping,
			float friction)
		{
			if (deltaTime <= 0f || buffers.BodyCount == 0)
				return;

			new SolveEnemyRigidBodiesJob
			{
				Positions = buffers.positions.AsArray(),
				PreviousPositions = buffers.previousPositions.AsArray(),
				InverseMasses = buffers.inverseMasses.AsArray(),
				Active = buffers.active.AsArray(),
				Constraints = constraints,
				DeltaTime = math.min(deltaTime, MaxDeltaTime),
				Gravity = gravity,
				FloorY = floorY,
				Iterations = iterations,
				Damping = damping,
				Friction = math.saturate(friction)
			}.Schedule(buffers.BodyCount, JobBatchSize).Complete();
		}

		/// <param name="hipLockXZ">World XZ targets for locked hips.</param>
		/// <param name="hipLocked">1 locks body <c>i</c>'s hip XZ to <paramref name="hipLockXZ"/>[<c>i</c>] after integrate, each constraint pass, and friction.</param>
		public static void SolveEnemies(
			EnemyRigidBodyBuffers buffers,
			NativeArray<DistanceConstraint> constraints,
			float deltaTime,
			float3 gravity,
			float floorY,
			int iterations,
			float damping,
			float friction,
			NativeArray<float2> hipLockXZ,
			NativeArray<byte> hipLocked)
		{
			if (deltaTime <= 0f || buffers.BodyCount == 0)
				return;

			new SolveEnemyRigidBodiesWithHipLockJob
			{
				Positions = buffers.positions.AsArray(),
				PreviousPositions = buffers.previousPositions.AsArray(),
				InverseMasses = buffers.inverseMasses.AsArray(),
				Active = buffers.active.AsArray(),
				Constraints = constraints,
				DeltaTime = math.min(deltaTime, MaxDeltaTime),
				Gravity = gravity,
				FloorY = floorY,
				Iterations = iterations,
				Damping = damping,
				Friction = math.saturate(friction),
				HipLockXZ = hipLockXZ,
				HipLocked = hipLocked
			}.Schedule(buffers.BodyCount, JobBatchSize).Complete();
		}
	}

	/// <summary>One Verlet step per body: damped integration, then distance constraints and the floor plane, repeated, then floor friction once.</summary>
	[BurstCompile]
	public struct SolveEnemyRigidBodiesJob : IJobParallelFor
	{
		[NativeDisableParallelForRestriction] public NativeArray<float3> Positions;
		[NativeDisableParallelForRestriction] public NativeArray<float3> PreviousPositions;
		[ReadOnly] public NativeArray<float> InverseMasses;
		[ReadOnly] public NativeArray<byte> Active;
		[ReadOnly] public NativeArray<DistanceConstraint> Constraints;
		public float DeltaTime;
		public float3 Gravity;
		public float FloorY;
		public int Iterations;
		public float Damping;
		/// <summary>Fraction of horizontal velocity removed each step for particles resting on the floor. 0 slides, 1 sticks.</summary>
		public float Friction;

		public void Execute(int index)
		{
			if (Active[index] == 0)
				return;

			int offset = index * HumanoidTopology.ParticleCount;
			EnemyVerletStep.Integrate(Positions, PreviousPositions, InverseMasses, offset, Gravity, DeltaTime, Damping);
			for (int i = 0; i < Iterations; i++)
			{
				EnemyVerletStep.SolveDistanceConstraints(Positions, InverseMasses, offset, Constraints);
				EnemyVerletStep.SolveFloor(Positions, PreviousPositions, offset, FloorY);
			}
			EnemyVerletStep.ApplyFloorFriction(Positions, PreviousPositions, offset, FloorY, Friction);
		}
	}

	/// <summary>Same as <see cref="SolveEnemyRigidBodiesJob"/>, but rewrites locked hip XZ after integrate, each constraint pass, and friction.</summary>
	[BurstCompile]
	public struct SolveEnemyRigidBodiesWithHipLockJob : IJobParallelFor
	{
		[NativeDisableParallelForRestriction] public NativeArray<float3> Positions;
		[NativeDisableParallelForRestriction] public NativeArray<float3> PreviousPositions;
		[ReadOnly] public NativeArray<float> InverseMasses;
		[ReadOnly] public NativeArray<byte> Active;
		[ReadOnly] public NativeArray<DistanceConstraint> Constraints;
		public float DeltaTime;
		public float3 Gravity;
		public float FloorY;
		public int Iterations;
		public float Damping;
		public float Friction;
		[ReadOnly] public NativeArray<float2> HipLockXZ;
		[ReadOnly] public NativeArray<byte> HipLocked;

		public void Execute(int index)
		{
			if (Active[index] == 0)
				return;

			int offset = index * HumanoidTopology.ParticleCount;
			bool lockHip = HipLocked[index] != 0;
			float2 hipXZ = lockHip ? HipLockXZ[index] : default;

			EnemyVerletStep.Integrate(Positions, PreviousPositions, InverseMasses, offset, Gravity, DeltaTime, Damping);
			if (lockHip)
				EnemyVerletStep.LockHipXZ(Positions, PreviousPositions, offset, hipXZ);
			for (int i = 0; i < Iterations; i++)
			{
				EnemyVerletStep.SolveDistanceConstraints(Positions, InverseMasses, offset, Constraints);
				EnemyVerletStep.SolveFloor(Positions, PreviousPositions, offset, FloorY);
				if (lockHip)
					EnemyVerletStep.LockHipXZ(Positions, PreviousPositions, offset, hipXZ);
			}
			EnemyVerletStep.ApplyFloorFriction(Positions, PreviousPositions, offset, FloorY, Friction);
			if (lockHip)
				EnemyVerletStep.LockHipXZ(Positions, PreviousPositions, offset, hipXZ);
		}
	}

	static class EnemyVerletStep
	{
		public static void Integrate(
			NativeArray<float3> positions,
			NativeArray<float3> previousPositions,
			NativeArray<float> inverseMasses,
			int offset,
			float3 gravity,
			float deltaTime,
			float damping)
		{
			float3 acceleration = gravity * (deltaTime * deltaTime);
			int end = offset + HumanoidTopology.ParticleCount;
			for (int i = offset; i < end; i++)
			{
				if (inverseMasses[i] == 0f)
					continue;

				float3 position = positions[i];
				float3 velocity = (position - previousPositions[i]) * damping;
				previousPositions[i] = position;
				positions[i] = position + velocity + acceleration;
			}
		}

		public static void SolveDistanceConstraints(
			NativeArray<float3> positions,
			NativeArray<float> inverseMasses,
			int offset,
			NativeArray<DistanceConstraint> constraints)
		{
			for (int i = 0; i < constraints.Length; i++)
			{
				DistanceConstraint constraint = constraints[i];
				int idx1 = offset + constraint.particle1;
				int idx2 = offset + constraint.particle2;
				float3 posA = positions[idx1];
				float3 posB = positions[idx2];
				float invA = inverseMasses[idx1];
				float invB = inverseMasses[idx2];

				float3 delta = posB - posA;
				float length = math.length(delta);
				float target = math.clamp(length, constraint.minLength, constraint.maxLength);
				float totalInverseMass = invA + invB;
				if (totalInverseMass == 0f || length == 0f || target == length)
					continue;

				float3 correction = delta * ((length - target) / (length * totalInverseMass));
				positions[idx1] = posA + correction * invA;
				positions[idx2] = posB - correction * invB;
			}
		}

		// Matching previousPosition.y removes vertical velocity. Horizontal velocity is left for ApplyFloorFriction.
		public static void SolveFloor(
			NativeArray<float3> positions,
			NativeArray<float3> previousPositions,
			int offset,
			float floorY)
		{
			int end = offset + HumanoidTopology.ParticleCount;
			for (int i = offset; i < end; i++)
			{
				float3 position = positions[i];
				if (position.y >= floorY)
					continue;

				position.y = floorY;
				positions[i] = position;
				float3 previous = previousPositions[i];
				previous.y = floorY;
				previousPositions[i] = previous;
			}
		}

		// Once per step, after the constraint iterations, so friction does not compound with the iteration count.
		public static void ApplyFloorFriction(
			NativeArray<float3> positions,
			NativeArray<float3> previousPositions,
			int offset,
			float floorY,
			float friction)
		{
			float keep = 1f - friction;
			if (keep == 1f)
				return;

			int end = offset + HumanoidTopology.ParticleCount;
			for (int i = offset; i < end; i++)
			{
				float3 position = positions[i];
				if (position.y > floorY)
					continue;

				float3 previous = previousPositions[i];
				previous.x = math.lerp(position.x, previous.x, keep);
				previous.z = math.lerp(position.z, previous.z, keep);
				previousPositions[i] = previous;
			}
		}

		public static void LockHipXZ(
			NativeArray<float3> positions,
			NativeArray<float3> previousPositions,
			int offset,
			float2 hipXZ)
		{
			int hipIndex = offset + HumanoidTopology.Hip;
			float3 pos = positions[hipIndex];
			pos.x = hipXZ.x;
			pos.z = hipXZ.y;
			positions[hipIndex] = pos;

			float3 prev = previousPositions[hipIndex];
			prev.x = hipXZ.x;
			prev.z = hipXZ.y;
			previousPositions[hipIndex] = prev;
		}
	}

	[System.Serializable]
	public struct EnemyOriginalPoseConfig
	{
		[Tooltip("Full distance between the knee joints, held for the whole solve. Legs stay straight at rest, so the feet spread with the knees.")]
		public float kneeDistance;

		[Tooltip("How far above a straight hang a limb can start, in degrees. Arms rise, elbows and knees bend, and the legs lean. 0 hangs straight down. The hip limit clamps the lean.")]
		[Range(0f, 90f)]
		public float limbHeightVariance;

		[Tooltip("How far each arm's heading can turn from straight out to the side, in degrees.")]
		[Range(0f, 90f)]
		public float limbAngleVariance;

		public static EnemyOriginalPoseConfig Default => new EnemyOriginalPoseConfig
		{
			kneeDistance = 0.2f,
			limbHeightVariance = 40f,
			limbAngleVariance = 35f
		};

		/// <summary>Knee distance multiplied by <paramref name="scale"/>; the variances are angles and stay put.</summary>
		public EnemyOriginalPoseConfig Scaled(float scale)
		{
			EnemyOriginalPoseConfig scaled = this;
			scaled.kneeDistance *= scale;
			return scaled;
		}
	}

	public static class EnemyRigidBodyFactory
	{
		/// <summary>
		/// Builds the shared distance constraints (bones and joint limits) for a preset from a canonical local pose.
		/// Rest lengths depend only on the preset configs, not per-body pose variance.
		/// </summary>
		public static NativeArray<DistanceConstraint> CreateConstraints(
			EnemySkeletonConfig config,
			EnemyOriginalPoseConfig poseConfig,
			EnemyJointLimitConfig jointLimits,
			Allocator allocator)
		{
			// Canonical local pose (Y-up, facing +Z, left is -X).
			float3 hip = float3.zero;
			float3 shoulderMid = new float3(0f, config.torsoLength, 0f);
			float halfShoulder = config.shoulderWidth * 0.5f;
			float3 leftShoulder = shoulderMid + new float3(-halfShoulder, 0f, 0f);
			float3 rightShoulder = shoulderMid + new float3(halfShoulder, 0f, 0f);
			float3 head = shoulderMid + new float3(0f, config.neckLength, 0f);

			float3 leftElbow = leftShoulder + new float3(0f, -config.shoulderToElbowLength, 0f);
			float3 leftHand = leftElbow + new float3(0f, -config.elbowToHandLength, 0f);
			float3 rightElbow = rightShoulder + new float3(0f, -config.shoulderToElbowLength, 0f);
			float3 rightHand = rightElbow + new float3(0f, -config.elbowToHandLength, 0f);

			float halfPelvis = config.pelvisWidth * 0.5f;
			float3 leftHip = new float3(-halfPelvis, 0f, 0f);
			float3 rightHip = new float3(halfPelvis, 0f, 0f);
			float kneeSpread = poseConfig.kneeDistance * 0.5f - halfPelvis;
			PlaceStraightLeg(leftHip, -kneeSpread, config.hipToKneeLength, config.kneeToFootLength, out Vector3 leftKneeV, out Vector3 leftFootV);
			PlaceStraightLeg(rightHip, kneeSpread, config.hipToKneeLength, config.kneeToFootLength, out Vector3 rightKneeV, out Vector3 rightFootV);

			var p = new NativeArray<float3>(HumanoidTopology.ParticleCount, Allocator.Temp);
			p[HumanoidTopology.Hip] = hip;
			p[HumanoidTopology.LeftShoulder] = leftShoulder;
			p[HumanoidTopology.RightShoulder] = rightShoulder;
			p[HumanoidTopology.Head] = head;
			p[HumanoidTopology.LeftElbow] = leftElbow;
			p[HumanoidTopology.LeftHand] = leftHand;
			p[HumanoidTopology.RightElbow] = rightElbow;
			p[HumanoidTopology.RightHand] = rightHand;
			p[HumanoidTopology.LeftKnee] = leftKneeV;
			p[HumanoidTopology.LeftFoot] = leftFootV;
			p[HumanoidTopology.RightKnee] = rightKneeV;
			p[HumanoidTopology.RightFoot] = rightFootV;
			p[HumanoidTopology.LeftHip] = leftHip;
			p[HumanoidTopology.RightHip] = rightHip;

			var constraints = new NativeArray<DistanceConstraint>(HumanoidTopology.ConstraintCount, allocator);
			int cursor = 0;

			AddBone(constraints, ref cursor, p, HumanoidTopology.Hip, HumanoidTopology.LeftShoulder);
			AddBone(constraints, ref cursor, p, HumanoidTopology.Hip, HumanoidTopology.RightShoulder);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftShoulder, HumanoidTopology.RightShoulder);
			// Tied to three torso points, not two, so a hip joint cannot hinge about a hip-to-shoulder edge.
			AddBone(constraints, ref cursor, p, HumanoidTopology.Hip, HumanoidTopology.LeftHip);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftShoulder, HumanoidTopology.LeftHip);
			AddBone(constraints, ref cursor, p, HumanoidTopology.RightShoulder, HumanoidTopology.LeftHip);
			AddBone(constraints, ref cursor, p, HumanoidTopology.Hip, HumanoidTopology.RightHip);
			AddBone(constraints, ref cursor, p, HumanoidTopology.RightShoulder, HumanoidTopology.RightHip);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftShoulder, HumanoidTopology.RightHip);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftShoulder, HumanoidTopology.Head);
			AddBone(constraints, ref cursor, p, HumanoidTopology.RightShoulder, HumanoidTopology.Head);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftShoulder, HumanoidTopology.LeftElbow);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftElbow, HumanoidTopology.LeftHand);
			AddBone(constraints, ref cursor, p, HumanoidTopology.RightShoulder, HumanoidTopology.RightElbow);
			AddBone(constraints, ref cursor, p, HumanoidTopology.RightElbow, HumanoidTopology.RightHand);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftHip, HumanoidTopology.LeftKnee);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftKnee, HumanoidTopology.LeftFoot);
			AddBone(constraints, ref cursor, p, HumanoidTopology.RightHip, HumanoidTopology.RightKnee);
			AddBone(constraints, ref cursor, p, HumanoidTopology.RightKnee, HumanoidTopology.RightFoot);
			AddBone(constraints, ref cursor, p, HumanoidTopology.LeftKnee, HumanoidTopology.RightKnee);

			AddJointLimit(constraints, ref cursor, p, HumanoidTopology.LeftShoulder, HumanoidTopology.LeftElbow, HumanoidTopology.LeftHand, jointLimits.minElbowAngle);
			AddJointLimit(constraints, ref cursor, p, HumanoidTopology.RightShoulder, HumanoidTopology.RightElbow, HumanoidTopology.RightHand, jointLimits.minElbowAngle);
			AddJointLimit(constraints, ref cursor, p, HumanoidTopology.LeftHip, HumanoidTopology.LeftKnee, HumanoidTopology.LeftFoot, jointLimits.minKneeAngle);
			AddJointLimit(constraints, ref cursor, p, HumanoidTopology.RightHip, HumanoidTopology.RightKnee, HumanoidTopology.RightFoot, jointLimits.minKneeAngle);
			AddJointLimit(constraints, ref cursor, p, HumanoidTopology.LeftShoulder, HumanoidTopology.LeftHip, HumanoidTopology.LeftKnee, jointLimits.minHipAngle);
			AddJointLimit(constraints, ref cursor, p, HumanoidTopology.RightShoulder, HumanoidTopology.RightHip, HumanoidTopology.RightKnee, jointLimits.minHipAngle);

			p.Dispose();
			return constraints;
		}

		/// <summary>
		/// Writes an upright pose into <paramref name="buffers"/> at <paramref name="bodyIndex"/>, mapped into world space
		/// by <paramref name="localToWorld"/>. The torso stands straight. Each arm hangs from its shoulder, raised and
		/// turned within <see cref="EnemyOriginalPoseConfig.limbHeightVariance"/> and
		/// <see cref="EnemyOriginalPoseConfig.limbAngleVariance"/>, and each shin bends within the same height variance.
		/// <paramref name="poseSeed"/> picks that variation; the same seed rebuilds the same pose. The hip lean is clamped
		/// so the pose starts inside <paramref name="jointLimits"/>.
		/// </summary>
		public static void WriteUprightPose(
			ref EnemyRigidBodyBuffers buffers,
			int bodyIndex,
			EnemySkeletonConfig config,
			EnemyOriginalPoseConfig poseConfig,
			EnemyJointLimitConfig jointLimits,
			Matrix4x4 localToWorld,
			uint poseSeed)
		{
			var rng = new Random(math.max(poseSeed, 1u));
			float height = math.max(poseConfig.limbHeightVariance, 0f);
			float angle = math.max(poseConfig.limbAngleVariance, 0f);

			// Local frame is Y-up, facing +Z. Left is -X.
			Vector3 hip = Vector3.zero;
			Vector3 shoulderMid = hip + Vector3.up * config.torsoLength;
			float halfShoulder = config.shoulderWidth * 0.5f;
			Vector3 leftShoulder = shoulderMid + Vector3.left * halfShoulder;
			Vector3 rightShoulder = shoulderMid + Vector3.right * halfShoulder;
			Vector3 leftArm = HangingDirection(ref rng, -1f, height, angle);
			Vector3 rightArm = HangingDirection(ref rng, 1f, height, angle);
			Vector3 leftElbow = leftShoulder + leftArm * config.shoulderToElbowLength;
			Vector3 rightElbow = rightShoulder + rightArm * config.shoulderToElbowLength;
			float halfPelvis = config.pelvisWidth * 0.5f;
			Vector3 leftHip = hip + Vector3.left * halfPelvis;
			Vector3 rightHip = hip + Vector3.right * halfPelvis;
			float kneeSpread = poseConfig.kneeDistance * 0.5f - halfPelvis;
			PlaceStraightLeg(leftHip, -kneeSpread, config.hipToKneeLength, config.kneeToFootLength, out Vector3 leftKnee, out Vector3 leftFoot);
			PlaceStraightLeg(rightHip, kneeSpread, config.hipToKneeLength, config.kneeToFootLength, out Vector3 rightKnee, out Vector3 rightFoot);
			float hipSlack = math.min(
				JointAngle(leftShoulder, leftHip, leftKnee) - jointLimits.minHipAngle,
				JointAngle(rightShoulder, rightHip, rightKnee) - jointLimits.minHipAngle);
			// One lean for both legs, so the knee-to-knee distance stays put.
			float legLean = Sample(ref rng, -height, height, hipSlack - 1f);
			SwingLeg(leftHip, ref leftKnee, ref leftFoot, legLean);
			SwingLeg(rightHip, ref rightKnee, ref rightFoot, legLean);
			leftFoot = leftKnee + Deflect((leftKnee - leftHip).normalized, SampleBend(ref rng, height, jointLimits.minKneeAngle), ref rng) * config.kneeToFootLength;
			rightFoot = rightKnee + Deflect((rightKnee - rightHip).normalized, SampleBend(ref rng, height, jointLimits.minKneeAngle), ref rng) * config.kneeToFootLength;

			int offset = bodyIndex * HumanoidTopology.ParticleCount;
			SetParticle(ref buffers, offset + HumanoidTopology.Hip, localToWorld, hip);
			SetParticle(ref buffers, offset + HumanoidTopology.LeftShoulder, localToWorld, leftShoulder);
			SetParticle(ref buffers, offset + HumanoidTopology.RightShoulder, localToWorld, rightShoulder);
			SetParticle(ref buffers, offset + HumanoidTopology.Head, localToWorld, shoulderMid + Vector3.up * config.neckLength);
			SetParticle(ref buffers, offset + HumanoidTopology.LeftElbow, localToWorld, leftElbow);
			SetParticle(ref buffers, offset + HumanoidTopology.LeftHand, localToWorld, leftElbow + Deflect(leftArm, SampleBend(ref rng, height, jointLimits.minElbowAngle), ref rng) * config.elbowToHandLength);
			SetParticle(ref buffers, offset + HumanoidTopology.RightElbow, localToWorld, rightElbow);
			SetParticle(ref buffers, offset + HumanoidTopology.RightHand, localToWorld, rightElbow + Deflect(rightArm, SampleBend(ref rng, height, jointLimits.minElbowAngle), ref rng) * config.elbowToHandLength);
			SetParticle(ref buffers, offset + HumanoidTopology.LeftKnee, localToWorld, leftKnee);
			SetParticle(ref buffers, offset + HumanoidTopology.LeftFoot, localToWorld, leftFoot);
			SetParticle(ref buffers, offset + HumanoidTopology.RightKnee, localToWorld, rightKnee);
			SetParticle(ref buffers, offset + HumanoidTopology.RightFoot, localToWorld, rightFoot);
			SetParticle(ref buffers, offset + HumanoidTopology.LeftHip, localToWorld, leftHip);
			SetParticle(ref buffers, offset + HumanoidTopology.RightHip, localToWorld, rightHip);
			buffers.active[bodyIndex] = 1;
		}

		static void SetParticle(ref EnemyRigidBodyBuffers buffers, int index, Matrix4x4 localToWorld, Vector3 localPosition)
		{
			float3 position = localToWorld.MultiplyPoint3x4(localPosition);
			buffers.positions[index] = position;
			buffers.previousPositions[index] = position;
			buffers.inverseMasses[index] = 1f;
		}

		static void AddBone(NativeArray<DistanceConstraint> constraints, ref int cursor, NativeArray<float3> particles, int particle1, int particle2)
		{
			float length = math.distance(particles[particle1], particles[particle2]);
			constraints[cursor++] = new DistanceConstraint
			{
				particle1 = particle1,
				particle2 = particle2,
				minLength = length,
				maxLength = length
			};
		}

		// Law of cosines: the joint's inner angle fixes the root-to-end distance. The maximum is the straight limb.
		static void AddJointLimit(NativeArray<DistanceConstraint> constraints, ref int cursor, NativeArray<float3> particles, int root, int joint, int end, float minAngleDegrees)
		{
			float upper = math.distance(particles[root], particles[joint]);
			float lower = math.distance(particles[joint], particles[end]);
			float minLength = math.sqrt(math.max(0f,
				upper * upper + lower * lower - 2f * upper * lower * math.cos(math.radians(minAngleDegrees))));
			constraints[cursor++] = new DistanceConstraint
			{
				particle1 = root,
				particle2 = end,
				minLength = minLength,
				maxLength = upper + lower
			};
		}

		// 0 is straight down. sideSign -1 hangs toward -X. Lift raises the arm toward a heading spread around straight out.
		static Vector3 HangingDirection(ref Random rng, float sideSign, float heightDegrees, float angleDegrees)
		{
			float lift = math.radians(Sample(ref rng, 0f, heightDegrees, heightDegrees));
			float azimuth = sideSign * math.radians(90f) + math.radians(Sample(ref rng, -angleDegrees, angleDegrees, angleDegrees));
			float3 horizontal = new float3(math.sin(azimuth), 0f, math.cos(azimuth));
			float3 direction = new float3(0f, -math.cos(lift), 0f) + horizontal * math.sin(lift);
			return direction;
		}

		// Degrees off the straight limb, at most the height variance and never past the joint's minimum inner angle.
		static float SampleBend(ref Random rng, float heightDegrees, float minInnerAngle) =>
			Sample(ref rng, 0f, heightDegrees, 180f - minInnerAngle);

		// Returns min when there is no room. limit caps how far max may sit from zero.
		static float Sample(ref Random rng, float min, float max, float limit)
		{
			limit = math.max(limit, 0f);
			min = math.clamp(min, -limit, limit);
			max = math.clamp(max, -limit, limit);
			if (max <= min)
				return min;
			return rng.NextFloat(min, max);
		}

		static Vector3 Deflect(Vector3 direction, float deflectDegrees, ref Random rng)
		{
			if (deflectDegrees <= 0f)
				return direction;

			float3 dir = math.normalizesafe(direction, new float3(0f, -1f, 0f));
			float3 axis = math.normalizesafe(math.cross(dir, new float3(0f, 0f, 1f)), new float3(1f, 0f, 0f));
			axis = math.mul(quaternion.AxisAngle(dir, rng.NextFloat(0f, math.PI * 2f)), axis);
			return math.mul(quaternion.AxisAngle(axis, math.radians(deflectDegrees)), dir);
		}

		static void SwingLeg(Vector3 pivot, ref Vector3 knee, ref Vector3 foot, float leanDegrees)
		{
			if (leanDegrees == 0f)
				return;

			Quaternion rotation = Quaternion.Euler(leanDegrees, 0f, 0f);
			knee = pivot + rotation * (knee - pivot);
			foot = pivot + rotation * (foot - pivot);
		}

		static float JointAngle(Vector3 from, Vector3 joint, Vector3 to)
		{
			Vector3 a = from - joint;
			Vector3 b = to - joint;
			if (a.sqrMagnitude == 0f || b.sqrMagnitude == 0f)
				return 180f;
			return Vector3.Angle(a, b);
		}

		// Lateral is along X. The shin continues the thigh, so the leg stays straight.
		static void PlaceStraightLeg(Vector3 hip, float lateral, float thighLength, float shinLength, out Vector3 knee, out Vector3 foot)
		{
			float drop = Mathf.Sqrt(thighLength * thighLength - lateral * lateral);
			knee = hip + new Vector3(lateral, -drop, 0f);
			Vector3 thigh = knee - hip;
			foot = knee + thigh.normalized * shinLength;
		}
	}
}
