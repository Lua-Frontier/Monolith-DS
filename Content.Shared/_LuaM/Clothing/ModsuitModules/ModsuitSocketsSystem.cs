/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._Goobstation.Clothing.Components;
using Content.Shared._Goobstation.Wires.Components;
using Content.Shared._Goobstation.Wires.Systems;
using Content.Shared._Mono.ArmorPlate;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.Storage;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Movement.Systems;
using Content.Shared.PowerCell;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Containers;

namespace Content.Shared._LuaM.Clothing.ModsuitModules;

public sealed partial class ModsuitSocketsSystem : EntitySystem
{
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ModsuitSocketsComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<ModsuitControllerComponent, MapInitEvent>(OnMapInit,
            after: new[] { typeof(ToggleableClothingSystem) });
        SubscribeLocalEvent<ModsuitSocketsComponent, ComponentRemove>(OnRemove);
        SubscribeLocalEvent<ModsuitSocketsComponent, EntInsertedIntoContainerMessage>(OnInsert);
        SubscribeLocalEvent<ModsuitSocketsComponent, EntRemovedFromContainerMessage>(OnEject);
        SubscribeLocalEvent<ModsuitControllerComponent, InventoryRelayedEvent<RefreshMovementSpeedModifiersEvent>>(OnSpeed);
        SubscribeLocalEvent<ModsuitSocketsComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<ModsuitSocketsComponent, ItemSlotInsertAttemptEvent>(OnInsertAttempt,
            after: new[] { typeof(RequirePanelSystem) });
        SubscribeLocalEvent<ModsuitSocketsComponent, ItemSlotEjectAttemptEvent>(OnEjectAttempt,
            after: new[] { typeof(RequirePanelSystem) });
        SubscribeLocalEvent<ModsuitSocketsComponent, ContainerIsInsertingAttemptEvent>(OnPlateInsert);
        SubscribeLocalEvent<ModsuitSocketsComponent, InteractUsingEvent>(OnGloveReload);
        SubscribeLocalEvent<ModsuitModuleComponent, ShotAttemptedEvent>(OnShot);
    }

    private void OnInit(Entity<ModsuitSocketsComponent> ent, ref ComponentInit args)
    {
        TryComp<ItemSlotsRequirePanelComponent>(ent, out var panel);
        foreach (var (id, slot) in ent.Comp.Sockets)
        {
            _slots.AddItemSlot(ent, id, slot);
            if (panel != null)
                panel.Slots[id] = true;
        }

        RefreshDraw(ent);
    }

    private void OnMapInit(Entity<ModsuitControllerComponent> ent, ref MapInitEvent args)
    {
        // Part slots receive their starting items before the parts are attached to the controller.
        RefreshDraw(ent.Owner);
    }

    private void OnRemove(Entity<ModsuitSocketsComponent> ent, ref ComponentRemove args)
    {
        foreach (var slot in ent.Comp.Sockets.Values)
            _slots.RemoveItemSlot(ent, slot);
    }

    private void OnInsert(Entity<ModsuitSocketsComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (ent.Comp.Sockets.ContainsKey(args.Container.ID))
            RefreshDraw(ent);
    }

    private void OnEject(Entity<ModsuitSocketsComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        if (ent.Comp.Sockets.ContainsKey(args.Container.ID))
            RefreshDraw(ent);
    }

    private EntityUid Controller(EntityUid uid)
    {
        return TryComp<AttachedClothingComponent>(uid, out var attached) ? attached.AttachedUid : uid;
    }

    private float ModuleDraw(ModsuitSocketsComponent sockets)
    {
        var rate = 0f;
        foreach (var socket in sockets.Sockets.Values)
        {
            if (TryComp<ModsuitModuleComponent>(socket.Item, out var module))
                rate += module.Draw;
        }
        return rate;
    }

    private void RefreshDraw(EntityUid ent)
    {
        var core = Controller(ent);
        if (!TryComp<ModsuitControllerComponent>(core, out var suit) ||
            !TryComp<PowerCellDrawComponent>(core, out var draw) ||
            !TryComp<ToggleableClothingComponent>(core, out var clothing))
            return;

        suit.BaseDraw ??= draw.DrawRate;
        var rate = suit.BaseDraw.Value + ModuleDraw(Comp<ModsuitSocketsComponent>(core));
        foreach (var (part, _) in clothing.ClothingUids)
        {
            if (TryComp<ModsuitSocketsComponent>(part, out var sockets))
                rate += ModuleDraw(sockets);
        }
        draw.DrawRate = rate;
    }

    private void OnExamine(Entity<ModsuitSocketsComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        if (TryComp<PowerCellDrawComponent>(ent, out var draw))
        {
            args.PushMarkup(Loc.GetString("modsuit-module-draw", ("draw", MathF.Round(draw.DrawRate, 2))));
            if (TryComp<ToggleableClothingComponent>(ent, out var clothing))
            {
                foreach (var (part, _) in clothing.ClothingUids)
                {
                    if (TryComp<ModsuitSocketsComponent>(part, out var sockets))
                        ShowModules(sockets, args);
                }
            }
        }
        ShowModules(ent.Comp, args);
    }

    private void ShowModules(ModsuitSocketsComponent sockets, ExaminedEvent args)
    {
        foreach (var socket in sockets.Sockets.Values)
        {
            if (socket.Item is not { } item)
                continue;

            if (!HasComp<BallisticAmmoProviderComponent>(item))
            {
                args.PushText(Name(item));
                continue;
            }

            var ammo = new GetAmmoCountEvent();
            RaiseLocalEvent(item, ref ammo);
            args.PushText(Loc.GetString("modsuit-module-ammo", ("module", Name(item)),
                ("count", ammo.Count), ("capacity", ammo.Capacity)));
        }
    }

    private void OnPlateInsert(Entity<ModsuitSocketsComponent> ent, ref ContainerIsInsertingAttemptEvent args)
    {
        if (!ent.Comp.Sockets.TryGetValue("mod_chest", out var chest))
            return;

        if (args.Container.ID == StorageComponent.ContainerId &&
            (!TryComp<ModsuitModuleComponent>(chest.Item, out var module) || !module.PlateCarrier ||
             !HasComp<ArmorPlateItemComponent>(args.EntityUid)))
            args.Cancel();

        if (args.Container.ID == "mod_chest" &&
            TryComp<StorageComponent>(ent, out var storage) && storage.StoredItems.Count > 0)
            args.Cancel();
    }

    private bool Locked(EntityUid uid)
    {
        return TryComp<SealableClothingControlComponent>(Controller(uid), out var control) &&
               (control.IsCurrentlySealed || control.IsInProcess);
    }

    private void OnInsertAttempt(Entity<ModsuitSocketsComponent> ent, ref ItemSlotInsertAttemptEvent args)
    {
        if (args.Slot.ID is { } id && ent.Comp.Sockets.ContainsKey(id) && Locked(ent))
            args.Cancelled = true;
    }

    private void OnEjectAttempt(Entity<ModsuitSocketsComponent> ent, ref ItemSlotEjectAttemptEvent args)
    {
        if (args.Slot.ID is not { } id || !ent.Comp.Sockets.ContainsKey(id))
            return;

        if (Locked(ent) || id == "mod_chest" &&
            TryComp<StorageComponent>(ent, out var storage) && storage.StoredItems.Count > 0)
            args.Cancelled = true;
    }

    private void OnSpeed(Entity<ModsuitControllerComponent> ent, ref InventoryRelayedEvent<RefreshMovementSpeedModifiersEvent> args)
    {
        args.Args.ModifySpeed(ent.Comp.Speed * ent.Comp.ShieldSpeed);
    }

    private void OnGloveReload(Entity<ModsuitSocketsComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !ent.Comp.Sockets.TryGetValue("mod_gloves", out var slot) ||
            slot.Item is not { } weapon || !HasComp<BallisticAmmoProviderComponent>(weapon) ||
            !_inventory.TryGetSlotEntity(args.User, "gloves", out var gloves) || gloves != ent.Owner)
            return;

        // Forward the same events used for a loose gun. The provider owns caliber, capacity and fill time.
        if (HasComp<CartridgeAmmoComponent>(args.Used))
        {
            var load = new InteractUsingEvent(args.User, args.Used, weapon, args.ClickLocation);
            RaiseLocalEvent(weapon, load);
            args.Handled = load.Handled;
        }
        else if (TryComp<BallisticAmmoProviderComponent>(args.Used, out var box) && box.MayTransfer)
        {
            var fill = new AfterInteractEvent(args.User, args.Used, weapon, args.ClickLocation, true);
            RaiseLocalEvent(args.Used, fill);
            args.Handled = fill.Handled;
        }
    }

    private void OnShot(Entity<ModsuitModuleComponent> ent, ref ShotAttemptedEvent args)
    {
        if (!_inventory.TryGetSlotEntity(args.User, "gloves", out var gloves) ||
            !TryComp<ModsuitSocketsComponent>(gloves, out var mount) || mount.ActiveGun != ent.Owner ||
            Transform(ent).ParentUid != gloves)
            args.Cancel();
    }
}
