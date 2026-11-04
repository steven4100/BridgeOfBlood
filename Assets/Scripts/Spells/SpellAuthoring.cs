using BridgeOfBlood.Data.Shared;
using UnityEngine;
using BridgeOfBlood.Data.Shop;

namespace BridgeOfBlood.Data.Spells
{
	[CreateAssetMenu(fileName = "SpellData", menuName = "BridgeOfBlood/Spells/Spell Authoring Data")]
	public class SpellAuthoringData : ScriptableObject, IPurchasable
	{
		[SerializeField] ShopItemDefinition shopItemDefinition;
		public bool requiresDirection = true;
		[Tooltip("Emission pattern (spread, forward). Returns spawn position + direction per emit.")]
		public AttackEntityEmitter attackEntityEmitter;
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

		[Tooltip("Aim control instantiated per loop slot by LoopedSpellCasterManager. Required for spells the player casts.")]
		public SpellCastController castControllerPrefab;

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