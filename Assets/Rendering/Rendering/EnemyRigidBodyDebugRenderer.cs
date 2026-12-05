using BridgeOfBlood.Data.Enemies;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Debug view of rigid bodies: a sphere per particle and a stretched box per distance constraint, each category drawn
/// with one instanced call. Fixed-length constraints (bones) and range constraints (joint limits) are separate
/// categories. Reads particles and constraints generically, so each new constraint type adds one more category here.
/// Call <see cref="Draw"/> once per frame while enabled.
/// </summary>
public class EnemyRigidBodyDebugRenderer : MonoBehaviour
{
    const int InitialCapacity = 4096;

    static readonly int PropColor = Shader.PropertyToID("_Color");

    [Tooltip("BridgeOfBlood/RigidBodyDebugUnlit material with GPU instancing enabled.")]
    [SerializeField] Material material;
    [SerializeField] float particleRadius = 0.03f;
    [SerializeField] float constraintWidth = 0.015f;
    [SerializeField] Color particleColor = new Color(1f, 0.85f, 0.2f, 1f);
    [Tooltip("Fixed-length distance constraints (bones).")]
    [SerializeField] Color distanceConstraintColor = new Color(0.3f, 0.8f, 1f, 1f);
    [Tooltip("Distance constraints with a min/max range (joint limits).")]
    [SerializeField] Color rangeConstraintColor = new Color(1f, 0.35f, 0.6f, 1f);
    [SerializeField] bool drawParticles = true;
    [SerializeField] bool drawDistanceConstraints = true;
    [SerializeField] bool drawRangeConstraints = true;

    Mesh _sphere;
    Mesh _cube;
    NativeList<Matrix4x4> _particleMatrices;
    NativeList<Matrix4x4> _distanceConstraintMatrices;
    NativeList<Matrix4x4> _rangeConstraintMatrices;
    MaterialPropertyBlock _particleProperties;
    MaterialPropertyBlock _distanceConstraintProperties;
    MaterialPropertyBlock _rangeConstraintProperties;

    void OnEnable()
    {
        _sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
        _cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        _particleMatrices = new NativeList<Matrix4x4>(InitialCapacity, Allocator.Persistent);
        _distanceConstraintMatrices = new NativeList<Matrix4x4>(InitialCapacity, Allocator.Persistent);
        _rangeConstraintMatrices = new NativeList<Matrix4x4>(InitialCapacity, Allocator.Persistent);
        _particleProperties = new MaterialPropertyBlock();
        _distanceConstraintProperties = new MaterialPropertyBlock();
        _rangeConstraintProperties = new MaterialPropertyBlock();
    }

    void OnDisable()
    {
        _particleMatrices.Dispose();
        _distanceConstraintMatrices.Dispose();
        _rangeConstraintMatrices.Dispose();
    }

    public void Draw(NativeArray<float3> positions, NativeArray<byte> active, NativeArray<DistanceConstraint> constraints)
    {
        new BuildRigidBodyDebugInstancesJob
        {
            Positions = positions,
            Active = active,
            Constraints = constraints,
            ParticleDiameter = particleRadius * 2f,
            ConstraintWidth = constraintWidth,
            BuildParticles = drawParticles,
            BuildDistanceConstraints = drawDistanceConstraints,
            BuildRangeConstraints = drawRangeConstraints,
            OutParticleMatrices = _particleMatrices,
            OutDistanceConstraintMatrices = _distanceConstraintMatrices,
            OutRangeConstraintMatrices = _rangeConstraintMatrices
        }.Run();

        DrawInstances(_sphere, _particleMatrices, _particleProperties, particleColor);
        DrawInstances(_cube, _distanceConstraintMatrices, _distanceConstraintProperties, distanceConstraintColor);
        DrawInstances(_cube, _rangeConstraintMatrices, _rangeConstraintProperties, rangeConstraintColor);
    }

    // Draws are queued until the camera renders, so each category keeps its own block for its color.
    void DrawInstances(Mesh mesh, NativeList<Matrix4x4> matrices, MaterialPropertyBlock properties, Color color)
    {
        if (matrices.Length == 0)
            return;

        properties.SetColor(PropColor, color);
        RenderParams renderParams = new RenderParams(material)
        {
            layer = gameObject.layer,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            lightProbeUsage = LightProbeUsage.Off,
            reflectionProbeUsage = ReflectionProbeUsage.Off,
            motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
            matProps = properties
        };
        Graphics.RenderMeshInstanced(renderParams, mesh, 0, matrices.AsArray(), matrices.Length);
    }
}

/// <summary>
/// Appends one matrix per particle (unit sphere scaled to the diameter) and one per distance constraint (unit cube
/// stretched along the segment) for every body, splitting constraints into fixed-length and range lists. Disabled
/// categories are left empty.
/// </summary>
[BurstCompile]
public struct BuildRigidBodyDebugInstancesJob : IJob
{
    [ReadOnly] public NativeArray<float3> Positions;
    [ReadOnly] public NativeArray<byte> Active;
    [ReadOnly] public NativeArray<DistanceConstraint> Constraints;
    public float ParticleDiameter;
    public float ConstraintWidth;
    public bool BuildParticles;
    public bool BuildDistanceConstraints;
    public bool BuildRangeConstraints;
    public NativeList<Matrix4x4> OutParticleMatrices;
    public NativeList<Matrix4x4> OutDistanceConstraintMatrices;
    public NativeList<Matrix4x4> OutRangeConstraintMatrices;

    public void Execute()
    {
        OutParticleMatrices.Clear();
        OutDistanceConstraintMatrices.Clear();
        OutRangeConstraintMatrices.Clear();
        float3 particleScale = new float3(ParticleDiameter);

        for (int b = 0; b < Active.Length; b++)
        {
            if (Active[b] == 0)
                continue;

            int offset = b * HumanoidTopology.ParticleCount;

            if (BuildParticles)
            {
                int end = offset + HumanoidTopology.ParticleCount;
                for (int i = offset; i < end; i++)
                    OutParticleMatrices.Add(float4x4.TRS(Positions[i], quaternion.identity, particleScale));
            }

            for (int i = 0; i < Constraints.Length; i++)
            {
                DistanceConstraint constraint = Constraints[i];
                bool isRange = constraint.IsRange;
                if (isRange ? !BuildRangeConstraints : !BuildDistanceConstraints)
                    continue;

                float4x4 segment = SegmentMatrix(
                    Positions[offset + constraint.particle1],
                    Positions[offset + constraint.particle2]);
                if (isRange)
                    OutRangeConstraintMatrices.Add(segment);
                else
                    OutDistanceConstraintMatrices.Add(segment);
            }
        }
    }

    // Cube local Z runs along the segment; the up hint switches axis when the segment is near vertical.
    float4x4 SegmentMatrix(float3 start, float3 end)
    {
        float3 delta = end - start;
        float length = math.length(delta);
        float3 forward = length > 0f ? delta / length : new float3(0f, 0f, 1f);
        float3 up = math.abs(forward.y) < 0.99f ? new float3(0f, 1f, 0f) : new float3(1f, 0f, 0f);
        return float4x4.TRS((start + end) * 0.5f, quaternion.LookRotation(forward, up), new float3(ConstraintWidth, ConstraintWidth, length));
    }
}
