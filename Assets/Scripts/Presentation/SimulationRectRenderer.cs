using BridgeOfBlood.Data.Shared;
using EZServiceLocation;
using UnityEngine;

/// <summary>
/// Syncs the in-game SimulationRect <see cref="RectTransform"/> from simulation playfield data
/// so <c>zone.rect</c> matches the playfield (entity local positions line up with sim space).
/// Draws that same rectangle as a runtime quad mesh in local space.
/// Listens for <see cref="RoundEnterEvent"/> — no scene-manager wiring required.
/// Early execution so subscription is live before lab/session bootstrap raises the event.
/// </summary>
[DefaultExecutionOrder(-200)]
[RequireComponent(typeof(RectTransform))]
public class SimulationRectRenderer : MonoBehaviour
{
	[SerializeField] Color color = new Color(0.15f, 0.02f, 0.025f, 1f);

	RectTransform _rect;
	Mesh _mesh;
    [SerializeField] Material _material;
	MeshRenderer _renderer;
	Material _flowDebugMaterial;
	readonly Vector3[] _vertices = new Vector3[4];

	void Awake()
	{
		_rect = (RectTransform)transform;
		CreateMesh();
	}

	void OnDestroy()
	{
		if (_mesh != null)
			Destroy(_mesh);
		if (_flowDebugMaterial != null)
			Destroy(_flowDebugMaterial);
	}

	void OnEnable()
	{
		SharedGameEventBus.Bus.SubscribeTo<RoundEnterEvent>(OnRoundEnter);
	}

	void OnDisable()
	{
		SharedGameEventBus.Bus.UnsubscribeFrom<RoundEnterEvent>(OnRoundEnter);
	}

	void OnRoundEnter(ref RoundEnterEvent @event)
	{
		SyncFrom(@event.playfield);
	}

	/// <summary>
	/// Makes this zone's local rect identical to <paramref name="playfield"/>
	/// (x: 0..width, y: ±height/2). Pivot matches that space; anchoredPosition puts
	/// <see cref="Rect.center"/> on the parent anchor so a left pivot does not shift the visual.
	/// The quad mesh uses those same local corners.
	/// </summary>
	public void SyncFrom(Rect playfield)
	{
		if (_rect == null)
			_rect = (RectTransform)transform;

		float w = playfield.width;
		float h = playfield.height;
		Vector2 pivot = new Vector2(
			w > 0f ? -playfield.xMin / w : 0.5f,
			h > 0f ? -playfield.yMin / h : 0.5f);

		// Size must be driven by sim data, not parent stretch layout.
		_rect.anchorMin = new Vector2(0.5f, 0.5f);
		_rect.anchorMax = new Vector2(0.5f, 0.5f);
		_rect.pivot = pivot;
		_rect.sizeDelta = new Vector2(w, h);
		// Pivot is at local (0,0); offset so playfield.center sits on the parent center anchor.
		_rect.anchoredPosition = -playfield.center;

		ApplyMesh(playfield);
		PublishPlayfieldTransform();
	}

	void CreateMesh()
	{
		if (_mesh != null)
			return;

		_mesh = new Mesh { name = "SimulationRect" };
		_mesh.vertices = _vertices;
		_mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
		_mesh.uv = new[]
		{
			new Vector2(0f, 0f),
			new Vector2(1f, 0f),
			new Vector2(0f, 1f),
			new Vector2(1f, 1f)
		};

		_material = _material ?? new Material(Shader.Find("Sprites/Default"));
		_material.color = color;

		MeshFilter filter = gameObject.AddComponent<MeshFilter>();
		filter.sharedMesh = _mesh;
		_renderer = gameObject.AddComponent<MeshRenderer>();
		_renderer.sharedMaterial = _material;
		_renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
		_renderer.receiveShadows = false;
	}

	/// <summary>
	/// Draws the playfield flow texture on this rect using the same mesh UVs as the terrain,
	/// so channel overlays can be compared against the field.
	/// </summary>
	public void SetFlowFieldOverlay(Texture texture, float maxMagnitude, float opacity)
	{
		if (_renderer == null)
			CreateMesh();

		if (_flowDebugMaterial == null)
		{
			_flowDebugMaterial = new Material(Shader.Find("BridgeOfBlood/BloodFlowFieldDebug"))
			{
				name = "SimulationRectFlowField",
				hideFlags = HideFlags.HideAndDontSave
			};
		}

		_flowDebugMaterial.SetTexture("_FlowField", texture);
		_flowDebugMaterial.SetColor("_BaseColor", color);
		_flowDebugMaterial.SetFloat("_MaxMagnitude", Mathf.Max(maxMagnitude, 1e-5f));
		_flowDebugMaterial.SetFloat("_Opacity", opacity);
		_renderer.sharedMaterial = _flowDebugMaterial;
	}

	void ApplyMesh(Rect playfield)
	{
		if (_mesh == null)
			CreateMesh();

		_vertices[0] = new Vector3(playfield.xMin, playfield.yMin, 0f);
		_vertices[1] = new Vector3(playfield.xMax, playfield.yMin, 0f);
		_vertices[2] = new Vector3(playfield.xMin, playfield.yMax, 0f);
		_vertices[3] = new Vector3(playfield.xMax, playfield.yMax, 0f);
		_mesh.vertices = _vertices;
		_mesh.RecalculateBounds();
		_material.color = color;
		if (_flowDebugMaterial != null)
			_flowDebugMaterial.SetColor("_BaseColor", color);
	}

	void Update()
	{
		PublishPlayfieldTransform();
	}

	void LateUpdate()
	{
		PublishPlayfieldTransform();
	}

	void PublishPlayfieldTransform()
	{
		IMapService mapService = ServiceLocator.Current.GetService<IMapService>(throwError: false);
		if (mapService == null)
			return;

		if (_rect == null)
			_rect = (RectTransform)transform;

		mapService.SetPlayfieldTransform(_rect.localToWorldMatrix, _rect.forward);
	}
}
