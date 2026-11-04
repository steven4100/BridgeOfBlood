using System;
using System.Collections.Generic;
using BridgeOfBlood.Data.Shared;
using BridgeOfBlood.Data.Spells;
using EZServiceLocation;
using UnityEngine;

/// <summary>
/// Scene owner of the per-slot <see cref="SpellCastController"/> instances. Parents them under the simulation
/// rect and registers the on-deck control for input. A committed aim is submitted by that control to
/// <see cref="ISpellCastRequestService"/> and applied when the simulation next ticks.
/// </summary>
public sealed class LoopedSpellCasterManager : MonoBehaviour
{
    [Tooltip("Simulation rect. Cast-controller instances are parented here so local space is simulation space.")]
    [SerializeField] Transform instanceRoot;

    readonly Dictionary<int, SpellCastController> _controllers = new Dictionary<int, SpellCastController>();
    readonly List<int> _staleSpellIds = new List<int>();

    InputManager _inputManager;
    LoopedSpellCaster _loopedCaster;
    ISpellInventoryService _inventory;
    SpellCastController _registered;

    void Awake()
    {
        if (instanceRoot == null)
            throw new InvalidOperationException(
                "LoopedSpellCasterManager requires a simulation-space transform to parent cast controllers.");

        _inputManager = new InputManager();
        _inputManager.Init();
    }

    void OnEnable()
    {
        ServicesRegisteredEvent.SubscribeAndCatchUp(OnServicesRegistered);
    }

    void OnDisable()
    {
        ServicesRegisteredEvent.Unsubscribe(OnServicesRegistered);
        UnbindInventory();
        DestroyAll();
    }

    void Update()
    {
        _inputManager.ProcessInput();
    }

    void OnServicesRegistered(ref ServicesRegisteredEvent _)
    {
        _loopedCaster = ServiceLocator.Current.GetService<CombatSimulationController>().LoopedSpellCaster;

        ISpellInventoryService inventory = ServiceLocator.Current.GetService<ISpellInventoryService>();
        if (!ReferenceEquals(_inventory, inventory))
        {
            UnbindInventory();
            _inventory = inventory;
            _inventory.SpellsUpdated += OnSpellsUpdated;
        }

        Sync();
    }

    void OnSpellsUpdated()
    {
        Sync();
    }

    void HandleOnDeckChanged()
    {
        RefreshActiveReceiver();
    }

    void UnbindInventory()
    {
        if (_inventory == null)
            return;

        _inventory.SpellsUpdated -= OnSpellsUpdated;
        _inventory = null;
    }

    void Sync()
    {
        IReadOnlyList<RuntimeSpell> spells = _loopedCaster.Spells;

        _staleSpellIds.Clear();
        foreach (int spellId in _controllers.Keys)
        {
            if (!ContainsSpellId(spells, spellId))
                _staleSpellIds.Add(spellId);
        }

        for (int i = 0; i < _staleSpellIds.Count; i++)
            DestroyController(_staleSpellIds[i]);

        for (int i = 0; i < spells.Count; i++)
            Resolve(spells[i]);

        RefreshActiveReceiver();
    }

    SpellCastController Resolve(RuntimeSpell spell)
    {
        if (_controllers.TryGetValue(spell.spellId, out SpellCastController existing))
            return existing;

        SpellCastController prefab = spell.Definition.castControllerPrefab;
        if (prefab == null)
            throw new InvalidOperationException(
                $"Spell '{spell.Definition.name}' is missing SpellAuthoringData.castControllerPrefab.");

        SpellCastController instance = Instantiate(prefab, instanceRoot);
        instance.name = spell.Definition.name;
        instance.Bind(spell);
        instance.gameObject.SetActive(false);
        spell.OnDeckChanged += HandleOnDeckChanged;
        _controllers.Add(spell.spellId, instance);
        return instance;
    }

    void RefreshActiveReceiver()
    {
        SpellCastController next = null;
        foreach (KeyValuePair<int, SpellCastController> pair in _controllers)
        {
            if (!pair.Value.IsOnDeck)
                continue;

            next = pair.Value;
            break;
        }

        if (_registered != next)
        {
            if (_registered != null)
                _inputManager.UnregisterInputReciever(_registered);

            _registered = next;
            if (_registered != null)
                _inputManager.RegisterInputReciever(_registered);
        }

        foreach (KeyValuePair<int, SpellCastController> pair in _controllers)
            pair.Value.SetPresented(pair.Value.IsOnDeck);
    }

    void DestroyController(int spellId)
    {
        if (!_controllers.TryGetValue(spellId, out SpellCastController controller))
            return;

        if (_registered == controller)
        {
            _inputManager.UnregisterInputReciever(controller);
            _registered = null;
        }

        Release(controller);
        _controllers.Remove(spellId);
    }

    void DestroyAll()
    {
        if (_registered != null)
        {
            _inputManager.UnregisterInputReciever(_registered);
            _registered = null;
        }

        foreach (SpellCastController controller in _controllers.Values)
            Release(controller);

        _controllers.Clear();
    }

    void Release(SpellCastController controller)
    {
        if (controller == null)
            return;

        RuntimeSpell spell = controller.Spell;
        if (spell != null)
            spell.OnDeckChanged -= HandleOnDeckChanged;

        controller.Unbind();
        Destroy(controller.gameObject);
    }

    static bool ContainsSpellId(IReadOnlyList<RuntimeSpell> spells, int spellId)
    {
        for (int i = 0; i < spells.Count; i++)
        {
            if (spells[i].spellId == spellId)
                return true;
        }

        return false;
    }
}
