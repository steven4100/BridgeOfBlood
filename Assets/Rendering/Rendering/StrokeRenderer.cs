using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Draws camera-facing quadratic strokes from a <see cref="Stroke"/> buffer. The caller fills the buffer (enemies do
/// this in <see cref="BuildEnemyVisualsJob"/>) and hands it to <see cref="Draw"/>. One procedural draw, six vertices
/// per stroke. The caller keeps the buffer alive until the GPU has finished reading it; <see cref="StrokeBuffer"/> swaps
/// two buffers so a frame never writes the one still in flight.
/// </summary>
[ExecuteAlways]
public class StrokeRenderer : MonoBehaviour
{
    // Two triangles per stroke, generated from SV_VertexID in Stroke.shader.
    const int VerticesPerStroke = 6;
    // RenderPrimitives frustum-culls on worldBounds. Strokes are always drawn, so the box is never the thing that drops them.
    public static readonly Bounds AlwaysVisible = new Bounds(Vector3.zero, new Vector3(1e6f, 1e6f, 1e6f));

    static readonly int PropStrokes = Shader.PropertyToID("_Strokes");
    static readonly int PropStrokeRadii = Shader.PropertyToID("_StrokeRadii");
    static readonly int PropStrokeColor = Shader.PropertyToID("_StrokeColor");
    static readonly int PropDepthOffset = Shader.PropertyToID("_StrokeDepthOffset");
    static readonly int PropBoundsPadding = Shader.PropertyToID("_StrokeBoundsPadding");
    static readonly int PropEdgeNoiseStrength = Shader.PropertyToID("_EdgeNoiseStrength");

    [Tooltip("BridgeOfBlood/Stroke material.")]
    [SerializeField] Material material;

    MaterialPropertyBlock _properties;

    void OnEnable()
    {
        _properties = new MaterialPropertyBlock();
    }

    /// <summary>
    /// Draws <paramref name="count"/> strokes from <paramref name="strokes"/>. <paramref name="style"/> is uniform for
    /// the batch.
    /// </summary>
    /// <param name="camera">Draws only for this camera (e.g. an editor preview). Null draws for every camera.</param>
    /// <param name="layer">Render layer; negative uses this GameObject's layer.</param>
    public void Draw(
        GraphicsBuffer strokes,
        int count,
        StrokeStyle style,
        float depthOffset,
        Camera camera = null,
        int layer = -1)
    {
        if (count == 0)
            return;

        // Edge noise can widen the stroke by up to _EdgeNoiseStrength of its radius.
        float maxRadius = Mathf.Max(style.controlPointRadius, style.endRadius) * (1f + material.GetFloat(PropEdgeNoiseStrength));
        float padding = maxRadius + style.edgeMargin;
        _properties.SetBuffer(PropStrokes, strokes);
        _properties.SetVector(PropStrokeRadii, new Vector4(style.controlPointRadius, style.endRadius, 0f, 0f));
        _properties.SetColor(PropStrokeColor, style.color);
        _properties.SetFloat(PropDepthOffset, depthOffset);
        _properties.SetFloat(PropBoundsPadding, padding);

        RenderParams renderParams = new RenderParams(material)
        {
            layer = layer < 0 ? gameObject.layer : layer,
            camera = camera,
            worldBounds = AlwaysVisible,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            lightProbeUsage = LightProbeUsage.Off,
            reflectionProbeUsage = ReflectionProbeUsage.Off,
            motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
            matProps = _properties
        };
        Graphics.RenderPrimitives(renderParams, MeshTopology.Triangles, VerticesPerStroke, count);
    }
}
