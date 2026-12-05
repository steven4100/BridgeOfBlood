using BridgeOfBlood.Data.Shared;
using Unity.Mathematics;

/// <summary>
/// Live-attack lookup for presentation. Registered on <see cref="EZServiceLocation.ServiceLocator"/>
/// by session bootstrap and the standalone map scene. Views poll it; they are not handed the simulation.
/// </summary>
public interface IAttackEntityQuery
{
	bool IsEntityAlive(EntityId id);

	bool TryGetPosition(EntityId id, out float2 position);
}
