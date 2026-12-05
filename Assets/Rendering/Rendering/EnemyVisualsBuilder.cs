using BridgeOfBlood.Data.Enemies;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// Writes a world-space offset from each head toward <see cref="LookTarget"/>, clamped to
/// <see cref="MaxOffset"/>. Bodies closer than <see cref="MinDistance"/> stay centered.
/// </summary>
[BurstCompile]
public struct AimEnemyInnerHeadsJob : IJobParallelFor
{
    [ReadOnly] public NativeArray<float3> Positions;
    [ReadOnly] public NativeArray<byte> Active;
    [ReadOnly] public NativeArray<byte> ShowInnerHead;
    public float3 LookTarget;
    public float MaxOffset;
    public float MinDistance;
    [WriteOnly] public NativeArray<float3> OutOffsets;

    public void Execute(int index)
    {
        if (Active[index] == 0 || ShowInnerHead[index] == 0 || MaxOffset <= 0f)
        {
            OutOffsets[index] = default;
            return;
        }

        float3 head = Positions[index * HumanoidTopology.ParticleCount + HumanoidTopology.Head];
        float3 toTarget = LookTarget - head;
        float distance = math.length(toTarget);
        if (distance < MinDistance || distance == 0f)
        {
            OutOffsets[index] = default;
            return;
        }

        OutOffsets[index] = toTarget * (math.min(MaxOffset, distance) / distance);
    }
}

/// <summary>Writes one visual per rigid body; row <c>i</c> is body <c>i</c>. An inactive body yields an invisible row.</summary>
[BurstCompile]
public struct BuildEnemyVisualsJob : IJobParallelFor
{
    [ReadOnly] public NativeArray<float3> Positions;
    [ReadOnly] public NativeArray<byte> Active;
    [ReadOnly] public NativeArray<byte> ShowInnerHead;
    [ReadOnly] public NativeArray<float3> InnerHeadOffsets;
    public float HeadRadius;
    /// <summary>Inner circle radius as a fraction of <see cref="HeadRadius"/>. Written as 0 when the eye is hidden.</summary>
    public float InnerHeadRadiusFraction;
    /// <summary>
    /// Added to each stroke's shoulder–hip midpoint, in the torso's own frame: +Y from the hip to the shoulder midpoint,
    /// +X along the shoulder line pointing away from the body on both sides (mirrored for the left side).
    /// </summary>
    public float2 ControlPointOffset;
    /// <summary>World units the drawn head slides along torso up. Presentation only.</summary>
    public float HeadBobAmplitude;
    /// <summary>Full bob cycles per second.</summary>
    public float HeadBobFrequency;
    /// <summary>Elapsed seconds used for the bob phase.</summary>
    public float Time;
    [WriteOnly] public NativeArray<EnemyVisuals> OutVisuals;

    public void Execute(int index)
    {
        if (Active[index] == 0)
        {
            OutVisuals[index] = default;
            return;
        }

        int offset = index * HumanoidTopology.ParticleCount;
        float3 hip = Positions[offset + HumanoidTopology.Hip];
        float3 leftShoulder = Positions[offset + HumanoidTopology.LeftShoulder];
        float3 rightShoulder = Positions[offset + HumanoidTopology.RightShoulder];

        float3 up = math.normalizesafe((leftShoulder + rightShoulder) * 0.5f - hip, new float3(0f, 1f, 0f));
        float3 across = rightShoulder - leftShoulder;
        float3 right = math.normalizesafe(across - up * math.dot(across, up), new float3(1f, 0f, 0f));
        float3 offset1 = -right * ControlPointOffset.x + up * ControlPointOffset.y;
        float3 offset2 = right * ControlPointOffset.x + up * ControlPointOffset.y;

        // Per-body phase so a crowd does not bob in lockstep. Presentation only; the Verlet head stays put.
        float phase = index * 1.6180339887f;
        float bob = HeadBobAmplitude * math.sin((Time * HeadBobFrequency + phase) * (math.PI * 2f));
        float3 headPosition = Positions[offset + HumanoidTopology.Head] + up * bob;
        bool showEye = ShowInnerHead[index] != 0;

        OutVisuals[index] = new EnemyVisuals
        {
            stroke1 = new QuadraticBezier
            {
                p0 = Positions[offset + HumanoidTopology.LeftHand],
                p1 = (leftShoulder + hip) * 0.5f + offset1,
                p2 = Positions[offset + HumanoidTopology.LeftFoot]
            },
            stroke2 = new QuadraticBezier
            {
                p0 = Positions[offset + HumanoidTopology.RightHand],
                p1 = (rightShoulder + hip) * 0.5f + offset2,
                p2 = Positions[offset + HumanoidTopology.RightFoot]
            },
            headPosition = headPosition,
            headRadius = HeadRadius,
            planeAnchor = hip,
            visible = 1f,
            innerHeadPosition = headPosition + InnerHeadOffsets[index],
            innerHeadRadius = showEye ? HeadRadius * InnerHeadRadiusFraction : 0f
        };
    }
}

/// <summary>World AABB of every active body's rendered joints, padded for head radius and control-point offset, for draw culling.</summary>
[BurstCompile]
public struct EnemyVisualsBoundsJob : IJob
{
    [ReadOnly] public NativeArray<float3> Positions;
    [ReadOnly] public NativeArray<byte> Active;
    public float Margin;
    /// <summary>[0] = min, [1] = max.</summary>
    [WriteOnly] public NativeArray<float3> OutMinMax;

    public void Execute()
    {
        float3 min = new float3(float.MaxValue);
        float3 max = new float3(float.MinValue);
        for (int i = 0; i < Active.Length; i++)
        {
            if (Active[i] == 0)
                continue;

            int offset = i * HumanoidTopology.ParticleCount;
            float3 hip = Positions[offset + HumanoidTopology.Hip];
            float3 leftShoulder = Positions[offset + HumanoidTopology.LeftShoulder];
            float3 rightShoulder = Positions[offset + HumanoidTopology.RightShoulder];
            float3 head = Positions[offset + HumanoidTopology.Head];
            float3 leftHand = Positions[offset + HumanoidTopology.LeftHand];
            float3 rightHand = Positions[offset + HumanoidTopology.RightHand];
            float3 leftFoot = Positions[offset + HumanoidTopology.LeftFoot];
            float3 rightFoot = Positions[offset + HumanoidTopology.RightFoot];

            min = math.min(min, math.min(math.min(hip, head), math.min(leftShoulder, rightShoulder)));
            max = math.max(max, math.max(math.max(hip, head), math.max(leftShoulder, rightShoulder)));
            min = math.min(min, math.min(math.min(leftHand, rightHand), math.min(leftFoot, rightFoot)));
            max = math.max(max, math.max(math.max(leftHand, rightHand), math.max(leftFoot, rightFoot)));
        }

        if (min.x <= max.x)
        {
            min -= Margin;
            max += Margin;
        }
        OutMinMax[0] = min;
        OutMinMax[1] = max;
    }
}
