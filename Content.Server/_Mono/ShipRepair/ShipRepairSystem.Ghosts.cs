using Content.Shared._Mono.ShipRepair.Components;
// SCM-start
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
// SCM-end
using Content.Shared.Eye;
using Content.Shared.Hands;
using Content.Shared.Inventory.Events;

namespace Content.Server._Mono.ShipRepair;

public sealed partial class ShipRepairSystem
{
    private void InitGhosts()
    {
        // need t-ray scanner eye for all repair tools because else it complains if you click on a tile with underfloor wire
        SubscribeLocalEvent<ShipRepairToolComponent, GotEquippedHandEvent>(OnScanHandEquipped);
        SubscribeLocalEvent<ShipRepairToolComponent, GotUnequippedHandEvent>(OnScanHandUnequipped);
        SubscribeLocalEvent<ShipRepairToolComponent, GotEquippedEvent>(OnScanEquipped);
        SubscribeLocalEvent<ShipRepairToolComponent, GotUnequippedEvent>(OnScanUnequipped);
        SubscribeLocalEvent<RepairDataEyeComponent, GetVisMaskEvent>(OnGetVis);
        // SCM-start
        SubscribeLocalEvent<ShipRepairToolComponent, VehicleTurretControlChangedEvent>(OnRepairControlChanged);
        SubscribeLocalEvent<ShipRepairToolComponent, ComponentShutdown>(OnRepairToolShutdown);
        // SCM-end
    }

    // SCM-start
    private void OnRepairControlChanged(Entity<ShipRepairToolComponent> ent, ref VehicleTurretControlChangedEvent args)
    {
        if (args.Manned)
            OnEquip(args.User);
        else
            ReleaseRepairDriver(ent, args.User);
    }

    private void OnRepairToolShutdown(Entity<ShipRepairToolComponent> ent, ref ComponentShutdown args)
    {
        if (TryComp<VehicleTurretComponent>(ent, out var turret) && turret.Manned &&
            TryComp<VehicleSeatsComponent>(ent, out var seats) && seats.Driver is { } driver)
            ReleaseRepairDriver(ent, driver);
    }

    private void ReleaseRepairDriver(Entity<ShipRepairToolComponent> ent, EntityUid driver)
    {
        CancelRepairs(ent);
        if (!TerminatingOrDeleted(driver))
            OnUnequip(driver);
    }
    // SCM-end

    private void OnEquip(EntityUid user)
    {
        var comp = EnsureComp<RepairDataEyeComponent>(user);
        comp.Count++;

        if (comp.Count > 1)
            return;

        _eye.RefreshVisibilityMask(user);
    }

    private void OnUnequip(EntityUid user)
    {
        if (!TryComp(user, out RepairDataEyeComponent? comp))
            return;

        comp.Count--;

        if (comp.Count > 0)
            return;

        RemComp<RepairDataEyeComponent>(user);
        _eye.RefreshVisibilityMask(user);
    }

    private void OnScanHandUnequipped(Entity<ShipRepairToolComponent> ent, ref GotUnequippedHandEvent args)
    {
        OnUnequip(args.User);
    }

    private void OnScanHandEquipped(Entity<ShipRepairToolComponent> ent, ref GotEquippedHandEvent args)
    {
        OnEquip(args.User);
    }

    private void OnScanUnequipped(Entity<ShipRepairToolComponent> ent, ref GotUnequippedEvent args)
    {
        OnUnequip(args.Equipee);
    }

    private void OnScanEquipped(Entity<ShipRepairToolComponent> ent, ref GotEquippedEvent args)
    {
        OnEquip(args.Equipee);
    }

    private void OnGetVis(Entity<RepairDataEyeComponent> ent, ref GetVisMaskEvent args)
    {
        args.VisibilityMask |= (int)VisibilityFlags.Subfloor;
    }
}
