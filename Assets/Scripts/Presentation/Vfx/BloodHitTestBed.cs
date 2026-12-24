using BridgeOfBlood.Data.Shared;
using EZServiceLocation;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Blood presentation harness. Uses the lab playfield, camera, and <see cref="HitBurstVfxController"/>
/// so burst scale matches a round. A left click maps the pointer onto the playfield and spawns a mock hit
/// at that point; no enemies, damage, or combat simulation run.
/// </summary>
[DefaultExecutionOrder(-110)]
public sealed class BloodHitTestBed : MonoBehaviour
{
    static readonly Rect PanelRect = new Rect(10f, 10f, 280f, 460f);

    [SerializeField] SimulationRectRenderer simulationRect;
    [Tooltip("Camera for map pointer rays (registered on IMapService).")]
    [SerializeField] Camera renderCamera;
    [Tooltip("Lab config whose simulationSize is the playfield. Scale stays matched to LabScene.")]
    [SerializeField] GameConfig gameConfig;
    [SerializeField] HitBurstVfxController hitBurst;

    [Header("Mock hit")]
    [Tooltip("Damage written onto the mock hit. Burst copy count is particlesAtFullHealth * damage / maxHealth.")]
    [SerializeField] float damageDealt = 25f;
    [Tooltip("Mock enemy max health. Lab basic enemies use 100.")]
    [SerializeField] float maxHealth = 100f;
    [Tooltip("When held, spawn another mock hit this often. 0 fires only on press.")]
    [SerializeField] float holdRepeatSeconds = 0.08f;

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

    [Header("Flow field debug")]
    [SerializeField] bool drawCenterlines = true;
    [SerializeField] bool drawInfluence;
    [SerializeField] bool drawVectors;
    [SerializeField] bool drawFalseColor;
    [SerializeField] Vector2Int vectorGrid = new Vector2Int(24, 12);
    [SerializeField] float vectorScale = 0.35f;
    [SerializeField] [Range(0f, 1f)] float overlayOpacity = 0.8f;

    MapService _map;
    Rect _playfield;
    float _holdTimer;
    BloodFlowField _field;
    BloodFlowFieldDebugDraw _debug;
    int _lastHash = int.MinValue;

    void Awake()
    {
        Vector2 size = gameConfig.simulationSize;
        _playfield = gameConfig.ResolvePlayfield();
        _map = new MapService(new Map(size.x, size.y), renderCamera);
        ServiceLocator.Current.RegisterInstance<IMapService>(_map);
        simulationRect.SyncFrom(_playfield);
        hitBurst.SetSimRectDimensions(_playfield);
        _field = new BloodFlowField(new NoiseDirectedChannelGenerator());
        _debug = new BloodFlowFieldDebugDraw();
    }

    void OnDestroy()
    {
        _field.Dispose();
        _debug.Dispose();
    }

    void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.rKey.wasPressedThisFrame)
            ClearBlood();

        int hash = ComputeHash();
        if (hash != _lastHash)
        {
            _field.Rebuild(_playfield, BuildGeneration(), BuildField(), attractionFalloff, longitudinalFalloff);
            hitBurst.SetFlowField(_field.Texture);
            simulationRect.SetFlowFieldOverlay(_field.Texture, _field.Evaluator.MaxMagnitude, overlayOpacity);
            _lastHash = hash;
        }

        Mouse mouse = Mouse.current;
        if (mouse == null || !_map.HasPlayfieldTransform)
            return;

        Vector2 screen = mouse.position.ReadValue();
        if (IsOverPanel(screen))
            return;

        bool pressed = mouse.leftButton.wasPressedThisFrame;
        bool held = mouse.leftButton.isPressed;
        if (!pressed && !(held && holdRepeatSeconds > 0f))
        {
            _holdTimer = 0f;
            return;
        }

        if (pressed)
            _holdTimer = 0f;
        else
        {
            _holdTimer -= Time.deltaTime;
            if (_holdTimer > 0f)
                return;
        }

        if (!_map.TryScreenPositionToMapPosition(Map.MapCoordinateSystem.CENTER_LEFT, out Vector2 click))
            return;
        if (!_playfield.Contains(click))
            return;

        hitBurst.SpawnMockHit(new float2(click.x, click.y), damageDealt, maxHealth);
        _holdTimer = holdRepeatSeconds;
    }

    void LateUpdate()
    {
        simulationRect.SetFlowFieldOverlay(_field.Texture, _field.Evaluator.MaxMagnitude, overlayOpacity);

        if (!drawCenterlines && !drawInfluence && !drawVectors && !drawFalseColor)
            return;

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

    [ContextMenu("Clear Blood")]
    void ClearBlood()
    {
        hitBurst.ClearParticles();
        hitBurst.SetFlowField(_field.Texture);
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
            hash = hash * 31 + _playfield.GetHashCode();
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
        GUILayout.Label("LMB: mock hit    R: clear blood");
        GUILayout.Label($"Playfield {_playfield.width:0} x {_playfield.height:0}");
        GUILayout.Label($"Damage {damageDealt:0.#}");
        damageDealt = GUILayout.HorizontalSlider(damageDealt, 0f, maxHealth);
        GUILayout.Label($"Max health {maxHealth:0.#}");
        maxHealth = GUILayout.HorizontalSlider(maxHealth, 1f, 400f);
        GUILayout.Label($"Hold repeat {holdRepeatSeconds:0.00}s");
        holdRepeatSeconds = GUILayout.HorizontalSlider(holdRepeatSeconds, 0f, 0.4f);
        if (GUILayout.Button("Clear Blood"))
            ClearBlood();

        GUILayout.Space(6f);
        GUILayout.Label($"Flow field  channels {_field.Channels.ChannelCount}");
        GUILayout.Label($"Channel width {channelWidth:0.#}");
        channelWidth = GUILayout.HorizontalSlider(channelWidth, 0f, 200f);
        GUILayout.Label($"Seed {seed}");
        seed = (int)GUILayout.HorizontalSlider(seed, 0f, 64f);
        if (GUILayout.Button("New seed"))
            seed++;
        drawCenterlines = GUILayout.Toggle(drawCenterlines, "Centerlines");
        drawInfluence = GUILayout.Toggle(drawInfluence, "Influence");
        drawVectors = GUILayout.Toggle(drawVectors, "Vectors");
        drawFalseColor = GUILayout.Toggle(drawFalseColor, "False color");
        GUILayout.EndArea();
    }

    void OnDrawGizmos()
    {
        if (_map == null || !_map.HasPlayfieldTransform)
            return;
        if (!_map.TryScreenPositionToMapPosition(Map.MapCoordinateSystem.CENTER_LEFT, out Vector2 hover))
            return;

        Gizmos.color = Color.red;
        Vector3 world = _map.LocalToWorld.MultiplyPoint3x4(new Vector3(hover.x, hover.y, 0f));
        Gizmos.DrawWireSphere(world, 8f);
    }
}
