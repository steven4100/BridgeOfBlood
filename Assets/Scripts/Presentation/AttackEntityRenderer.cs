using System.Collections.Generic;
using BridgeOfBlood.Data.Shared;
using Unity.Mathematics;
using UnityEngine;
using EntityId = BridgeOfBlood.Data.Shared.EntityId;

/// <summary>
/// Base for a per-type attack-entity view: one instance per <see cref="AttackEntityData"/>, instantiated from
/// <see cref="AttackEntityData.rendererPrefab"/> by <see cref="AttackEntityRenderManager"/>.
///
/// The manager adopts entity ids from the frame spawn log. This component keeps those ids aligned with a dense
/// position list and drops slots when <see cref="IAttackEntityQuery.TryGetPosition"/> reports the handle dead.
/// Spawns that are already dead at publish (one-frame pulses) are delivered through <see cref="PresentExpiredSpawn"/>
/// instead, using the position and AoE radius stored on the spawn record.
/// Adds and removals are published once per sync as a list portion, not once per slot.
/// Subclass parallel arrays stay index-aligned with <see cref="TrackedIds"/>.
///
/// The instance lives under the simulation zone rect, where local space is simulation space.
/// </summary>
public abstract class AttackEntityRenderer : MonoBehaviour
{
	readonly List<EntityId> _ids = new List<EntityId>();
	readonly List<float2> _positions = new List<float2>();
	readonly List<int> _removedIndices = new List<int>();

	int _publishedCount;

	/// <summary>The attack-entity type this view draws.</summary>
	public AttackEntityData Data { get; private set; }

	/// <summary>Tracked live handles, index-aligned with <see cref="Positions"/>.</summary>
	protected IReadOnlyList<EntityId> TrackedIds => _ids;

	/// <summary>Simulation-space positions, index-aligned with <see cref="TrackedIds"/>.</summary>
	protected IReadOnlyList<float2> Positions => _positions;

	/// <summary>Binds this instance to its authoring asset. Local space is reset so slots sit in simulation space.</summary>
	public void Bind(AttackEntityData data)
	{
		Data = data;
		transform.localPosition = Vector3.zero;
		transform.localRotation = Quaternion.identity;
		transform.localScale = Vector3.one;
		OnBound();
	}

	/// <summary>
	/// Starts tracking <paramref name="record"/> when its id is not already tracked.
	/// Caller has already rejected handles that are dead this frame.
	/// The new slot is published on the next <see cref="Sync"/>.
	/// </summary>
	public void Adopt(in AttackEntitySpawnRecord record)
	{
		EntityId id = record.entityId;
		for (int i = 0; i < _ids.Count; i++)
		{
			if (_ids[i] == id)
				return;
		}

		_ids.Add(id);
		_positions.Add(record.position);
		OnAdopted(record);
	}

	/// <summary>
	/// A spawn of this type was already dead when the frame was published.
	/// One-frame pulses are removed before <see cref="SimulationCompleteEvent"/>, which clears their slot.
	/// <paramref name="record"/> still carries the spawn position and resolved AoE radius.
	/// </summary>
	public virtual void PresentExpiredSpawn(in AttackEntitySpawnRecord record) { }

	/// <summary>
	/// Publishes any appended slots, polls each tracked id, then publishes removals as one batch.
	/// Dead handles are swap-removed from the high end so earlier indices stay valid.
	/// </summary>
	public void Sync(IAttackEntityQuery attacks)
	{
		int addedCount = _ids.Count - _publishedCount;
		if (addedCount > 0)
		{
			OnSlotsAdded(_publishedCount, addedCount);
			_publishedCount = _ids.Count;
		}

		_removedIndices.Clear();
		for (int i = _ids.Count - 1; i >= 0; i--)
		{
			if (!attacks.TryGetPosition(_ids[i], out float2 position))
				_removedIndices.Add(i);
			else
				_positions[i] = position;
		}

		if (_removedIndices.Count > 0)
		{
			OnSlotsRemoved(_removedIndices);
			for (int r = 0; r < _removedIndices.Count; r++)
				SwapRemove(_removedIndices[r]);
			_publishedCount = _ids.Count;
		}

		OnSync();
	}

	/// <summary>Called after <see cref="Data"/> is set.</summary>
	protected virtual void OnBound() { }

	/// <summary>A new live id was appended. Default views ignore the spawn snapshot.</summary>
	protected virtual void OnAdopted(in AttackEntitySpawnRecord record) { }

	/// <summary>
	/// Slots <c>[start, start + count)</c> were appended. Create that many parallel entries.
	/// Positions for the new slots are filled before <see cref="OnSync"/>.
	/// </summary>
	protected abstract void OnSlotsAdded(int start, int count);

	/// <summary>
	/// Replay these swap-removes, in order, on subclass parallel arrays before returning.
	/// Indices are descending, so each one is still valid when it is applied.
	/// The list is only valid for the duration of the call.
	/// </summary>
	protected abstract void OnSlotsRemoved(IReadOnlyList<int> indices);

	/// <summary>Positions for the surviving slots were refreshed this frame.</summary>
	protected abstract void OnSync();

	void SwapRemove(int index)
	{
		int last = _ids.Count - 1;
		_ids[index] = _ids[last];
		_positions[index] = _positions[last];
		_ids.RemoveAt(last);
		_positions.RemoveAt(last);
	}
}
