using EZServiceLocation;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Isolated harness for playfield channel generation and flow-field evaluation.
/// Changing a parameter rebuilds the field; overlays draw on the simulation rect.
/// </summary>
[DefaultExecutionOrder(-110)]
public sealed class BloodFlowFieldTestBed : MonoBehaviour
{
    static readonly Rect PanelRect = new Rect(10f, 10f, 340f, 700f);

    [SerializeField] SimulationRectRenderer simulationRect;
    [Tooltip("Camera for map pointer rays (registered on IMapService).")]
    [SerializeField] Camera renderCamera;

    [Header("Playfield")]
    [Tooltip("Width and height in simulation units.")]
    [SerializeField] Vector2 playfieldSize = new Vector2(1600f, 800f);

    [Header("Channel generation")]
    [SerializeField] float density = 1.5f;
    [SerializeField] Vector2 flowDirection = new Vector2(1f, 0f);
    [SerializeField] float directionVarianceDegrees = 18f;
    [SerializeField] float curvature = 0.012f;
    [SerializeField] float noiseFrequency = 0.008f;
    [SerializeField] int seed = 1;

    [Header("Flow field")]
    [SerializeField] float attractionStrength = 80f;
    [SerializeField] AnimationCurve attractionFalloff = new AnimationCurve(
        new Keyframe(0f, 0f, 0f, 3f),
        new Keyframe(0.35f, 1f),
        new Keyframe(1f, 0f, -3f, 0f));
    [SerializeField] float longitudinalStrength = 120f;
    [SerializeField] AnimationCurve longitudinalFalloff = new AnimationCurve(
        new Keyframe(0f, 1f, 0f, -1f),
        new Keyframe(1f, 0f, -1f, 0f));
    [SerializeField] float influenceRadius = 80f;
    [SerializeField] float channelWidth = 40f;
    [SerializeField] Vector2Int resolution = new Vector2Int(256, 128);

    [Header("Debug")]
    [SerializeField] bool drawCenterlines = true;
    [SerializeField] bool drawInfluence = true;
    [SerializeField] bool drawVectors = true;
    [SerializeField] bool drawFalseColor;
    [SerializeField] Vector2Int vectorGrid = new Vector2Int(24, 12);
    [SerializeField] float vectorScale = 0.35f;
    [SerializeField] [Range(0f, 1f)] float overlayOpacity = 0.8f;

    BloodFlowField _field;
    BloodFlowFieldDebugDraw _debug;
    MapService _map;
    Rect _playfield;
    int _lastHash = int.MinValue;
    float2 _hoverFlow;
    bool _hasHover;

    void Awake()
    {
        _playfield = new Rect(0f, -playfieldSize.y * 0.5f, playfieldSize.x, playfieldSize.y);
        _map = new MapService(new Map(playfieldSize.x, playfieldSize.y), renderCamera);
        ServiceLocator.Current.RegisterInstance<IMapService>(_map);
        simulationRect.SyncFrom(_playfield);
        _field = new BloodFlowField(new NoiseDirectedChannelGenerator());
        _debug = new BloodFlowFieldDebugDraw();
    }

    void OnDestroy()
    {
        _field?.Dispose();
        _debug?.Dispose();
    }

    void Update()
    {
        SyncPlayfield();
        int hash = ComputeHash();
        if (hash != _lastHash)
        {
            _field.Rebuild(_playfield, BuildGeneration(), BuildField(), attractionFalloff, longitudinalFalloff);
            simulationRect.SetFlowFieldOverlay(_field.Texture, _field.Evaluator.MaxMagnitude, overlayOpacity);
            _lastHash = hash;
        }

        Mouse mouse = Mouse.current;
        _hasHover = false;
        if (mouse != null && !IsOverPanel(mouse.position.ReadValue())
            && _map.TryScreenPositionToMapPosition(Map.MapCoordinateSystem.CENTER_LEFT, out Vector2 hover))
        {
            _hoverFlow = _field.Evaluator.SampleBilinear(hover);
            _hasHover = true;
        }
    }

    void LateUpdate()
    {
        simulationRect.SetFlowFieldOverlay(_field.Texture, _field.Evaluator.MaxMagnitude, overlayOpacity);
        _debug.Draw(
            _field,
            _playfield,
            influenceRadius,
            channelWidth,
            overlayOpacity,
            vectorGrid,
            vectorScale,
            drawFalseColor,
            drawInfluence,
            drawCenterlines,
            drawVectors,
            simulationRect.transform.localToWorldMatrix,
            renderCamera);
    }

    void SyncPlayfield()
    {
        playfieldSize.x = math.max(1f, playfieldSize.x);
        playfieldSize.y = math.max(1f, playfieldSize.y);
        if (math.abs(_playfield.width - playfieldSize.x) < 1e-4f
            && math.abs(_playfield.height - playfieldSize.y) < 1e-4f)
            return;

        _map.Map.width = playfieldSize.x;
        _map.Map.height = playfieldSize.y;
        _playfield = new Rect(0f, -playfieldSize.y * 0.5f, playfieldSize.x, playfieldSize.y);
        simulationRect.SyncFrom(_playfield);
    }

    ChannelGenerationParams BuildGeneration() => new ChannelGenerationParams
    {
        density = density,
        flowDirection = flowDirection,
        directionVarianceDegrees = directionVarianceDegrees,
        curvature = curvature,
        noiseFrequency = noiseFrequency,
        seed = (uint)math.max(0, seed)
    };

    FlowFieldParams BuildField() => new FlowFieldParams
    {
        attractionStrength = attractionStrength,
        longitudinalStrength = longitudinalStrength,
        influenceRadius = influenceRadius,
        channelWidth = channelWidth,
        resolution = resolution
    };

    int ComputeHash()
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + playfieldSize.GetHashCode();
            hash = hash * 31 + density.GetHashCode();
            hash = hash * 31 + flowDirection.GetHashCode();
            hash = hash * 31 + directionVarianceDegrees.GetHashCode();
            hash = hash * 31 + curvature.GetHashCode();
            hash = hash * 31 + noiseFrequency.GetHashCode();
            hash = hash * 31 + seed;
            hash = hash * 31 + attractionStrength.GetHashCode();
            hash = hash * 31 + longitudinalStrength.GetHashCode();
            hash = hash * 31 + influenceRadius.GetHashCode();
            hash = hash * 31 + channelWidth.GetHashCode();
            hash = hash * 31 + resolution.GetHashCode();
            hash = hash * 31 + HashCurve(attractionFalloff);
            hash = hash * 31 + HashCurve(longitudinalFalloff);
            return hash;
        }
    }

    static int HashCurve(AnimationCurve curve)
    {
        int hash = 17;
        Keyframe[] keys = curve.keys;
        for (int i = 0; i < keys.Length; i++)
        {
            hash = hash * 31 + keys[i].time.GetHashCode();
            hash = hash * 31 + keys[i].value.GetHashCode();
            hash = hash * 31 + keys[i].inTangent.GetHashCode();
            hash = hash * 31 + keys[i].outTangent.GetHashCode();
        }
        return hash;
    }

    static bool IsOverPanel(Vector2 screenPosition) =>
        PanelRect.Contains(new Vector2(screenPosition.x, Screen.height - screenPosition.y));

    void OnGUI()
    {
        GUILayout.BeginArea(PanelRect, GUI.skin.box);
        GUILayout.Label("Blood flow field");
        GUILayout.Label($"Channels {_field.Channels.ChannelCount}    max |v| {_field.Evaluator.MaxMagnitude:0.0}");
        if (_hasHover)
            GUILayout.Label($"Hover flow {_hoverFlow.x:0.0}, {_hoverFlow.y:0.0}");
        else
            GUILayout.Label("Hover the playfield to sample");

        GUILayout.Space(6f);
        GUILayout.Label("Channels");
        LabelSlider("Density", ref density, 0f, 6f);
        GUILayout.Label($"Flow dir {flowDirection.x:0.00}, {flowDirection.y:0.00}");
        flowDirection.x = GUILayout.HorizontalSlider(flowDirection.x, -1f, 1f);
        flowDirection.y = GUILayout.HorizontalSlider(flowDirection.y, -1f, 1f);
        LabelSlider("Dir variance deg", ref directionVarianceDegrees, 0f, 90f);
        LabelSlider("Curvature", ref curvature, 0f, 0.08f);
        LabelSlider("Noise freq", ref noiseFrequency, 0f, 0.04f);
        GUILayout.Label($"Seed {seed}");
        seed = (int)GUILayout.HorizontalSlider(seed, 0f, 64f);
        if (GUILayout.Button("New seed"))
            seed++;

        GUILayout.Space(6f);
        GUILayout.Label("Flow field");
        LabelSlider("Attraction", ref attractionStrength, 0f, 300f);
        LabelSlider("Longitudinal", ref longitudinalStrength, 0f, 300f);
        LabelSlider("Influence radius", ref influenceRadius, 0f, 250f);
        LabelSlider("Channel width", ref channelWidth, 0f, 200f);
        GUILayout.Label($"Resolution {resolution.x} x {resolution.y}");
        resolution.x = Mathf.RoundToInt(GUILayout.HorizontalSlider(resolution.x, 32f, 512f));
        resolution.y = Mathf.RoundToInt(GUILayout.HorizontalSlider(resolution.y, 16f, 256f));
        GUILayout.Label("Falloff curves: Inspector");

        GUILayout.Space(6f);
        GUILayout.Label("Debug");
        drawCenterlines = GUILayout.Toggle(drawCenterlines, "Centerlines");
        drawInfluence = GUILayout.Toggle(drawInfluence, "Influence");
        drawVectors = GUILayout.Toggle(drawVectors, "Vectors");
        drawFalseColor = GUILayout.Toggle(drawFalseColor, "False color");
        GUILayout.Label($"Vector grid {vectorGrid.x} x {vectorGrid.y}");
        vectorGrid.x = Mathf.RoundToInt(GUILayout.HorizontalSlider(vectorGrid.x, 4f, 48f));
        vectorGrid.y = Mathf.RoundToInt(GUILayout.HorizontalSlider(vectorGrid.y, 4f, 32f));
        LabelSlider("Vector scale", ref vectorScale, 0.05f, 1.5f);
        LabelSlider("Overlay opacity", ref overlayOpacity, 0f, 1f);
        GUILayout.Label($"Playfield {playfieldSize.x:0} x {playfieldSize.y:0}");
        playfieldSize.x = GUILayout.HorizontalSlider(playfieldSize.x, 200f, 2400f);
        playfieldSize.y = GUILayout.HorizontalSlider(playfieldSize.y, 200f, 1600f);
        GUILayout.EndArea();
    }

    static void LabelSlider(string label, ref float value, float min, float max)
    {
        GUILayout.Label($"{label} {value:0.###}");
        value = GUILayout.HorizontalSlider(value, min, max);
    }
}
