using System;
using System.Collections.Generic;
using BridgeOfBlood.Data.Spells;
using EZServiceLocation;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Host-facing aim control. One instance is created per loop slot from the
/// <see cref="SpellCastControllerHost"/> catalog, keyed by the spell emitter type.
/// Concrete controllers close <see cref="SpellCastController{TEmitter}"/> for the emitter model they bind.
///
/// The instance is parented to the simulation rect, so local space is simulation space. The marker sits on
/// the instance origin. A completed aim is submitted to <see cref="ISpellCastRequestService"/> and applied
/// on the simulation's next tick.
/// </summary>
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public abstract class SpellCastController : MonoBehaviour, IInputReciever
{
    protected const int RingSegments = 24;
    protected const float MinDirectionSqr = 0.0001f;

    protected enum AimPhase
    {
        TrackingOrigin,
        TrackingDirection
    }

    [SerializeField, Min(0.01f)] float originRadius = 18f;
    [SerializeField, Min(0.01f)] float lineThickness = 6f;
    [SerializeField, Min(0.01f)] float arrowHeadLength = 28f;
    [SerializeField] Color controlColor = new Color(0.95f, 0.82f, 0.45f, 0.95f);

    readonly List<Vector3> _vertices = new List<Vector3>();
    readonly List<int> _triangles = new List<int>();

    AimPhase _phase = AimPhase.TrackingOrigin;
    Vector2 _origin;
    Vector2 _pointer;
    bool _hasPointer;
    bool _presented;
    InputActionMap _focusMap;
    Mesh _mesh;
    Material _material;

    public RuntimeSpell Spell { get; private set; }

    public abstract Type EmitterType { get; }

    public bool IsOnDeck => Spell != null && Spell.IsOnDeck;

    protected AimPhase Phase => _phase;
    protected Vector2 Origin => _origin;
    protected Vector2 Pointer => _pointer;
    protected float OriginRadius => originRadius;
    protected float ArrowHeadLength => arrowHeadLength;

    public virtual void Bind(RuntimeSpell spell)
    {
        Spell = spell;
        ClearPending();
    }

    public virtual void Unbind()
    {
        DetachClick();
        Spell = null;
        _phase = AimPhase.TrackingOrigin;
        _hasPointer = false;
    }

    /// <summary>
    /// Shows this control and lets it track the pointer, or hides it and drops aim state.
    /// </summary>
    public void SetPresented(bool presented)
    {
        if (_presented == presented)
            return;

        _presented = presented;
        if (!presented)
        {
            ClearPending();
            gameObject.SetActive(false);
            return;
        }

        gameObject.SetActive(true);
        if (_phase == AimPhase.TrackingOrigin && TrySamplePointer())
            Place(_pointer);
        RebuildVisual();
    }

    public void ClearPending()
    {
        BeginTrackingOrigin();
    }

    public bool IsHover(in Vector2 position)
    {
        return TryMapPointer(out _);
    }

    public void OnGainedInputFocus(InputActionMap inputMap)
    {
        if (_focusMap != null)
            _focusMap.OnClick -= OnClick;

        _focusMap = inputMap;
        _focusMap.OnClick += OnClick;
    }

    public void OnLostInputFocus(InputActionMap input)
    {
        DetachClick();
        if (_phase == AimPhase.TrackingDirection)
            BeginTrackingOrigin();
    }

    protected virtual void Awake()
    {
        EnsureResources();
    }

    protected virtual void Update()
    {
        if (!_presented)
            return;

        if (!TrySamplePointer())
            return;

        if (_phase == AimPhase.TrackingOrigin)
        {
            Place(_pointer);
            return;
        }

        RebuildVisual();
    }

    protected virtual void OnDestroy()
    {
        DetachClick();
        if (_mesh != null)
            Destroy(_mesh);
        if (_material != null)
            Destroy(_material);
    }

    /// <summary>Click in simulation space while this control is focused.</summary>
    protected abstract void OnCastClick(Vector2 simulationPoint);

    /// <summary>Rebuilds the origin ring and any gesture graphic.</summary>
    protected virtual void RebuildVisual()
    {
        _vertices.Clear();
        _triangles.Clear();
        AddRing(originRadius);
        UploadMesh();
    }

    void OnClick(InputContext context)
    {
        if (!TrySamplePointer())
            return;

        OnCastClick(_pointer);
    }

    protected void Commit(Vector2 direction)
    {
        ServiceLocator.Current.GetService<ISpellCastRequestService>().SubmitCastRequest(new SpellCastRequest
        {
            requested = true,
            origin = new float2(_origin.x, _origin.y),
            direction = new float2(direction.x, direction.y)
        });
        BeginTrackingOrigin();
    }

    protected void BeginTrackingOrigin()
    {
        _phase = AimPhase.TrackingOrigin;
        if (_hasPointer)
            Place(_pointer);
        RebuildVisual();
    }

    protected void BeginTrackingDirection(Vector2 origin)
    {
        _origin = origin;
        Place(_origin);
        _phase = AimPhase.TrackingDirection;
        RebuildVisual();
    }

    protected void SetOrigin(Vector2 origin)
    {
        _origin = origin;
        Place(_origin);
    }

    protected bool TryGetArrow(out Vector2 arrow)
    {
        if (_phase == AimPhase.TrackingDirection)
        {
            arrow = _pointer - _origin;
            return arrow.sqrMagnitude > MinDirectionSqr;
        }

        arrow = default;
        return false;
    }

    bool TrySamplePointer()
    {
        if (!TryMapPointer(out Vector2 local))
            return false;

        _pointer = local;
        _hasPointer = true;
        return true;
    }

    static bool TryMapPointer(out Vector2 local)
    {
        IMapService maps = ServiceLocator.Current.GetService<IMapService>();
        return maps.TryScreenPositionToMapPosition(Map.MapCoordinateSystem.CENTER_LEFT, out local)
            && maps.Map.Contains(Map.MapCoordinateSystem.CENTER_LEFT, local);
    }

    void Place(Vector2 localPoint)
    {
        Vector3 local = transform.localPosition;
        transform.localPosition = new Vector3(localPoint.x, localPoint.y, local.z);
    }

    void DetachClick()
    {
        if (_focusMap == null)
            return;

        _focusMap.OnClick -= OnClick;
        _focusMap = null;
    }

    void EnsureResources()
    {
        if (_mesh == null)
        {
            _mesh = new Mesh { name = "SpellCastControl" };
            _mesh.MarkDynamic();
            GetComponent<MeshFilter>().mesh = _mesh;
        }

        MeshRenderer renderer = GetComponent<MeshRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.sortingOrder = 20;

        if (_material == null)
        {
            _material = new Material(Shader.Find("Sprites/Default"));
            _material.color = controlColor;
            renderer.material = _material;
        }
    }

    protected void AddArrow(Vector2 arrow)
    {
        Vector2 end = arrow;
        AddLine(Vector2.zero, end);

        float head = Mathf.Min(arrowHeadLength, end.magnitude * 0.5f);
        Vector2 normalized = arrow.normalized;
        AddLine(end, end - Rotate(normalized, 30f) * head);
        AddLine(end, end - Rotate(normalized, -30f) * head);
    }

    protected void AddRing(float radius)
    {
        var previous = new Vector2(radius, 0f);
        for (int i = 1; i <= RingSegments; i++)
        {
            float radians = Mathf.PI * 2f * i / RingSegments;
            var current = new Vector2(Mathf.Cos(radians) * radius, Mathf.Sin(radians) * radius);
            AddLine(previous, current);
            previous = current;
        }
    }

    protected void ClearMeshBuffers()
    {
        _vertices.Clear();
        _triangles.Clear();
    }

    protected void AddLine(Vector2 from, Vector2 to)
    {
        Vector2 delta = to - from;
        if (delta.sqrMagnitude < 0.000001f)
            return;

        Vector2 offset = new Vector2(-delta.y, delta.x).normalized * (lineThickness * 0.5f);
        int baseIndex = _vertices.Count;

        _vertices.Add(from - offset);
        _vertices.Add(from + offset);
        _vertices.Add(to + offset);
        _vertices.Add(to - offset);

        _triangles.Add(baseIndex);
        _triangles.Add(baseIndex + 1);
        _triangles.Add(baseIndex + 2);
        _triangles.Add(baseIndex);
        _triangles.Add(baseIndex + 2);
        _triangles.Add(baseIndex + 3);
    }

    protected void UploadMesh()
    {
        EnsureResources();
        _mesh.Clear();
        _mesh.SetVertices(_vertices);
        _mesh.SetTriangles(_triangles, 0);
        _mesh.RecalculateBounds();
    }

    static Vector2 Rotate(Vector2 value, float degrees)
    {
        float radians = degrees * Mathf.Deg2Rad;
        float cos = Mathf.Cos(radians);
        float sin = Mathf.Sin(radians);
        return new Vector2(value.x * cos - value.y * sin, value.x * sin + value.y * cos);
    }

    protected bool IsPresented => _presented;
}

/// <summary>
/// Typed aim control. <typeparamref name="TEmitter"/> is the emitter model this controller binds to.
/// </summary>
public abstract class SpellCastController<TEmitter> : SpellCastController
    where TEmitter : class, ISpellEmitter
{
    public TEmitter Emitter { get; private set; }

    public override Type EmitterType => typeof(TEmitter);

    public override void Bind(RuntimeSpell spell)
    {
        base.Bind(spell);
        if (spell.Definition.attackEntityEmitter is not TEmitter emitter)
        {
            throw new InvalidOperationException(
                $"{GetType().Name} binds {typeof(TEmitter).Name}, but spell '{spell.Definition.name}' uses {spell.Definition.attackEntityEmitter.GetType().Name}.");
        }

        Emitter = emitter;
    }

    public override void Unbind()
    {
        Emitter = null;
        base.Unbind();
    }
}
