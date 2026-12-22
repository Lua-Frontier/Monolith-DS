/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Diagnostics.CodeAnalysis;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Tools.Systems;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Network;

namespace Content.Shared._LuaM.Vehicles;

public sealed partial class HardpointSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private VehicleSeatsSystem _seats = default!; // LuaM
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedToolSystem _tool = default!;
    [Dependency] private VehicleShellSystem _shells = default!;

    private const string PryingQuality = "Prying";
    private const float RemoveDelay = 3f;

    private static readonly List<(EntityUid Holder, HardpointSlot Slot, EntityUid? Item)> NoSlots = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HardpointSlotsComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<HardpointSlotsComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<HardpointSlotsComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<HardpointSlotsComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
        SubscribeLocalEvent<HardpointSlotsComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<VehicleAmmoBoxComponent, ExaminedEvent>(OnAmmoBoxExamined);
        SubscribeLocalEvent<HardpointSlotsComponent, HardpointInstallDoAfterEvent>(OnInstallDoAfter);
        SubscribeLocalEvent<HardpointSlotsComponent, HardpointRemoveDoAfterEvent>(OnRemoveDoAfter);
        SubscribeLocalEvent<HardpointSlotsComponent, VehicleAmmoLoadDoAfterEvent>(OnAmmoDoAfter);
        SubscribeLocalEvent<HardpointSlotsComponent, VehicleCanMoveEvent>(OnCanMove);
        SubscribeLocalEvent<HardpointSlotsComponent, EntInsertedIntoContainerMessage>(OnContainerChanged);
        SubscribeLocalEvent<HardpointSlotsComponent, EntRemovedFromContainerMessage>(OnContainerChanged);
    }

    // -- Список слотов кэшируется: его каждый тик спрашивает движение и каждый кадр отрисовка башни
    private void OnContainerChanged<T>(Entity<HardpointSlotsComponent> ent, ref T args) where T : ContainerModifiedMessage
    {
        var uid = ent.Owner;
        while (TryComp<HardpointSlotsComponent>(uid, out var comp))
        {
            comp.SlotCache = null;
            var ev = new HardpointsChangedEvent();
            RaiseLocalEvent(uid, ref ev);
            uid = Transform(uid).ParentUid;
        }
    }

    private void OnInit(Entity<HardpointSlotsComponent> ent, ref ComponentInit args)
    {
        foreach (var slot in ent.Comp.Slots)
        {
            _container.EnsureContainer<ContainerSlot>(ent, slot.Id);
        }
    }

    private void OnMapInit(Entity<HardpointSlotsComponent> ent, ref MapInitEvent args)
    {
        if (_net.IsClient)
            return;

        var coords = Transform(ent).Coordinates;
        foreach (var slot in ent.Comp.Slots)
        {
            if (slot.StartingItem is not { } proto)
                continue;

            var container = _container.EnsureContainer<ContainerSlot>(ent, slot.Id);
            if (container.ContainedEntity != null)
                continue;

            var item = Spawn(proto, coords);
            if (!_container.Insert(item, container))
                QueueDel(item);
        }
    }

    public List<(EntityUid Holder, HardpointSlot Slot, EntityUid? Item)> EnumerateSlots(EntityUid holder)
    {
        if (!TryComp<HardpointSlotsComponent>(holder, out var comp))
            return NoSlots;

        if (comp.SlotCache != null)
            return comp.SlotCache;

        var slots = new List<(EntityUid Holder, HardpointSlot Slot, EntityUid? Item)>();
        CollectSlots(holder, comp, slots);
        comp.SlotCache = slots;
        return slots;
    }

    private void CollectSlots(EntityUid holder, HardpointSlotsComponent comp, List<(EntityUid Holder, HardpointSlot Slot, EntityUid? Item)> slots)
    {
        foreach (var slot in comp.Slots)
        {
            var item = GetSlotItem(holder, slot.Id);
            slots.Add((holder, slot, item));

            if (item is { } inner && TryComp<HardpointSlotsComponent>(inner, out var innerComp))
                CollectSlots(inner, innerComp, slots);
        }
    }

    public EntityUid? GetSlotItem(EntityUid holder, string slot)
    {
        return _container.TryGetContainer(holder, slot, out var container) && container is ContainerSlot cs
            ? cs.ContainedEntity
            : null;
    }

    public bool TryGetWeapon(EntityUid vehicle, HardpointType type, [NotNullWhen(true)] out EntityUid? weapon, [NotNullWhen(true)] out GunComponent? gun)
    {
        foreach (var (_, _, item) in EnumerateSlots(vehicle))
        {
            if (!TryComp<HardpointItemComponent>(item, out var hardpoint) || hardpoint.Type != type ||
                !TryComp(item, out gun))
            {
                continue;
            }

            weapon = item;
            return true;
        }

        weapon = null;
        gun = null;
        return false;
    }

    public bool HasRequiredWheels(EntityUid vehicle)
    {
        foreach (var (_, slot, item) in EnumerateSlots(vehicle))
        {
            if (slot.Type == HardpointType.Wheel && item == null)
                return false;
        }

        return true;
    }

    public float GetStructureDamageMultiplier(EntityUid vehicle)
    {
        var multiplier = 1f;
        foreach (var (_, _, item) in EnumerateSlots(vehicle))
        {
            if (TryComp<HardpointItemComponent>(item, out var hardpoint))
                multiplier *= hardpoint.StructureDamageMultiplier;
        }

        return multiplier;
    }

    public float GetSpotlightMultiplier(EntityUid vehicle)
    {
        var multiplier = 1f;
        foreach (var (_, _, item) in EnumerateSlots(vehicle))
        {
            if (TryComp<HardpointItemComponent>(item, out var hardpoint))
                multiplier *= hardpoint.SpotlightRadiusMultiplier;
        }

        return multiplier;
    }

    private void OnCanMove(Entity<HardpointSlotsComponent> ent, ref VehicleCanMoveEvent args)
    {
        if (!HasRequiredWheels(ent))
            args.Cancelled = true;
    }

    private bool TryFindFreeSlot(EntityUid vehicle, HardpointItemComponent item, out EntityUid holder, out HardpointSlot slot)
    {
        foreach (var (h, s, contained) in EnumerateSlots(vehicle))
        {
            if (contained != null || s.Type != item.Type ||
                !TryComp<HardpointSlotsComponent>(h, out var holderComp) || holderComp.Family != item.Family)
            {
                continue;
            }

            holder = h;
            slot = s;
            return true;
        }

        holder = default;
        slot = default!;
        return false;
    }

    private void OnInteractUsing(Entity<HardpointSlotsComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (TryComp<VehicleAmmoBoxComponent>(args.Used, out var box))
        {
            args.Handled = true;
            // LuaM-start
            if (box.Amount <= 0)
                return;

            EntityUid weapon;
            if (TryFindAmmoTarget(ent, box, out var target))
                weapon = target.Owner;
            else if (_shells.TryFindShellTarget(ent, box.AmmoType, out var magazine, out _))
                weapon = magazine.Owner;
            else
            {
                _popup.PopupClient(Loc.GetString("luam-vehicle-ammo-no-weapon"), ent, args.User);
                return;
            }

            var load = new VehicleAmmoLoadDoAfterEvent { Weapon = GetNetEntity(weapon) };
            _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, box.LoadDelay, load, ent, ent, args.Used)
            {
                BreakOnMove = true,
                NeedHand = true,
            });
            // LuaM-end
            return;
        }

        if (!TryComp<HardpointItemComponent>(args.Used, out var item))
            return;

        args.Handled = true;
        if (!TryFindFreeSlot(ent, item, out var holder, out var slot))
        {
            _popup.PopupClient(Loc.GetString("luam-hardpoint-no-slot", ("item", args.Used)), ent, args.User);
            return;
        }

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, slot.InsertDelay,
            new HardpointInstallDoAfterEvent(GetNetEntity(holder), slot.Id), ent, ent, args.Used)
        {
            BreakOnMove = true,
            NeedHand = true,
        });
    }

    // LuaM-start
    // A turret can be removed or replaced while the mechanic is working.
    private ContainerSlot? ResolveMount(EntityUid target, NetEntity holder, string slotId)
    {
        if (!TryGetEntity(holder, out var owner))
            return null;

        foreach (var (current, slot, _) in EnumerateSlots(target))
        {
            if (current == owner && slot.Id == slotId && _container.TryGetContainer(current, slotId, out var container))
                return container as ContainerSlot;
        }

        return null;
    }
    // LuaM-end

    private void OnInstallDoAfter(Entity<HardpointSlotsComponent> ent, ref HardpointInstallDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Used is not { } used)
            return;

        args.Handled = true;
        if (ResolveMount(ent, args.Holder, args.Slot) is not { ContainedEntity: null } container) // LuaM
            return;

        if (_container.Insert(used, container))
            _popup.PopupClient(Loc.GetString("luam-hardpoint-installed", ("item", used)), ent, args.User);
    }

    private void OnGetVerbs(Entity<HardpointSlotsComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Using is not { } tool || !_tool.HasQuality(tool, PryingQuality))
            return;

        if (TryComp<VehicleOccupantComponent>(args.User, out var occupant) && occupant.Vehicle == ent.Owner)
            return;

        var user = args.User;
        foreach (var (holder, slot, item) in EnumerateSlots(ent))
        {
            if (item is not { } installed)
                continue;

            var holderNet = GetNetEntity(holder);
            var itemNet = GetNetEntity(installed); // LuaM
            var slotId = slot.Id;
            args.Verbs.Add(new AlternativeVerb
            {
                Text = Loc.GetString("luam-hardpoint-verb-remove", ("item", installed)),
                Priority = -10,
                Act = () =>
                {
                    _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, RemoveDelay,
                        new HardpointRemoveDoAfterEvent(holderNet, slotId, itemNet), ent, ent, tool) // LuaM
                    {
                        BreakOnMove = true,
                        NeedHand = true,
                    });
                },
            });
        }
    }

    private void OnRemoveDoAfter(Entity<HardpointSlotsComponent> ent, ref HardpointRemoveDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled)
            return;

        args.Handled = true;
        // LuaM-start
        if (ResolveMount(ent, args.Holder, args.Slot) is not { ContainedEntity: { } item } container ||
            GetNetEntity(item) != args.Item || !_container.Remove(item, container))
        {
            return;
        }
        // LuaM-end

        _hands.PickupOrDrop(args.User, item);
        _popup.PopupClient(Loc.GetString("luam-hardpoint-removed", ("item", item)), ent, args.User);
    }

    private bool TryFindAmmoTarget(EntityUid vehicle, VehicleAmmoBoxComponent box,
        out Entity<BallisticAmmoProviderComponent> target, EntityUid? expected = null) // LuaM
    {
        foreach (var (_, _, item) in EnumerateSlots(vehicle))
        {
            if (expected != null && item != expected) // LuaM
                continue;

            if (!TryComp<HardpointItemComponent>(item, out var hardpoint) || hardpoint.AmmoType != box.AmmoType ||
                !TryComp<BallisticAmmoProviderComponent>(item, out var ballistic) ||
                ballistic.Count >= ballistic.Capacity)
            {
                continue;
            }

            target = (item.Value, ballistic);
            return true;
        }

        target = default;
        return false;
    }

    private void OnAmmoDoAfter(Entity<HardpointSlotsComponent> ent, ref VehicleAmmoLoadDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Used is not { } used ||
            !TryComp<VehicleAmmoBoxComponent>(used, out var box) || box.Amount <= 0 ||
            !TryGetEntity(args.Weapon, out var weapon) || EntityManager.IsQueuedForDeletion(weapon.Value)) // LuaM
        {
            return;
        }

        // LuaM-start
        // Перепроверяем место и тип боеприпасов только у прежнего орудия на этой машине.
        int loaded;
        if (TryFindAmmoTarget(ent, box, out var target, weapon))
        {
            loaded = Math.Min(target.Comp.Capacity - target.Comp.Count, box.Amount);
            _gun.SetBallisticUnspawned(target, target.Comp.UnspawnedCount + loaded);
        }
        else if (_shells.TryFindShellTarget(ent, box.AmmoType, out var mag, out var index) && mag.Owner == weapon)
        {
            loaded = _shells.AddShells(mag, index, box.Amount);
        }
        else
        {
            return;
        }
        // LuaM-end

        args.Handled = true;
        if (loaded <= 0)
            return;

        box.Amount -= loaded;
        Dirty(used, box);

        _seats.MarkCabinSound(ent, _audio.PlayPredicted(box.LoadSound, ent, args.User)?.Entity); // LuaM
        _popup.PopupClient(Loc.GetString("luam-vehicle-ammo-loaded", ("amount", loaded), ("weapon", weapon.Value)), ent, args.User); // LuaM

        if (box.Amount <= 0 && _net.IsServer)
            QueueDel(used);
    }

    private void OnAmmoBoxExamined(Entity<VehicleAmmoBoxComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("luam-vehicle-ammo-box-examine", ("amount", ent.Comp.Amount)));
    }

    private void OnExamined(Entity<HardpointSlotsComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || HasComp<HardpointItemComponent>(ent))
            return;

        using (args.PushGroup(nameof(HardpointSystem)))
        {
            foreach (var (_, slot, item) in EnumerateSlots(ent))
            {
                var slotName = Loc.GetString($"luam-hardpoint-type-{slot.Type.ToString().ToLowerInvariant()}");
                if (item is not { } installed)
                {
                    args.PushMarkup(Loc.GetString("luam-hardpoint-examine-empty", ("slot", slotName)));
                    continue;
                }

                var ammo = TryComp<BallisticAmmoProviderComponent>(installed, out var ballistic)
                    ? Loc.GetString("luam-hardpoint-examine-ammo", ("count", ballistic.Count), ("capacity", ballistic.Capacity))
                    : TryComp<VehicleShellMagazineComponent>(installed, out var mag)
                        ? Loc.GetString("luam-hardpoint-examine-shells", ("shells", _shells.GetSummary(mag)))
                        : string.Empty;

                args.PushMarkup(Loc.GetString("luam-hardpoint-examine-installed", ("slot", slotName), ("item", installed), ("ammo", ammo)));
            }
        }
    }
}
