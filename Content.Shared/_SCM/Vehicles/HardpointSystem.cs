/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Diagnostics.CodeAnalysis;
using Content.Shared._SCM.Vehicles.Components;
// SCM-start
using Content.Shared.Damage;
using Content.Shared.Explosion;
using Content.Shared.Weapons.Ranged.Events;
// SCM-end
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

namespace Content.Shared._SCM.Vehicles;

public sealed partial class HardpointSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private VehicleSeatsSystem _seats = default!; // SCM
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private DamageableSystem _damageable = default!; // SCM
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
        // SCM-start
        SubscribeLocalEvent<HardpointSlotsComponent, ContainerIsRemovingAttemptEvent>(OnRemoveAttempt);
        SubscribeLocalEvent<HardpointSlotsComponent, DamageModifyEvent>(OnHullDamageModify);
        SubscribeLocalEvent<HardpointSlotsComponent, GetExplosionResistanceEvent>(OnExplosion);
        SubscribeLocalEvent<HardpointSlotsComponent, DamageChangedEvent>(OnHullDamage);
        SubscribeLocalEvent<HardpointItemComponent, GunRefreshModifiersEvent>(OnGunModifiers);
        SubscribeLocalEvent<HardpointItemComponent, ExaminedEvent>(OnModuleExamined);
        // SCM-end
    }

    // -- Список слотов кэшируется: его каждый тик спрашивает движение и каждый кадр отрисовка башни
    private void OnContainerChanged<T>(Entity<HardpointSlotsComponent> ent, ref T args) where T : ContainerModifiedMessage
    {
        // SCM-start
        if (!HasSlot(ent.Comp, args.Container.ID))
            return;

        if (_net.IsServer && args is EntRemovedFromContainerMessage && !TerminatingOrDeleted(args.Entity))
            RefreshGuns(args.Entity);
        // SCM-end

        var uid = ent.Owner;
        while (TryComp<HardpointSlotsComponent>(uid, out var comp))
        {
            comp.SlotCache = null;
            // SCM-start
            if (TryComp<GridVehicleMoverComponent>(uid, out var mover))
            {
                comp.PlowTarget = null;
                comp.ActivePlowMultiplier = 1f;
                mover.ModuleSpeedMultiplier = 1f;
                mover.ModuleAccelerationMultiplier = 1f;
                foreach (var (_, _, item) in EnumerateSlots(uid))
                {
                    if (!TryComp<HardpointItemComponent>(item, out var module))
                        continue;

                    mover.ModuleSpeedMultiplier *= module.SpeedMultiplier;
                    mover.ModuleAccelerationMultiplier *= module.AccelerationMultiplier;
                    if (module.Type is HardpointType.Armor or HardpointType.Support && module.StructureDamageMultiplier > 1f)
                        comp.ActivePlowMultiplier = module.StructureDamageMultiplier * comp.PlowMultiplier;
                }

                if (_net.IsServer)
                    RefreshGuns(uid);
            }
            // SCM-end
            var ev = new HardpointsChangedEvent();
            RaiseLocalEvent(uid, ref ev);
            uid = Transform(uid).ParentUid;
        }
    }

    // SCM-start
    private static bool HasSlot(HardpointSlotsComponent holder, string id)
    {
        foreach (var slot in holder.Slots)
        {
            if (slot.Id == id)
                return true;
        }

        return false;
    }

    private void RefreshGuns(EntityUid holder)
    {
        if (TryComp<GunComponent>(holder, out var detached))
            _gun.RefreshModifiers((holder, detached));

        foreach (var (_, _, item) in EnumerateSlots(holder))
        {
            if (item is { } uid && TryComp<GunComponent>(uid, out var gun))
                _gun.RefreshModifiers((uid, gun));
        }
    }

    private void OnGunModifiers(Entity<HardpointItemComponent> ent, ref GunRefreshModifiersEvent args)
    {
        if (args.Gun.Owner != ent.Owner || ent.Comp.Type is not (HardpointType.Cannon or HardpointType.Launcher))
            return;

        var uid = ent.Owner;
        while (_container.TryGetContainingContainer(uid, out var mount) &&
               TryComp<HardpointSlotsComponent>(mount.Owner, out var holder) &&
               HasSlot(holder, mount.ID))
        {
            uid = mount.Owner;
            if (TryComp<HardpointItemComponent>(GetSlotItem(uid, "support"), out var support))
                args.FireRate *= support.FireRateMultiplier;
        }
    }

    private void OnHullDamageModify(EntityUid uid, HardpointSlotsComponent comp, DamageModifyEvent args)
    {
        if (!args.Damage.AnyPositive())
            return;

        foreach (var (_, slot, item) in EnumerateSlots(uid))
        {
            if (slot.Type is not (HardpointType.Armor or HardpointType.Wheel) ||
                item is not { } module || EntityManager.IsQueuedForDeletion(module) ||
                !TryComp<HardpointItemComponent>(module, out var part) || part.ArmorModifiers is not { } modifiers)
                continue;

            args.Damage = DamageSpecifier.ApplyModifierSet(args.Damage,
                DamageSpecifier.PenetrateArmor(modifiers, args.ArmorPenetration));
        }
    }

    private void OnExplosion(Entity<HardpointSlotsComponent> ent, ref GetExplosionResistanceEvent args)
    {
        if (GetSlotItem(ent, "armor") is { } uid && !EntityManager.IsQueuedForDeletion(uid) &&
            TryComp<HardpointItemComponent>(uid, out var armor))
            args.DamageCoefficient *= armor.ExplosionCoefficient;
    }

    private void OnHullDamage(Entity<HardpointSlotsComponent> ent, ref DamageChangedEvent args)
    {
        if (_net.IsClient || !args.DamageIncreased || args.DamageDelta is not { } delta)
            return;

        // Износ только от прошедшего через щит и броню урона. Ремонт корпуса не восстанавливает модули.
        var amount = 0f;
        foreach (var value in delta.DamageDict.Values)
            amount += MathF.Max(0f, value.Float());

        foreach (var (_, _, item) in EnumerateSlots(ent))
        {
            if (item is not { } uid || !TryComp<HardpointItemComponent>(uid, out var module) ||
                module.WearFraction <= 0f || EntityManager.IsQueuedForDeletion(uid))
                continue;

            var wear = new DamageSpecifier();
            wear.DamageDict["Structural"] = amount * module.WearFraction;
            _damageable.TryChangeDamage(uid, wear, true, origin: args.Origin, ignoreGlobalModifiers: true);
        }
    }

    private string? ModuleCondition(EntityUid item)
    {
        if (!TryComp<DamageableComponent>(item, out var damage) ||
            damage.HealthBarThreshold is not { } max || max <= 0)
            return null;

        var percent = (int) MathF.Ceiling(Math.Clamp(1f - damage.TotalDamage.Float() / max.Float(), 0f, 1f) * 100f);
        return Loc.GetString("scm-hardpoint-condition", ("percent", percent));
    }

    private void OnModuleExamined(Entity<HardpointItemComponent> ent, ref ExaminedEvent args)
    {
        if (args.IsInDetailsRange && ModuleCondition(ent) is { } condition)
            args.PushMarkup(condition);
    }
    // SCM-end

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

        // SCM-start
        if (ent.Comp.Loadout == null)
            return;

        foreach (var (id, proto) in ent.Comp.Loadout)
        {
            foreach (var (holder, slot, installed) in EnumerateSlots(ent))
            {
                if (slot.Id != id || installed != null)
                    continue;

                var container = _container.EnsureContainer<ContainerSlot>(holder, id);
                var item = Spawn(proto, coords);
                if (!TryComp<HardpointItemComponent>(item, out var module) || !Fits(holder, slot, module) ||
                    !_container.Insert(item, container))
                {
                    Log.Error($"Failed to mount {proto} in {id} on {ToPrettyString(ent)}");
                    QueueDel(item);
                }

                break;
            }
        }
        // SCM-end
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
        foreach (var (_, slot, item) in EnumerateSlots(vehicle))
        {
            if (slot.Type is HardpointType.Armor or HardpointType.Support) // SCM
                continue;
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

    // SCM-start
    private bool Fits(EntityUid holder, HardpointSlot slot, HardpointItemComponent item)
    {
        return slot.Type == item.Type &&
               TryComp<HardpointSlotsComponent>(holder, out var parent) &&
               (parent.Family == item.Family || item.AdditionalFamilies.Contains(parent.Family));
    }
    // SCM-end

    private bool TryFindFreeSlot(EntityUid vehicle, HardpointItemComponent item, out EntityUid holder, out HardpointSlot slot)
    {
        foreach (var (h, s, contained) in EnumerateSlots(vehicle))
        {
            if (contained != null || !Fits(h, s, item)) // SCM
                continue;

            holder = h;
            slot = s;
            return true;
        }

        holder = default;
        slot = default!;
        return false;
    }

    // SCM-start
    private bool AccessDisabled(EntityUid holder)
    {
        // У пушки держатель - башня. Идём к корпусу только через крепления, минуя багажник.
        while (_container.TryGetContainingContainer(holder, out var mount) &&
               TryComp<HardpointSlotsComponent>(mount.Owner, out var parent) && HasSlot(parent, mount.ID))
        {
            holder = mount.Owner;
        }

        return TryComp<VehicleSeatsComponent>(holder, out var seats) && seats.AccessDisabled;
    }

    private void OnRemoveAttempt(Entity<HardpointSlotsComponent> ent, ref ContainerIsRemovingAttemptEvent args)
    {
        if (HasSlot(ent.Comp, args.Container.ID) && AccessDisabled(ent))
            args.Cancel();
    }
    // SCM-end

    private void OnInteractUsing(Entity<HardpointSlotsComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || AccessDisabled(ent)) // SCM
            return;

        if (TryComp<VehicleAmmoBoxComponent>(args.Used, out var box))
        {
            args.Handled = true;
            // SCM-start
            if (box.Amount <= 0)
                return;

            EntityUid weapon;
            if (TryFindAmmoTarget(ent, box, out var target))
                weapon = target.Owner;
            else if (_shells.TryFindShellTarget(ent, box.AmmoType, out var magazine, out _))
                weapon = magazine.Owner;
            else
            {
                _popup.PopupClient(Loc.GetString("scm-vehicle-ammo-no-weapon"), ent, args.User);
                return;
            }

            var load = new VehicleAmmoLoadDoAfterEvent { Weapon = GetNetEntity(weapon) };
            _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, box.LoadDelay, load, ent, ent, args.Used)
            {
                BreakOnMove = true,
                NeedHand = true,
            });
            // SCM-end
            return;
        }

        if (!TryComp<HardpointItemComponent>(args.Used, out var item))
            return;

        args.Handled = true;
        if (!TryFindFreeSlot(ent, item, out var holder, out var slot))
        {
            _popup.PopupClient(Loc.GetString("scm-hardpoint-no-slot", ("item", args.Used)), ent, args.User);
            return;
        }

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, slot.InsertDelay,
            new HardpointInstallDoAfterEvent(GetNetEntity(holder), slot.Id), ent, ent, args.Used)
        {
            BreakOnMove = true,
            NeedHand = true,
        });
    }

    // SCM-start
    // A turret can be removed or replaced while the mechanic is working.
    private ContainerSlot? ResolveMount(EntityUid target, NetEntity holder, string slotId)
    {
        if (AccessDisabled(target) || !TryGetEntity(holder, out var owner))
            return null;

        foreach (var (current, slot, _) in EnumerateSlots(target))
        {
            if (current == owner && slot.Id == slotId && _container.TryGetContainer(current, slotId, out var container))
                return container as ContainerSlot;
        }

        return null;
    }
    // SCM-end

    private void OnInstallDoAfter(Entity<HardpointSlotsComponent> ent, ref HardpointInstallDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Used is not { } used)
            return;

        args.Handled = true;
        if (EntityManager.IsQueuedForDeletion(used) ||
            ResolveMount(ent, args.Holder, args.Slot) is not { ContainedEntity: null } container) // SCM
            return;

        if (_container.Insert(used, container))
            _popup.PopupClient(Loc.GetString("scm-hardpoint-installed", ("item", used)), ent, args.User);
    }

    private void OnGetVerbs(Entity<HardpointSlotsComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Using is not { } tool || !_tool.HasQuality(tool, PryingQuality))
            return;

        if (AccessDisabled(ent) || TryComp<VehicleOccupantComponent>(args.User, out var occupant) && occupant.Vehicle == ent.Owner) // SCM
            return;

        var user = args.User;
        foreach (var (holder, slot, item) in EnumerateSlots(ent))
        {
            if (item is not { } installed)
                continue;

            var holderNet = GetNetEntity(holder);
            var itemNet = GetNetEntity(installed); // SCM
            var slotId = slot.Id;
            args.Verbs.Add(new AlternativeVerb
            {
                Text = Loc.GetString("scm-hardpoint-verb-remove", ("item", installed)),
                Priority = -10,
                Act = () =>
                {
                    _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, RemoveDelay,
                        new HardpointRemoveDoAfterEvent(holderNet, slotId, itemNet), ent, ent, tool) // SCM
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
        // SCM-start
        if (ResolveMount(ent, args.Holder, args.Slot) is not { ContainedEntity: { } item } container ||
            GetNetEntity(item) != args.Item || EntityManager.IsQueuedForDeletion(item) || !_container.Remove(item, container))
        {
            return;
        }
        // SCM-end

        _hands.PickupOrDrop(args.User, item);
        _popup.PopupClient(Loc.GetString("scm-hardpoint-removed", ("item", item)), ent, args.User);
    }

    private bool TryFindAmmoTarget(EntityUid vehicle, VehicleAmmoBoxComponent box,
        out Entity<BallisticAmmoProviderComponent> target, EntityUid? expected = null) // SCM
    {
        foreach (var (_, _, item) in EnumerateSlots(vehicle))
        {
            if (expected != null && item != expected) // SCM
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
        if (args.Handled || args.Cancelled || args.Used is not { } used || AccessDisabled(ent) || // SCM
            !TryComp<VehicleAmmoBoxComponent>(used, out var box) || box.Amount <= 0 ||
            !TryGetEntity(args.Weapon, out var weapon) || EntityManager.IsQueuedForDeletion(weapon.Value)) // SCM
        {
            return;
        }

        // SCM-start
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
        // SCM-end

        args.Handled = true;
        if (loaded <= 0)
            return;

        box.Amount -= loaded;
        Dirty(used, box);

        _seats.MarkCabinSound(ent, _audio.PlayPredicted(box.LoadSound, ent, args.User)?.Entity); // SCM
        _popup.PopupClient(Loc.GetString("scm-vehicle-ammo-loaded", ("amount", loaded), ("weapon", weapon.Value)), ent, args.User); // SCM

        if (box.Amount <= 0 && _net.IsServer)
            QueueDel(used);
    }

    private void OnAmmoBoxExamined(Entity<VehicleAmmoBoxComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("scm-vehicle-ammo-box-examine", ("amount", ent.Comp.Amount)));
    }

    private void OnExamined(Entity<HardpointSlotsComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || HasComp<HardpointItemComponent>(ent))
            return;

        using (args.PushGroup(nameof(HardpointSystem)))
        {
            foreach (var (_, slot, item) in EnumerateSlots(ent))
            {
                var slotName = Loc.GetString($"scm-hardpoint-type-{slot.Type.ToString().ToLowerInvariant()}");
                if (item is not { } installed)
                {
                    args.PushMarkup(Loc.GetString("scm-hardpoint-examine-empty", ("slot", slotName)));
                    continue;
                }

                var ammo = TryComp<BallisticAmmoProviderComponent>(installed, out var ballistic)
                    ? Loc.GetString("scm-hardpoint-examine-ammo", ("count", ballistic.Count), ("capacity", ballistic.Capacity))
                    : TryComp<VehicleShellMagazineComponent>(installed, out var mag)
                        ? Loc.GetString("scm-hardpoint-examine-shells", ("shells", _shells.GetSummary(mag)))
                        : ModuleCondition(installed) is { } condition ? $" ({condition})" : string.Empty; // SCM

                args.PushMarkup(Loc.GetString("scm-hardpoint-examine-installed", ("slot", slotName), ("item", installed), ("ammo", ammo)));
            }
        }
    }
}
