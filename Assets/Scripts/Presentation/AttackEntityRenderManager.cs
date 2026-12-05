using System.Collections.Generic;
using BridgeOfBlood.Data.Shared;
using EZServiceLocation;
using UnityEngine;

/// <summary>
/// Owns one <see cref="AttackEntityRenderer"/> per attack-entity type. On <see cref="SimulationCompleteEvent"/>,
/// walks that frame's spawn log, instantiates <see cref="AttackEntityData.rendererPrefab"/> the first time a type
/// appears, adopts each still-alive id, and forwards already-dead spawns through
/// <see cref="AttackEntityRenderer.PresentExpiredSpawn"/>. Views then poll <see cref="IAttackEntityQuery"/> for position and removal.
/// The query is resolved from <see cref="ServiceLocator"/> on <see cref="ServicesRegisteredEvent"/>.
///
/// <see cref="rendererRoot"/> must be the simulation zone rect so instance local space is simulation space.
/// </summary>
[DefaultExecutionOrder(50)]
public sealed class AttackEntityRenderManager : MonoBehaviour
{
	[SerializeField] Transform rendererRoot;

	IAttackEntityQuery _attacks;

	readonly Dictionary<AttackEntityData, AttackEntityRenderer> _renderersByData =
		new Dictionary<AttackEntityData, AttackEntityRenderer>();
	readonly List<AttackEntityRenderer> _boundRenderers = new List<AttackEntityRenderer>();

	void OnEnable()
	{
		SharedGameEventBus.Bus.SubscribeTo<SimulationCompleteEvent>(OnSimulationComplete);
		ServicesRegisteredEvent.SubscribeAndCatchUp(OnServicesRegistered);
	}

	void OnDisable()
	{
		SharedGameEventBus.Bus.UnsubscribeFrom<SimulationCompleteEvent>(OnSimulationComplete);
		ServicesRegisteredEvent.Unsubscribe(OnServicesRegistered);
		DestroyAllRenderers();
		_attacks = null;
	}

	void OnServicesRegistered(ref ServicesRegisteredEvent _)
	{
		_attacks = ServiceLocator.Current.GetService<IAttackEntityQuery>();
	}

	void OnSimulationComplete(ref SimulationCompleteEvent @event)
	{
		if (_attacks == null)
			return;

		IReadOnlyList<AttackEntitySpawnRecord> spawns = @event.simulationState.AttackEntitySpawns;
		for (int i = 0; i < spawns.Count; i++)
		{
			AttackEntitySpawnRecord record = spawns[i];
			AttackEntityRenderer renderer = ResolveRenderer(record.data);
			if (renderer == null)
				continue;

			if (_attacks.IsEntityAlive(record.entityId))
				renderer.Adopt(record);
			else
				renderer.PresentExpiredSpawn(record);
		}

		for (int i = 0; i < _boundRenderers.Count; i++)
			_boundRenderers[i].Sync(_attacks);
	}

	/// <summary>
	/// Returns the view for <paramref name="data"/>, creating it on first use.
	/// Null when the asset has no renderer prefab.
	/// </summary>
	AttackEntityRenderer ResolveRenderer(AttackEntityData data)
	{
		if (_renderersByData.TryGetValue(data, out AttackEntityRenderer existing))
			return existing;

		AttackEntityRenderer prefab = data.rendererPrefab;
		if (prefab == null)
			return null;

		AttackEntityRenderer instance = Instantiate(prefab, rendererRoot);
		instance.Bind(data);
		_renderersByData.Add(data, instance);
		_boundRenderers.Add(instance);
		return instance;
	}

	void DestroyAllRenderers()
	{
		for (int i = 0; i < _boundRenderers.Count; i++)
		{
			AttackEntityRenderer renderer = _boundRenderers[i];
			if (renderer != null)
				Destroy(renderer.gameObject);
		}

		_renderersByData.Clear();
		_boundRenderers.Clear();
	}
}
