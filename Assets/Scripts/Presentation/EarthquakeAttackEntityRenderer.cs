using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Shockwave view for the earthquake attack. One torus per impact: the ring starts at the
/// spawn point and its major radius grows out to that spawn's resolved AoE.
///
/// Earthquake expires the frame it is spawned, so the ring is started from
/// <see cref="PresentExpiredSpawn"/> and keeps playing after the sim pulse is gone.
/// A shockwave that is still alive is tracked with the usual slots and finishes the same way
/// if it dies mid-expansion. Tube thickness stays constant while the ring opens.
/// </summary>
public sealed class EarthquakeAttackEntityRenderer : AttackEntityRenderer
{
	[Tooltip("Thickness of the ring. Stays constant while the shockwave opens.")]
	[SerializeField, Min(0.05f)] float tubeRadius = 6f;
	[Tooltip("Seconds for the ring to grow from the impact point out to the max AoE. Presentation time.")]
	[SerializeField, Min(0.05f)] float expandDuration = 0.4f;
	[SerializeField, Min(3)] int majorSegments = 40;
	[SerializeField, Min(3)] int minorSegments = 8;
	[SerializeField] Color color = new Color(0.85f, 0.55f, 0.22f, 0.92f);
	[Tooltip("Extra local Z above the ground contact. The ring center sits one tube-radius up so the torus rests on the plane.")]
	[SerializeField] float height = 0f;

	readonly List<float> _slotRadii = new List<float>();
	readonly List<Ring> _slotRings = new List<Ring>();
	readonly List<Ring> _freeRings = new List<Ring>();

	Material _material;

	protected override void OnBound()
	{
		_material = new Material(ResolveShader());
		_material.color = color;
		if (_material.HasProperty("_Cull"))
			_material.SetFloat("_Cull", 0f);
	}

	void OnDestroy()
	{
		for (int i = 0; i < _slotRings.Count; i++)
			DestroyRing(_slotRings[i]);
		for (int i = 0; i < _freeRings.Count; i++)
			DestroyRing(_freeRings[i]);
		_slotRings.Clear();
		_freeRings.Clear();

		if (_material != null)
			Destroy(_material);
	}

	void Update()
	{
		float dt = Time.deltaTime;
		Tick(_slotRings, dt, destroyWhenComplete: false);
		Tick(_freeRings, dt, destroyWhenComplete: true);
	}

	public override void PresentExpiredSpawn(in AttackEntitySpawnRecord record)
	{
		_freeRings.Add(CreateRing(record.position, record.aoeRadius));
	}

	protected override void OnAdopted(in AttackEntitySpawnRecord record)
	{
		_slotRadii.Add(record.aoeRadius);
	}

	protected override void OnSlotsAdded(int start, int count)
	{
		for (int n = 0; n < count; n++)
		{
			int index = start + n;
			_slotRings.Insert(index, CreateRing(Positions[index], _slotRadii[index]));
		}
	}

	protected override void OnSlotsRemoved(IReadOnlyList<int> indices)
	{
		for (int r = 0; r < indices.Count; r++)
		{
			int index = indices[r];
			int last = _slotRings.Count - 1;
			Ring removed = _slotRings[index];
			_slotRings[index] = _slotRings[last];
			_slotRings.RemoveAt(last);
			_slotRadii[index] = _slotRadii[last];
			_slotRadii.RemoveAt(last);

			if (removed.age < expandDuration)
				_freeRings.Add(removed);
			else
				DestroyRing(removed);
		}
	}

	protected override void OnSync()
	{
		for (int i = 0; i < Positions.Count; i++)
		{
			float2 position = Positions[i];
			_slotRings[i].transform.localPosition = RingPosition(position);
		}
	}

	void Tick(List<Ring> rings, float dt, bool destroyWhenComplete)
	{
		for (int i = rings.Count - 1; i >= 0; i--)
		{
			Ring ring = rings[i];
			ring.age += dt;
			float t = ring.age / expandDuration;
			if (t > 1f)
				t = 1f;
			ApplyMajorRadius(ring, ring.maxRadius * t);

			if (destroyWhenComplete && ring.age >= expandDuration)
			{
				DestroyRing(ring);
				rings.RemoveAt(i);
			}
		}
	}

	Ring CreateRing(float2 position, float maxRadius)
	{
		var ringObject = new GameObject("EarthquakeRing");
		ringObject.transform.SetParent(transform, false);
		ringObject.transform.localPosition = RingPosition(position);

		var mesh = new Mesh { name = "EarthquakeTorus" };
		mesh.MarkDynamic();

		MeshFilter filter = ringObject.AddComponent<MeshFilter>();
		filter.sharedMesh = mesh;
		MeshRenderer renderer = ringObject.AddComponent<MeshRenderer>();
		renderer.sharedMaterial = _material;
		renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
		renderer.receiveShadows = false;

		int majorCount = majorSegments + 1;
		int minorCount = minorSegments + 1;
		var ring = new Ring
		{
			transform = ringObject.transform,
			mesh = mesh,
			maxRadius = math.max(0f, maxRadius),
			vertices = new Vector3[majorCount * minorCount],
			normals = new Vector3[majorCount * minorCount],
			triangles = new int[majorSegments * minorSegments * 6]
		};
		ApplyMajorRadius(ring, 0f);
		return ring;
	}

	void ApplyMajorRadius(Ring ring, float majorRadius)
	{
		if (majorRadius == ring.builtMajor)
			return;

		FillTorus(ring, majorRadius, tubeRadius, majorSegments, minorSegments);
		ring.mesh.vertices = ring.vertices;
		ring.mesh.normals = ring.normals;
		if (!ring.trianglesUploaded)
		{
			ring.mesh.triangles = ring.triangles;
			ring.trianglesUploaded = true;
		}
		ring.mesh.RecalculateBounds();
		ring.builtMajor = majorRadius;
	}

	static void FillTorus(Ring ring, float majorRadius, float tubeRadius, int majorSegments, int minorSegments)
	{
		int minorCount = minorSegments + 1;
		Vector3[] vertices = ring.vertices;
		Vector3[] normals = ring.normals;
		int[] triangles = ring.triangles;

		int v = 0;
		for (int i = 0; i <= majorSegments; i++)
		{
			float theta = i / (float)majorSegments * (math.PI * 2f);
			float cosTheta = math.cos(theta);
			float sinTheta = math.sin(theta);
			for (int j = 0; j <= minorSegments; j++)
			{
				float phi = j / (float)minorSegments * (math.PI * 2f);
				float cosPhi = math.cos(phi);
				float sinPhi = math.sin(phi);
				float ringRadius = majorRadius + tubeRadius * cosPhi;
				vertices[v] = new Vector3(ringRadius * cosTheta, ringRadius * sinTheta, tubeRadius * sinPhi);
				normals[v] = new Vector3(cosTheta * cosPhi, sinTheta * cosPhi, sinPhi);
				v++;
			}
		}

		if (ring.trianglesUploaded)
			return;

		int t = 0;
		for (int i = 0; i < majorSegments; i++)
		{
			for (int j = 0; j < minorSegments; j++)
			{
				int i0 = i * minorCount + j;
				int i1 = i0 + 1;
				int i2 = i0 + minorCount;
				int i3 = i2 + 1;
				triangles[t++] = i0;
				triangles[t++] = i2;
				triangles[t++] = i1;
				triangles[t++] = i1;
				triangles[t++] = i2;
				triangles[t++] = i3;
			}
		}
	}

	Vector3 RingPosition(float2 position) => new Vector3(position.x, position.y, tubeRadius + height);

	void DestroyRing(Ring ring)
	{
		if (ring.mesh != null)
			Destroy(ring.mesh);
		if (ring.transform != null)
			Destroy(ring.transform.gameObject);
	}

	static Shader ResolveShader()
	{
		Shader shader = Shader.Find("Sprites/Default");
		if (shader == null)
			shader = Shader.Find("Universal Render Pipeline/Lit");
		return shader;
	}

	sealed class Ring
	{
		public Transform transform;
		public Mesh mesh;
		public float age;
		public float maxRadius;
		public float builtMajor = -1f;
		public bool trianglesUploaded;
		public Vector3[] vertices;
		public Vector3[] normals;
		public int[] triangles;
	}
}
