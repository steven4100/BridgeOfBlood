using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

/// <summary>
/// Reference <see cref="AttackEntityRenderer"/>: one quad marker per tracked entity, placed at the polled
/// simulation-space position. Real attack views replace the marker with their own dense render data.
/// </summary>
public sealed class DebugAttackEntityRenderer : AttackEntityRenderer
{
	[SerializeField, Min(0.05f)] float markerSize = 24f;
	[SerializeField] Color color = new Color(1f, 0.72f, 0.15f, 0.95f);

	readonly List<Transform> _markers = new List<Transform>();

	Mesh _mesh;
	Material _material;

	protected override void OnBound()
	{
		_mesh = new Mesh { name = "AttackEntityMarker" };
		_mesh.vertices = new[]
		{
			new Vector3(-0.5f, -0.5f, 0f),
			new Vector3(0.5f, -0.5f, 0f),
			new Vector3(-0.5f, 0.5f, 0f),
			new Vector3(0.5f, 0.5f, 0f)
		};
		_mesh.triangles = new[] { 0, 2, 1, 2, 3, 1, 0, 1, 2, 2, 1, 3 };
		_mesh.RecalculateBounds();

		_material = new Material(Shader.Find("Sprites/Default"));
		_material.color = color;
	}

	void OnDestroy()
	{
		if (_mesh != null)
			Destroy(_mesh);
		if (_material != null)
			Destroy(_material);
	}

	protected override void OnSlotsAdded(int start, int count)
	{
		for (int n = 0; n < count; n++)
		{
			var markerObject = new GameObject("AttackEntityMarker");
			markerObject.transform.SetParent(transform, false);
			markerObject.transform.localScale = new Vector3(markerSize, markerSize, 1f);

			MeshFilter filter = markerObject.AddComponent<MeshFilter>();
			filter.sharedMesh = _mesh;
			MeshRenderer renderer = markerObject.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = _material;
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			renderer.receiveShadows = false;

			_markers.Insert(start + n, markerObject.transform);
		}
	}

	protected override void OnSlotsRemoved(IReadOnlyList<int> indices)
	{
		for (int r = 0; r < indices.Count; r++)
		{
			int index = indices[r];
			int last = _markers.Count - 1;
			Transform removed = _markers[index];
			_markers[index] = _markers[last];
			_markers.RemoveAt(last);
			removed.gameObject.SetActive(false);
			Destroy(removed.gameObject);
		}
	}

	protected override void OnSync()
	{
		for (int i = 0; i < Positions.Count; i++)
		{
			float2 position = Positions[i];
			_markers[i].localPosition = new Vector3(position.x, position.y, 0.2f);
		}
	}
}
