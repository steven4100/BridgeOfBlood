using BridgeOfBlood.Data.Shared;
using UnityEngine;
using BridgeOfBlood.Data.Shop;

namespace BridgeOfBlood.Data.Spells
{
	[CreateAssetMenu(fileName = "SpellData", menuName = "BridgeOfBlood/Spells/Spell Authoring Data")]
	public class SpellAuthoringData : ScriptableObject, IPurchasable
	{
		[SerializeField] ShopItemDefinition shopItemDefinition;
		[SerializeReference, SerializeInterface]
		[Tooltip("Emission pattern and aim model. DirectedSpellEmitter takes origin then direction; PointSpellEmitter commits on origin; NearestEnemyEmitter places a search region and emits onto nearest enemies in range; GridSpellEmitter takes origin then direction and packs spawns into a directed grid. Count and speed are authored on this spell and injected at fire time.")]
		public ISpellEmitter attackEntityEmitter;
		[Tooltip("Number of projectiles emitted. 1 = single, higher = spread/fan. Injected into the emitter at fire time.")]
		[Min(1)]
		public int baseEmitCount = 1;
		[Tooltip("Speed of each emitted projectile (units per second). Injected into the emitter at fire time.")]
		[Min(0f)]
		public float speed = 1f;
		[Tooltip("Entity to spawn. Handler builds payload from this and game modifiers.")]
		public AttackEntityData attackEntityData;
		public int baseMultiplier = 1;
		public float castCompletionDuration = 1f;
		[Min(0f)]
		[Tooltip("Seconds between automatic multicast invocations. Cast completion begins after the final invocation.")]
		public float recastCooldown;
		public float castTime = 0.5f;
		public float manaCost = 25f;
		public SpellAttributeMask attributeMask;

		[Tooltip("Categories this spell's attacks can hit. Unset hits enemies and map objects.")]
		public HitTarget hitTarget = HitTarget.All;

		public AudioUnit castAudio;

		public ShopItemDefinition ShopItemDefinition => shopItemDefinition;

		public Sprite icon;

		[Header("Presentation")]
		[Tooltip("Diegetic renderer instantiated per loop slot by SpellRenderManager. Leave empty for spells with no world-space representation.")]
		public SpellRenderer rendererPrefab;

		float IRandomElement.Weight
		{
			get => ((IRandomElement)shopItemDefinition).Weight;
			set => ((IRandomElement)shopItemDefinition).Weight = value;
		}

		public bool CanPurchase(PurchaseContext context)
		{
			return true;
		}

		public void OnPurchase(PurchaseContext context)
		{
			context.SpellInventory.AddSpell(this);
		}
    }
}

[System.Serializable]
public struct HitBoxData
{
    public bool isSphere;
    public bool isRect;
    public Vector2 rectDimension;
    public float sphereRadius;
    public float scaleGrowthRate;
}

[System.Serializable]
public struct RelativeToPlayerSpawnCriteria
{
    public Vector2 offsetFromPlayer;
}