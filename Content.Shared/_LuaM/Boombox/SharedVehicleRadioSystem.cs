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
        SubscribeLocalEvent<VehicleRadioComponent, BoundUserInterfaceMessageAttempt>(OnUiAttempt); // LuaM
        SubscribeLocalEvent<VehicleRadioComponent, ItemSlotInsertAttemptEvent>(OnInsert);
        SubscribeLocalEvent<VehicleRadioComponent, ItemSlotEjectAttemptEvent>(OnEject);
    }

    public bool IsInside(EntityUid vehicle, EntityUid? user)
        => TryComp<VehicleOccupantComponent>(user, out var occupant) && occupant.Vehicle == vehicle;

    // LuaM-start
    private void OnUiAttempt(EntityUid uid, VehicleRadioComponent component, BoundUserInterfaceMessageAttempt args)
    {
        if (args.UiKey is BoomboxUiKey.Key && !IsInside(uid, args.Actor))
            args.Cancel();
    }
    // LuaM-end

    private void OnInsert(Entity<VehicleRadioComponent> ent, ref ItemSlotInsertAttemptEvent args)
    {
        if (args.Slot.ID == Slot && args.User is { } user && !IsInside(ent, user)) // LuaM
            args.Cancelled = true;
    }

    private void OnEject(Entity<VehicleRadioComponent> ent, ref ItemSlotEjectAttemptEvent args)
    {
        if (args.Slot.ID == Slot && args.User is { } user && !IsInside(ent, user)) // LuaM
            args.Cancelled = true;
    }
}
