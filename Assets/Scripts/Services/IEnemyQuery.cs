using BridgeOfBlood.Data.Enemies;

/// <summary>
/// Enemy column views for presentation. Registered on <see cref="EZServiceLocation.ServiceLocator"/> by session
/// bootstrap and the standalone map scene. Slots are not recycled within a round, so a slot index names one enemy
/// from spawn until the round resets; dead slots stay readable. Views poll the buffers; they are not handed the simulation.
/// </summary>
public interface IEnemyQuery
{
	/// <summary>Increments every time all slots are cleared. A change means every index now names a new enemy.</summary>
	int ResetCount { get; }

	/// <summary>
	/// Every slot allocated this round, live or dead. Length drops to zero when the round resets.
	/// Valid until the next list mutation.
	/// </summary>
	EnemyBuffers Buffers { get; }
}
