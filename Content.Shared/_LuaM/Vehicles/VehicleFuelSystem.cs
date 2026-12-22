using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.FixedPoint;
using Content.Shared.Popups;
using Robust.Shared.Network;
using Robust.Shared.Prototypes; // LuaM

namespace Content.Shared._LuaM.Vehicles;

public sealed partial class VehicleFuelSystem : EntitySystem
{
    [Dependency] private VehicleEngineSystem _engine = default!;
    [Dependency] private IPrototypeManager _prototypes = default!; // LuaM
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedSolutionContainerSystem _solution = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VehicleFuelComponent, VehicleCanMoveEvent>(OnCanMove);
        SubscribeLocalEvent<VehicleFuelComponent, VehicleEngineStartAttemptEvent>(OnStartAttempt);
        SubscribeLocalEvent<VehicleFuelComponent, SolutionTransferAttemptEvent>(OnTransferAttempt);
        // LuaM-start
        SubscribeLocalEvent<VehicleFuelComponent, SolutionRefillAttemptEvent>(OnRefillAttempt);
        SubscribeLocalEvent<VehicleFuelComponent, SolutionContainerChangedEvent>(OnFuelChanged);
        // LuaM-end
        SubscribeLocalEvent<VehicleFuelComponent, ExaminedEvent>(OnExamined);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var query = EntityQueryEnumerator<VehicleFuelComponent, VehicleEngineComponent, GridVehicleMoverComponent>();
        while (query.MoveNext(out var uid, out var fuel, out var engine, out var mover))
        {
            // LuaM-start
            if (!fuel.Enabled || !engine.EngineOn)
                continue;

            // Суммируем расход на каждом тике, раствор обновляем раз в интервал.
            var load = fuel.IdleFraction + (1f - fuel.IdleFraction) * mover.EngineLoad;
            fuel.PendingConsumption += fuel.ConsumptionPerMinute / 60f * load * frameTime;
            fuel.Accumulator += frameTime;
            if (fuel.Accumulator < fuel.UpdateInterval)
                continue;

            fuel.Accumulator = 0f;
            if (!_solution.TryGetSolution(uid, fuel.Solution, out var soln, out _))
                continue;

            var amount = FixedPoint2.New(fuel.PendingConsumption);
            fuel.PendingConsumption -= amount.Float();
            _solution.RemoveReagent(soln.Value, fuel.Reagent, amount);
            // LuaM-end
            if (GetFuel(uid, fuel) > FixedPoint2.Zero)
                continue;

            _engine.Stall(uid);
            if (TryComp<VehicleSeatsComponent>(uid, out var seats) && seats.Driver is { } driver)
                _popup.PopupEntity(Loc.GetString("luam-vehicle-fuel-ran-out"), uid, driver, PopupType.MediumCaution);
        }
    }

    public FixedPoint2 GetFuel(EntityUid uid, VehicleFuelComponent fuel)
    {
        return _solution.TryGetSolution(uid, fuel.Solution, out _, out var solution)
            ? solution.GetTotalPrototypeQuantity(fuel.Reagent)
            : FixedPoint2.Zero;
    }

    private void OnCanMove(Entity<VehicleFuelComponent> ent, ref VehicleCanMoveEvent args)
    {
        if (ent.Comp.Enabled && GetFuel(ent, ent.Comp) <= FixedPoint2.Zero)
            args.Cancelled = true;
    }

    private void OnStartAttempt(Entity<VehicleFuelComponent> ent, ref VehicleEngineStartAttemptEvent args)
    {
        if (!ent.Comp.Enabled || GetFuel(ent, ent.Comp) > FixedPoint2.Zero)
            return;

        args.Cancelled = true;
        _popup.PopupEntity(Loc.GetString("luam-vehicle-fuel-empty"), ent, args.Driver, PopupType.MediumCaution);
    }

    // LuaM-start
    private string WrongFuel(VehicleFuelComponent fuel)
        => Loc.GetString("luam-vehicle-fuel-wrong-reagent", ("reagent", _prototypes.Index(fuel.Reagent).LocalizedName));

    private static bool Accepts(VehicleFuelComponent fuel, Solution source)
        => source.GetTotalPrototypeQuantity(fuel.Reagent) == source.Volume;

    private void OnTransferAttempt(Entity<VehicleFuelComponent> ent, ref SolutionTransferAttemptEvent args)
    {
        if (!ent.Comp.Enabled || args.To != ent.Owner || args.CancelReason != null)
            return;

        var source = args.SourceSolution;
        if (source == null)
            _solution.TryGetDrainableSolution(args.From, out _, out source);

        if (source == null || !Accepts(ent.Comp, source))
            args.Cancel(WrongFuel(ent.Comp));
    }

    private void OnRefillAttempt(Entity<VehicleFuelComponent> ent, ref SolutionRefillAttemptEvent args)
    {
        if (args.Cancelled || !ent.Comp.Enabled || args.SolutionId != ent.Comp.Solution || Accepts(ent.Comp, args.Source))
            return;

        args.Cancelled = true;
        if (_net.IsServer)
            _popup.PopupEntity(WrongFuel(ent.Comp), ent, args.User);
    }

    private void OnFuelChanged(Entity<VehicleFuelComponent> ent, ref SolutionContainerChangedEvent args)
    {
        if (_net.IsClient || !ent.Comp.Enabled || args.SolutionId != ent.Comp.Solution ||
            args.Solution.Volume <= 0 || !TryComp<VehicleEngineComponent>(ent, out var engine) || engine.EngineOn)
            return;

        _engine.TryStart(ent);
    }
    // LuaM-end

    private void OnExamined(Entity<VehicleFuelComponent> ent, ref ExaminedEvent args)
    {
        if (!ent.Comp.Enabled || !_solution.TryGetSolution(ent.Owner, ent.Comp.Solution, out _, out var solution))
            return;

        var amount = GetFuel(ent, ent.Comp);
        var color = amount <= solution.MaxVolume * 0.2f ? "red" : amount <= solution.MaxVolume * 0.5f ? "yellow" : "lightgreen";
        args.PushMarkup(Loc.GetString("luam-vehicle-fuel-examine",
            ("color", color),
            ("reagent", _prototypes.Index(ent.Comp.Reagent).LocalizedName), // LuaM
            ("amount", amount.Int()),
            ("max", solution.MaxVolume.Int())));
    }
}
