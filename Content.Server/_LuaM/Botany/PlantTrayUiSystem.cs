using Content.Server.Botany.Components;
using Content.Shared._LuaM.Botany;
using Content.Shared.Chemistry.EntitySystems;
using Robust.Server.GameObjects;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Botany;

/// <summary>
/// Fills the hydroponics tray window and builds the warnings shown by the botany windows.
/// </summary>
public sealed partial class PlantTrayUiSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedSolutionContainerSystem _solution = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    private static readonly TimeSpan UpdateDelay = TimeSpan.FromSeconds(1);

    // Limits the tray system clamps its levels to.
    private const float MaxWater = 100f;
    private const float MaxNutrition = 100f;
    private const float MaxWeeds = 10f;
    private const float MaxPests = 10f;
    private const float MaxToxins = 100f;

    private TimeSpan _nextUpdate;

    /// <summary>
    /// Trays with an open window: only these are refreshed.
    /// </summary>
    private readonly HashSet<EntityUid> _open = new();

    private readonly List<EntityUid> _closed = new();

    public override void Initialize()
    {
        base.Initialize();
        Subs.BuiEvents<PlantHolderComponent>(PlantTrayUiKey.Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<BoundUIClosedEvent>(OnClosed);
        });
    }

    private void OnOpened(Entity<PlantHolderComponent> ent, ref BoundUIOpenedEvent args)
    {
        _open.Add(ent.Owner);
        UpdateUi(ent);
    }

    private void OnClosed(Entity<PlantHolderComponent> ent, ref BoundUIClosedEvent args)
    {
        if (_ui.IsUiOpen(ent.Owner, PlantTrayUiKey.Key))
            return;

        // Nobody looks at it anymore: drop the state so it is not kept and networked for nothing.
        _open.Remove(ent.Owner);
        _ui.SetUiState(ent.Owner, PlantTrayUiKey.Key, null);
    }

    public override void Update(float frameTime)
    {
        if (_timing.CurTime < _nextUpdate)
            return;

        _nextUpdate = _timing.CurTime + UpdateDelay;
        foreach (var uid in _open)
        {
            if (!TryComp<PlantHolderComponent>(uid, out var holder) || !_ui.IsUiOpen(uid, PlantTrayUiKey.Key))
            {
                _closed.Add(uid);
                continue;
            }

            // An equal state is skipped by the UI system, so only real changes reach the clients.
            UpdateUi((uid, holder));
        }

        foreach (var uid in _closed)
            _open.Remove(uid);
        _closed.Clear();
    }

    private void UpdateUi(Entity<PlantHolderComponent> ent)
    {
        var holder = ent.Comp;
        var state = new PlantTrayUiState
        {
            PlantName = holder.Seed?.DisplayName,
            Dead = holder.Dead,
            Water = holder.WaterLevel,
            MaxWater = MaxWater,
            Nutrition = holder.NutritionLevel,
            MaxNutrition = MaxNutrition,
            Weeds = holder.WeedLevel,
            MaxWeeds = MaxWeeds,
            Pests = holder.PestLevel,
            MaxPests = MaxPests,
            Toxins = holder.Toxins,
            MaxToxins = MaxToxins,
            Warnings = GetTrayWarnings(holder).ToArray(),
        };

        if (_solution.ResolveSolution(ent.Owner, holder.SoilSolutionName, ref holder.SoilSolution, out var solution))
        {
            foreach (var (reagent, quantity) in solution.Contents)
                state.Reagents.Add(new BotanyReagentEntry(reagent.Prototype, quantity.Float()));
        }

        _ui.SetUiState(ent.Owner, PlantTrayUiKey.Key, state);
    }

    /// <summary>
    /// Warnings about the tray: its lights and levels.
    /// </summary>
    public List<string> GetTrayWarnings(PlantHolderComponent holder)
    {
        var warnings = new List<string>();
        if (holder.WaterLevel <= 15)
            warnings.Add("botany-ui-tray-warning-water");
        if (holder.NutritionLevel <= 8)
            warnings.Add("botany-ui-tray-warning-nutrients");
        if (holder.WeedLevel >= 5)
            warnings.Add("botany-ui-tray-warning-weeds");
        if (holder.PestLevel >= 5)
            warnings.Add("botany-ui-tray-warning-pests");
        if (holder.Toxins > 40f)
            warnings.Add("botany-ui-tray-warning-toxins");

        if (holder.Seed == null || holder.Dead)
            return warnings;

        if (holder.ImproperHeat)
            warnings.Add("botany-ui-tray-warning-heat");
        if (holder.ImproperPressure)
            warnings.Add("botany-ui-tray-warning-pressure");
        if (holder.ImproperLight)
            warnings.Add("botany-ui-tray-warning-light");
        if (holder.MissingGas > 0)
            warnings.Add("botany-ui-tray-warning-gas");
        if (holder.Health <= holder.Seed.Endurance / 2f)
            warnings.Add("botany-ui-tray-warning-health");

        return warnings;
    }

    /// <summary>
    /// Warnings about the plant growing in the tray: what is hurting it right now.
    /// </summary>
    public List<string> GetPlantWarnings(PlantHolderComponent holder)
    {
        var warnings = new List<string>();
        if (holder.Seed is not { } seed)
            return warnings;

        if (holder.Dead)
        {
            warnings.Add("botany-ui-warning-dead");
            return warnings;
        }

        if (holder.Health <= seed.Endurance / 2f)
            warnings.Add(holder.Age > seed.Lifespan ? "botany-ui-warning-old" : "botany-ui-warning-unhealthy");
        if (holder.ImproperHeat)
            warnings.Add("botany-ui-warning-heat");
        if (holder.ImproperPressure)
            warnings.Add("botany-ui-warning-pressure");
        if (holder.ImproperLight)
            warnings.Add("botany-ui-warning-light");
        if (holder.MissingGas > 0)
            warnings.Add("botany-ui-warning-gas");
        if (holder.Toxins > seed.ToxinsTolerance)
            warnings.Add("botany-ui-warning-toxins");
        if (holder.WeedLevel >= seed.WeedTolerance)
            warnings.Add("botany-ui-warning-weeds");
        if (holder.PestLevel > seed.PestTolerance)
            warnings.Add("botany-ui-warning-pests");

        return warnings;
    }
}
