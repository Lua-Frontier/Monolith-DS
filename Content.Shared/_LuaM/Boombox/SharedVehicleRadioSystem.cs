/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Containers.ItemSlots;

namespace Content.Shared._LuaM.Boombox;

public sealed partial class SharedVehicleRadioSystem : EntitySystem
{
    public const string Slot = "music_chip";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<VehicleRadioComponent, ItemSlotInsertAttemptEvent>(OnInsert);
        SubscribeLocalEvent<VehicleRadioComponent, ItemSlotEjectAttemptEvent>(OnEject);
    }

    public bool IsInside(EntityUid vehicle, EntityUid? user)
        => TryComp<VehicleOccupantComponent>(user, out var occupant) && occupant.Vehicle == vehicle;

    public bool CanAccess(EntityUid vehicle, EntityUid user)
        => !TryComp<VehicleSeatsComponent>(vehicle, out var seats) || !seats.Locked || IsInside(vehicle, user);

    private void OnInsert(Entity<VehicleRadioComponent> ent, ref ItemSlotInsertAttemptEvent args)
    {
        if (args.Slot.ID == Slot && args.User is { } user && !CanAccess(ent, user))
            args.Cancelled = true;
    }

    private void OnEject(Entity<VehicleRadioComponent> ent, ref ItemSlotEjectAttemptEvent args)
    {
        if (args.Slot.ID == Slot && args.User is { } user && !CanAccess(ent, user))
            args.Cancelled = true;
    }
}
