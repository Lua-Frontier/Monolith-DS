using Content.Shared._LuaM.Vehicles.Components;
using Robust.Client.Physics;
using Robust.Client.Player;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Client._LuaM.Vehicles;

// LuaM-start
public sealed partial class VehiclePredictionSystem : EntitySystem
{
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private IPlayerManager _player = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GridVehicleMoverComponent, UpdateIsPredictedEvent>(OnUpdateIsPredicted);
        SubscribeLocalEvent<VehicleOccupantComponent, UpdateIsPredictedEvent>(OnRiderPrediction);
        SubscribeLocalEvent<VehicleOccupantComponent, ComponentStartup>(OnRiderChanged);
        SubscribeLocalEvent<VehicleOccupantComponent, ComponentShutdown>(OnRiderChanged);
        SubscribeLocalEvent<VehicleSeatsComponent, AfterAutoHandleStateEvent>(OnSeatsState);
        SubscribeLocalEvent<VehicleOccupantComponent, LocalPlayerAttachedEvent>(OnLocalPlayerChanged);
        SubscribeLocalEvent<VehicleOccupantComponent, LocalPlayerDetachedEvent>(OnLocalPlayerChanged);
    }

    private void OnRiderChanged<T>(Entity<VehicleOccupantComponent> ent, ref T args)
    {
        _physics.UpdateIsPredicted(ent);
    }

    private void OnRiderPrediction(Entity<VehicleOccupantComponent> ent, ref UpdateIsPredictedEvent args)
    {
        // Пока персонаж на сиденье, его несёт родитель. Отдельный прогноз контактов
        // способен вытолкнуть седока за пределы ремня и вызвать локальную высадку.
        args.BlockPrediction = true;
    }

    private void OnUpdateIsPredicted(Entity<GridVehicleMoverComponent> ent, ref UpdateIsPredictedEvent args)
    {
        if (_player.LocalEntity is { } local &&
            TryComp<VehicleSeatsComponent>(ent, out var seats) && seats.Driver == local)
        {
            args.IsPredicted = true;
        }
    }

    private void OnSeatsState(Entity<VehicleSeatsComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (HasComp<GridVehicleMoverComponent>(ent))
            _physics.UpdateIsPredicted(ent);
    }

    private void OnLocalPlayerChanged<T>(Entity<VehicleOccupantComponent> ent, ref T args)
    {
        if (HasComp<GridVehicleMoverComponent>(ent.Comp.Vehicle))
            _physics.UpdateIsPredicted(ent.Comp.Vehicle);
    }
}
// LuaM-end
