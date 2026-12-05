using BridgeOfBlood.Data.Enemies;
using BridgeOfBlood.Data.Shared;
using EZServiceLocation;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Draws the flat stroke look for every enemy with one procedural draw. <see cref="Draw"/> converts rigid bodies to
/// world-space <see cref="EnemyVisuals"/> and writes them into <c>_EnemyVisuals</c>; the shader projects each enemy for
/// whichever camera is rendering and builds a camera-facing quad around it. Call <see cref="Draw"/> once per frame.
/// Two buffers alternate so a frame never writes the buffer the GPU is still reading.
/// </summary>
public class EnemyScreenSpaceRenderer : MonoBehaviour
{
    const int InitialCapacity = 1024;
    const int JobBatchSize = 64;
    // Two triangles per enemy, generated from SV_VertexID in EnemyScreenSpace.shader.
    const int VerticesPerEnemy = 6;

    static readonly int PropEnemyVisuals = Shader.PropertyToID("_EnemyVisuals");
    static readonly int PropStrokeRadii = Shader.PropertyToID("_EnemyStrokeRadii");
    static readonly int PropLimbColor = Shader.PropertyToID("_EnemyLimbColor");
    static readonly int PropHeadColor = Shader.PropertyToID("_EnemyHeadColor");
    static readonly int PropInnerHeadColor = Shader.PropertyToID("_EnemyInnerHeadColor");
    static readonly int PropDepthOffset = Shader.PropertyToID("_EnemyDepthOffset");
    static readonly int PropBoundsPadding = Shader.PropertyToID("_EnemyBoundsPadding");

    [Tooltip("BridgeOfBlood/EnemyScreenSpace material.")]
    [SerializeField] Material material;
    [SerializeField] EnemyVisualPreset preset;

    IMapService _map;
    MaterialPropertyBlock _properties;
    GraphicsBuffer[] _visualsBuffers;
    NativeArray<float3> _bounds;
    int _capacity;
    int _bufferIndex;

    void OnEnable()
    {
        _properties = new MaterialPropertyBlock();
        _bounds = new NativeArray<float3>(2, Allocator.Persistent);
        AllocateBuffers(InitialCapacity);
        ServicesRegisteredEvent.SubscribeAndCatchUp(OnServicesRegistered);
    }

    void OnDisable()
    {
        ServicesRegisteredEvent.Unsubscribe(OnServicesRegistered);
        ReleaseBuffers();
        _bounds.Dispose();
        _map = null;
    }

    void OnServicesRegistered(ref ServicesRegisteredEvent _)
    {
        _map = ServiceLocator.Current.GetService<IMapService>(throwError: false);
    }

    /// <param name="showInnerHead">1 draws the eye for that body; 0 keeps strokes/head but hides the inner circle (dead bodies).</param>
    /// <param name="depthOffset">
    /// World units added to each enemy's distance from the camera. Negative moves strokes toward the camera, in front of
    /// debug geometry, without shifting them on screen.
    /// </param>
    public void Draw(NativeArray<float3> positions, NativeArray<byte> active, NativeArray<byte> showInnerHead, float depthOffset = 0f)
    {
        int count = active.Length;
        if (count == 0)
            return;

        if (count > _capacity)
        {
            ReleaseBuffers();
            AllocateBuffers(Mathf.NextPowerOfTwo(count));
        }

        EnemyStrokeConfig stroke = preset.stroke;
        EnemyVisualConfig visual = preset.visual;
        float time = Time.time;
        NativeArray<float3> innerHeadOffsets = new NativeArray<float3>(count, Allocator.TempJob);
        JobHandle aim = default;
        if (visual.innerHeadLookMaxOffset > 0f && TryGetMouseLookTarget(out float3 lookTarget))
        {
            aim = new AimEnemyInnerHeadsJob
            {
                Positions = positions,
                Active = active,
                ShowInnerHead = showInnerHead,
                LookTarget = lookTarget,
                MaxOffset = visual.innerHeadLookMaxOffset,
                MinDistance = visual.innerHeadLookMinDistance,
                OutOffsets = innerHeadOffsets
            }.Schedule(count, JobBatchSize);
        }

        GraphicsBuffer visualsBuffer = _visualsBuffers[_bufferIndex];
        _bufferIndex ^= 1;
        NativeArray<EnemyVisuals> visuals = visualsBuffer.LockBufferForWrite<EnemyVisuals>(0, count);
        JobHandle build = new BuildEnemyVisualsJob
        {
            Positions = positions,
            Active = active,
            ShowInnerHead = showInnerHead,
            InnerHeadOffsets = innerHeadOffsets,
            HeadRadius = visual.headRadius,
            InnerHeadRadiusFraction = visual.innerHeadRadius,
            ControlPointOffset = stroke.controlPointOffset,
            HeadBobAmplitude = visual.headBobAmplitude,
            HeadBobFrequency = visual.headBobFrequency,
            Time = time,
            OutVisuals = visuals
        }.Schedule(count, JobBatchSize, aim);
        JobHandle bounds = new EnemyVisualsBoundsJob
        {
            Positions = positions,
            Active = active,
            Margin = math.max(visual.headRadius + visual.headBobAmplitude, math.length((float2)stroke.controlPointOffset)),
            OutMinMax = _bounds
        }.Schedule();
        JobHandle.CombineDependencies(build, bounds).Complete();
        innerHeadOffsets.Dispose();
        visualsBuffer.UnlockBufferAfterWrite<EnemyVisuals>(count);

        Vector3 min = _bounds[0];
        Vector3 max = _bounds[1];
        // An inverted box means every row was invisible.
        if (min.x > max.x)
            return;

        float padding = Mathf.Max(stroke.controlPointRadius, stroke.endRadius) + stroke.edgeMargin;
        EnemyColorConfig colors = preset.colors;
        _properties.SetBuffer(PropEnemyVisuals, visualsBuffer);
        _properties.SetVector(PropStrokeRadii, new Vector4(stroke.controlPointRadius, stroke.endRadius, 0f, 0f));
        _properties.SetColor(PropLimbColor, colors.limb);
        _properties.SetColor(PropHeadColor, colors.head);
        _properties.SetColor(PropInnerHeadColor, colors.innerHead);
        _properties.SetFloat(PropDepthOffset, depthOffset);
        _properties.SetFloat(PropBoundsPadding, padding);

        Bounds worldBounds = new Bounds((min + max) * 0.5f, max - min);
        worldBounds.Expand(2f * (padding + Mathf.Abs(depthOffset)));

        RenderParams renderParams = new RenderParams(material)
        {
            layer = gameObject.layer,
            worldBounds = worldBounds,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            lightProbeUsage = LightProbeUsage.Off,
            reflectionProbeUsage = ReflectionProbeUsage.Off,
            motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
            matProps = _properties
        };
        Graphics.RenderPrimitives(renderParams, MeshTopology.Triangles, VerticesPerEnemy, count);
    }

    bool TryGetMouseLookTarget(out float3 lookTarget)
    {
        lookTarget = default;
        if (_map == null || !_map.HasPlayfieldTransform)
            return false;
        if (!_map.TryScreenPositionToMapPosition(Map.MapCoordinateSystem.CENTER_LEFT, out Vector2 mapPosition))
            return false;

        lookTarget = _map.LocalToWorld.MultiplyPoint3x4(new Vector3(mapPosition.x, mapPosition.y, 0f));
        return true;
    }

    void AllocateBuffers(int capacity)
    {
        _capacity = capacity;
        _bufferIndex = 0;
        int stride = UnsafeUtility.SizeOf<EnemyVisuals>();
        const GraphicsBuffer.UsageFlags usage = GraphicsBuffer.UsageFlags.LockBufferForWrite;
        _visualsBuffers = new GraphicsBuffer[2];
        _visualsBuffers[0] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, usage, capacity, stride);
        _visualsBuffers[1] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, usage, capacity, stride);
    }

    void ReleaseBuffers()
    {
        if (_visualsBuffers == null)
            return;

        for (int i = 0; i < _visualsBuffers.Length; i++)
            _visualsBuffers[i].Dispose();
        _visualsBuffers = null;
    }
}
