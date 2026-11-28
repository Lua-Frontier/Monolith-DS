using System.Linq;
using Content.Server.Botany;
using Content.Server._LuaM.Botany; // LuaM
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems; // LuaM
using Content.Shared._LuaM.Botany; // LuaM
using Content.Shared._Mono.PlantAnalyzer;
using Content.Shared.Atmos;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Botany.PlantAnalyzer;

// LuaM: gene extraction, implanting, mutation removal and the gene databank are removed, the analyzer only scans.
public sealed partial class PlantAnalyzerSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private PlantTrayUiSystem _trayUi = default!; // LuaM

    private Dictionary<string, SeedPrototype>? _species; // LuaM: seed species by name

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlantAnalyzerComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<PlantAnalyzerComponent, PlantAnalyzerDoAfterEvent>(OnDoAfter);
        SubscribeLocalEvent<PlantAnalyzerComponent, EntGotInsertedIntoContainerMessage>(OnStored);
        SubscribeLocalEvent<PlantAnalyzerComponent, ItemToggledEvent>(OnToggled);
        SubscribeLocalEvent<PlantAnalyzerComponent, DroppedEvent>(OnDropped);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded); // LuaM
        Subs.BuiEvents<PlantAnalyzerComponent>(PlantAnalyzerUiKey.Key, subs =>
        {
            subs.Event<BoundUIClosedEvent>(OnUiClosed);
        });
    }

    private void OnAfterInteract(Entity<PlantAnalyzerComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Target is not { } target || !args.CanReach || ent.Comp.DoAfter != null || !IsPlantTarget(target))
            return;

        var doAfter = new DoAfterArgs(EntityManager, args.User, ent.Comp.Settings.ScanDelay, new PlantAnalyzerDoAfterEvent(), ent, target: target, used: ent)
        {
            NeedHand = true,
            BreakOnDamage = true,
            BreakOnMove = true,
            MovementThreshold = 0.01f
        };
        _doAfter.TryStartDoAfter(doAfter, out ent.Comp.DoAfter);
    }

    private void OnDoAfter(Entity<PlantAnalyzerComponent> ent, ref PlantAnalyzerDoAfterEvent args)
    {
        ent.Comp.DoAfter = null;
        if (args.Handled || args.Cancelled || args.Args.Target is not { } target ||
            !TryGetSeed(target, out var seed, out var tray))
            return;

        ent.Comp.ScannedEntity = target;
        ent.Comp.NextUpdate = TimeSpan.Zero;
        _toggle.TryActivate(ent.Owner);

        // Seed packets are predicted by the client, plants in trays are not.
        if (HasComp<SeedComponent>(target))
            _audio.PlayPredicted(ent.Comp.ScanningEndSound, ent, args.User);
        else
            _audio.PlayPvs(ent.Comp.ScanningEndSound, ent);

        OpenUserInterface(args.User, ent);
        SendScanState(ent, seed, target, tray);
        args.Handled = true;
    }

    private void OpenUserInterface(EntityUid user, EntityUid analyzer)
    {
        if (!TryComp<ActorComponent>(user, out var actor) || !_ui.HasUi(analyzer, PlantAnalyzerUiKey.Key))
            return;

        _ui.OpenUi(analyzer, PlantAnalyzerUiKey.Key, actor.PlayerSession);
    }

    private void OnUiClosed(Entity<PlantAnalyzerComponent> ent, ref BoundUIClosedEvent args)
    {
        if (!_ui.IsUiOpen(ent.Owner, PlantAnalyzerUiKey.Key))
            _toggle.TryDeactivate(ent.Owner);
    }

    private void OnStored(Entity<PlantAnalyzerComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        if (ent.Comp.ScannedEntity != null)
            _toggle.TryDeactivate(ent.Owner);
    }

    private void OnDropped(Entity<PlantAnalyzerComponent> ent, ref DroppedEvent args)
    {
        if (ent.Comp.ScannedEntity != null)
            _toggle.TryDeactivate(ent.Owner);
    }

    private void OnToggled(Entity<PlantAnalyzerComponent> ent, ref ItemToggledEvent args)
    {
        if (!args.Activated && ent.Comp.ScannedEntity != null)
            StopScanning(ent);
    }

    private void StopScanning(Entity<PlantAnalyzerComponent> ent)
    {
        ent.Comp.ScannedEntity = null;
        _ui.CloseUi(ent.Owner, PlantAnalyzerUiKey.Key);
        _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, null); // LuaM: the scan is over, do not keep or network it
        _toggle.TryDeactivate(ent.Owner);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<PlantAnalyzerComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var comp, out var xform))
        {
            if (comp.ScannedEntity is not { } target || _timing.CurTime < comp.NextUpdate)
                continue;

            comp.NextUpdate = _timing.CurTime + TimeSpan.FromSeconds(1);
            if (!Exists(target) || !IsPlantTarget(target) ||
                !_transform.InRange(Transform(target).Coordinates, xform.Coordinates, comp.MaxScanRange))
            {
                StopScanning((uid, comp));
                continue;
            }

            if (TryGetSeed(target, out var seed, out var tray))
                SendScanState((uid, comp), seed, target, tray);
        }
    }

    private bool IsPlantTarget(EntityUid target)
        => HasComp<SeedComponent>(target) ||
            TryComp<PlantHolderComponent>(target, out var holder) && holder.Seed != null;

    private bool TryGetSeed(EntityUid target, out SeedData seed, out bool tray)
    {
        tray = false;
        if (TryComp<SeedComponent>(target, out var packet))
        {
            if (packet.Seed != null)
            {
                seed = packet.Seed;
                return true;
            }

            if (packet.SeedId != null && _prototypeManager.TryIndex(packet.SeedId, out SeedPrototype? prototype))
            {
                seed = prototype;
                return true;
            }
        }
        else if (TryComp<PlantHolderComponent>(target, out var holder) && holder.Seed != null)
        {
            seed = holder.Seed;
            tray = true;
            return true;
        }

        seed = default!;
        return false;
    }

    // LuaM-start: data for the analyzer window ported from space-wizards
    private void SendScanState(Entity<PlantAnalyzerComponent> ent, SeedData seed, EntityUid target, bool tray)
    {
        var state = new PlantAnalyzerScannedSeedPlantInformation
        {
            TargetEntity = GetNetEntity(target),
            IsTray = tray,
            SeedName = seed.DisplayName,
            ProductPrototype = seed.ProductPrototypes.Count > 0 ? seed.ProductPrototypes[0].Id : null,
            HarvestType = seed.HarvestRepeat switch
            {
                HarvestType.Repeat => AnalyzerHarvestType.Repeat,
                HarvestType.NoRepeat => AnalyzerHarvestType.NoRepeat,
                HarvestType.SelfHarvest => AnalyzerHarvestType.SelfHarvest,
                _ => AnalyzerHarvestType.Unknown
            },
            GrowthStages = seed.GrowthStages,
            Endurance = seed.Endurance,
            Yield = seed.Yield,
            Lifespan = seed.Lifespan,
            Maturation = seed.Maturation,
            Production = seed.Production,
            Potency = seed.Potency,
            IdealHeat = seed.IdealHeat,
            HeatTolerance = seed.HeatTolerance,
            LowPressureTolerance = seed.LowPressureTolerance,
            HighPressureTolerance = seed.HighPressureTolerance,
            IdealLight = seed.IdealLight,
            LightTolerance = seed.LightTolerance,
            ToxinsTolerance = seed.ToxinsTolerance,
            WaterConsumption = seed.WaterConsumption * PlantHolderSystem.HydroponicsConsumptionMultiplier,
            NutrientConsumption = seed.NutrientConsumption,
            ConsumeGases = new Dictionary<Gas, float>(seed.ConsumeGasses),
            ExudeGases = new Dictionary<Gas, float>(seed.ExudeGasses),
            Mutations = GetMutationFlags(seed),
            Speciation = seed.MutationPrototypes
                .Select(id => _prototypeManager.TryIndex<SeedPrototype>(id, out var prototype) ? prototype.DisplayName : null)
                .Where(name => name != null)
                .Cast<string>()
                .ToArray(),
        };

        // Same amounts as BotanySystem.ProduceGrown puts into one fruit.
        foreach (var (reagent, quantity) in seed.Chemicals)
        {
            float amount = quantity.Min;
            if (quantity.PotencyDivisor > 0 && seed.Potency > 0)
                amount += seed.Potency / quantity.PotencyDivisor;
            amount = MathHelper.Clamp(amount, quantity.Min, quantity.Max);
            state.Chemicals.Add(new BotanyReagentEntry(reagent, amount));
        }

        if (FindSpecies(seed) is { } species)
        {
            state.HasBase = true;
            state.BaseEndurance = species.Endurance;
            state.BaseYield = species.Yield;
            state.BaseLifespan = species.Lifespan;
            state.BaseMaturation = species.Maturation;
            state.BaseProduction = species.Production;
            state.BasePotency = species.Potency;
        }

        if (tray && TryComp<PlantHolderComponent>(target, out var holder))
        {
            state.Age = holder.Age;
            state.GrowthStage = seed.Maturation > 0
                ? Math.Clamp((int) (holder.Age * seed.GrowthStages / seed.Maturation), 1, seed.GrowthStages)
                : seed.GrowthStages;
            state.Health = holder.Health;
            state.Dead = holder.Dead;
            state.ReadyForHarvest = holder.Harvest;
            // PlantHolderSystem marks the harvest once the age is past both the production time and the last harvest.
            state.NextHarvestAge = (int) MathF.Max(seed.Production, holder.LastProduce + seed.Production) + 1;
            state.MutationLevel = holder.MutationLevel;
            state.MutationMod = holder.MutationMod;
            state.Warnings = _trayUi.GetPlantWarnings(holder).ToArray();
        }

        // An equal state is skipped by the UI system, so the per-second refresh only sends real changes.
        _ui.SetUiState(ent.Owner, PlantAnalyzerUiKey.Key, state);
    }

    /// <summary>
    /// The unchanged species of a seed: mutated and cloned seeds keep the species name.
    /// </summary>
    private SeedPrototype? FindSpecies(SeedData seed)
    {
        if (seed is SeedPrototype prototype)
            return prototype;

        if (_species == null)
        {
            _species = new Dictionary<string, SeedPrototype>();
            foreach (var species in _prototypeManager.EnumeratePrototypes<SeedPrototype>())
                _species.TryAdd(species.Name, species);
        }

        return _species.GetValueOrDefault(seed.Name);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<SeedPrototype>())
            _species = null;
    }

    private static MutationFlags GetMutationFlags(SeedData seed)
    {
        var flags = MutationFlags.None;
        if (seed.TurnIntoKudzu) flags |= MutationFlags.TurnIntoKudzu;
        if (seed.Seedless || seed.PermanentlySeedless) flags |= MutationFlags.Seedless;
        if (seed.Ligneous) flags |= MutationFlags.Ligneous;
        if (seed.CanScream) flags |= MutationFlags.CanScream;
        if (!seed.Viable) flags |= MutationFlags.Unviable;
        return flags;
    }
    // LuaM-end
}
