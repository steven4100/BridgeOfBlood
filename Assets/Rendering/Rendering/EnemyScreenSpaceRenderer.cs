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
/// Draws each enemy's head and eye, and hands the body's strokes to <see cref="StrokeRenderer"/>. <see cref="Draw"/>
/// converts rigid bodies to world-space <see cref="EnemyVisuals"/> plus two <see cref="Stroke"/>s per body. The shaders
/// project each quad for whichever camera is rendering. Call <see cref="Draw"/> once per frame. Two buffers of each
/// kind alternate so a frame never writes the buffer the GPU is still reading.
/// </summary>
public class EnemyScreenSpaceRenderer : MonoBehaviour
{
    const int InitialCapacity = 1024;
    const int JobBatchSize = 64;
    // World units toward the camera from the stroke plane. Both draws share the transparent queue, so this keeps the
    // head in front of the limbs whichever one the camera sorts first.
    const float HeadDepthBias = -0.001f;
    // Two triangles per enemy, generated from SV_VertexID in EnemyScreenSpace.shader.
    const int VerticesPerEnemy = 6;

    static readonly int PropEnemyVisuals = Shader.PropertyToID("_EnemyVisuals");
    static readonly int PropHeadColor = Shader.PropertyToID("_EnemyHeadColor");
    static readonly int PropInnerHeadColor = Shader.PropertyToID("_EnemyInnerHeadColor");
    static readonly int PropDepthOffset = Shader.PropertyToID("_EnemyDepthOffset");
    static readonly int PropBoundsPadding = Shader.PropertyToID("_EnemyBoundsPadding");

    [Tooltip("BridgeOfBlood/EnemyScreenSpace material.")]
    [SerializeField] Material material;
    [SerializeField] EnemyVisualPreset preset;
    [Tooltip("Draws the quadratic strokes this renderer emits for each body.")]
    [SerializeField] StrokeRenderer strokes;

    IMapService _map;
    MaterialPropertyBlock _properties;
    GraphicsBuffer[] _visualsBuffers;
    readonly StrokeBuffer _strokeBuffer = new StrokeBuffer();
    int _capacity;
    int _bufferIndex;

    void OnEnable()
    {
        _properties = new MaterialPropertyBlock();
        AllocateBuffers(InitialCapacity);
        ServicesRegisteredEvent.SubscribeAndCatchUp(OnServicesRegistered);
    }

    void OnDisable()
    {
        ServicesRegisteredEvent.Unsubscribe(OnServicesRegistered);
        ReleaseBuffers();
        _strokeBuffer.Dispose();
        _map = null;
    }

    void OnServicesRegistered(ref ServicesRegisteredEvent _)
    {
        _map = ServiceLocator.Current.GetService<IMapService>(throwError: false);
    }

    /// <param name="showInnerHead">1 draws the eye for that body; 0 hides the inner circle.</param>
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

        EnemyStrokeConfig stroke = preset.ScaledStroke;
        EnemyVisualConfig visual = preset.ScaledVisual;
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

        int strokeCount = count * BuildEnemyVisualsJob.StrokesPerBody;
        GraphicsBuffer visualsBuffer = _visualsBuffers[_bufferIndex];
        _bufferIndex ^= 1;
        NativeArray<EnemyVisuals> visuals = visualsBuffer.LockBufferForWrite<EnemyVisuals>(0, count);
        NativeArray<Stroke> strokeRows = _strokeBuffer.Write(strokeCount);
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
            OutVisuals = visuals,
            OutStrokes = strokeRows
        }.Schedule(count, JobBatchSize, aim);
        build.Complete();
        innerHeadOffsets.Dispose();
        visualsBuffer.UnlockBufferAfterWrite<EnemyVisuals>(count);
        GraphicsBuffer strokeBuffer = _strokeBuffer.EndWrite(strokeCount);

        EnemyColorConfig colors = preset.colors;
        strokes.Draw(strokeBuffer, strokeCount, new StrokeStyle
        {
            controlPointRadius = stroke.controlPointRadius,
            endRadius = stroke.endRadius,
            edgeMargin = stroke.edgeMargin,
            color = colors.limb
        }, depthOffset);

        _properties.SetBuffer(PropEnemyVisuals, visualsBuffer);
        _properties.SetColor(PropHeadColor, colors.head);
        _properties.SetColor(PropInnerHeadColor, colors.innerHead);
        _properties.SetFloat(PropDepthOffset, depthOffset + HeadDepthBias);
        _properties.SetFloat(PropBoundsPadding, stroke.edgeMargin);

        RenderParams renderParams = new RenderParams(material)
        {
            layer = gameObject.layer,
            worldBounds = StrokeRenderer.AlwaysVisible,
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

        _visualsBuffers[0].Dispose();
        _visualsBuffers[1].Dispose();
        _visualsBuffers = null;
    }
}
