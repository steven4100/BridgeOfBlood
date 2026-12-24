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
    static readonly Rect PanelRect = new Rect(10f, 10f, 280f, 250f);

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

    MapService _map;
    Rect _playfield;
    float _holdTimer;

    void Awake()
    {
        Vector2 size = gameConfig.simulationSize;
        _playfield = gameConfig.ResolvePlayfield();
        _map = new MapService(new Map(size.x, size.y), renderCamera);
        ServiceLocator.Current.RegisterInstance<IMapService>(_map);
        simulationRect.SyncFrom(_playfield);
    }

    void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.rKey.wasPressedThisFrame)
            ClearBlood();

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

    [ContextMenu("Clear Blood")]
    void ClearBlood()
    {
        hitBurst.ClearParticles();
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
