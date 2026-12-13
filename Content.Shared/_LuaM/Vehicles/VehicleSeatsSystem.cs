/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared._LuaM.Buckle;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Actions;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Examine;
using Content.Shared.Strip;
using Content.Shared.Strip.Components;
using Content.Shared.Hands.Components;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction.Components;
using Content.Shared.Interaction.Events;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Projectiles;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._LuaM.Vehicles;

public sealed partial class VehicleSeatsSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedContentEyeSystem _eye = default!;
    [Dependency] private VehicleEngineSystem _engine = default!;
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedVirtualItemSystem _virtualItem = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VehicleSeatsComponent, StrapAttemptEvent>(OnStrapAttempt);
        SubscribeLocalEvent<VehicleSeatsComponent, StrappedEvent>(OnStrapped);
        SubscribeLocalEvent<VehicleSeatsComponent, UnstrappedEvent>(OnUnstrapped);
        SubscribeLocalEvent<VehicleSeatsComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
        SubscribeLocalEvent<VehicleSeatsComponent, PreventCollideEvent>(OnVehiclePreventCollide);
        SubscribeLocalEvent<VehicleSeatsComponent, UnstrapAttemptEvent>(OnUnstrapAttempt);
        SubscribeLocalEvent<VehicleSeatsComponent, VehicleLockActionEvent>(OnLockAction);
        SubscribeLocalEvent<VehicleSeatsComponent, ExaminedEvent>(OnSeatsExamined);
        SubscribeLocalEvent<VehicleSeatsComponent, HardpointsChangedEvent>(OnHardpointsChanged);
        SubscribeLocalEvent<VehicleOccupantComponent, GetVerbsEvent<AlternativeVerb>>(OnOccupantGetVerbs);
        SubscribeLocalEvent<VehicleOccupantComponent, MobStateChangedEvent>(OnOccupantMobStateChanged);

        SubscribeLocalEvent<VehicleOccupantComponent, PreventCollideEvent>(OnOccupantPreventCollide);
        SubscribeLocalEvent<VehicleOccupantComponent, StripAccessAttemptEvent>(OnStripAccess);
        SubscribeLocalEvent<VehicleOccupantComponent, BoundUserInterfaceCheckRangeEvent>(OnUiRange);
        SubscribeLocalEvent<VehicleOccupantComponent, AttackAttemptEvent>(OnOccupantAttackAttempt);
        SubscribeLocalEvent<VehicleOccupantComponent, GetMeleeWeaponEvent>(OnOccupantGetMeleeWeapon);
    }

    // LuaM-start
    private void OnStripAccess(Entity<VehicleOccupantComponent> ent, ref StripAccessAttemptEvent args)
    {
        if (!IsAboard(ent.Comp.Vehicle, args.User))
            args.Cancelled = true;
    }

    private void OnUiRange(Entity<VehicleOccupantComponent> ent, ref BoundUserInterfaceCheckRangeEvent args)
    {
        if (args.UiKey is StrippingUiKey.Key && !IsAboard(ent.Comp.Vehicle, args.Actor))
            args.Result = BoundUserInterfaceRangeResult.Fail;
    }
    // LuaM-end

    private void OnStrapAttempt(Entity<VehicleSeatsComponent> ent, ref StrapAttemptEvent args)
    {
        // LuaM-start
        if (_net.IsClient || !TryComp<StrapSlotsComponent>(ent, out var slots) ||
            args.Strap.Comp.BuckledEntities.Count >= slots.Offsets.Count ||
            slots.Requested.TryGetValue(args.Buckle.Owner, out var seat) && !IsSeatFree(ent, seat))
        {
            args.Cancelled = true;
            return;
        }

        // LuaM-end
        if (!ent.Comp.Locked)
            return;

        args.Cancelled = true;
        if (args.Popup && args.User is { } user)
            _popup.PopupEntity(Loc.GetString("luam-vehicle-doors-locked-cannot-enter"), ent, user, PopupType.SmallCaution);
    }

    private static bool IsCrew(VehicleSeatsComponent seats, EntityUid user)
    {
        return seats.Driver == user || seats.Gunner == user;
    }

    private void OnLockAction(Entity<VehicleSeatsComponent> ent, ref VehicleLockActionEvent args)
    {
        if (args.Handled || !ent.Comp.Lockable || !IsCrew(ent.Comp, args.Performer))
            return;

        args.Handled = true;
        ent.Comp.Locked = !ent.Comp.Locked;
        Dirty(ent);

        if (ent.Comp.Driver is { } driver)
            SetLockToggled(ent, driver);

        if (ent.Comp.Gunner is { } gunner && gunner != ent.Comp.Driver)
            SetLockToggled(ent, gunner);

        _audio.PlayPredicted(ent.Comp.Locked ? ent.Comp.LockSound : ent.Comp.UnlockSound, ent, args.Performer);
        _popup.PopupClient(Loc.GetString(ent.Comp.Locked ? "luam-vehicle-doors-locked" : "luam-vehicle-doors-unlocked"), ent, args.Performer);
    }

    private void SetLockToggled(Entity<VehicleSeatsComponent> ent, EntityUid crew)
    {
        foreach (var (action, comp) in _actions.GetActions(crew))
        {
            if (comp.Container == ent.Owner && comp is InstantActionComponent { Event: VehicleLockActionEvent })
                _actions.SetToggled(action, ent.Comp.Locked);
        }
    }

    // -- Без дееспособного водителя и стрелка двери открываются сами, иначе машину уже никто не отопрёт
    private void ReleaseLockIfNoCrew(Entity<VehicleSeatsComponent> ent)
    {
        if (_net.IsClient || !ent.Comp.Locked || IsAbleCrew(ent.Comp.Driver) || IsAbleCrew(ent.Comp.Gunner))
            return;

        ent.Comp.Locked = false;
        Dirty(ent);

        if (ent.Comp.Driver is { } driver && !TerminatingOrDeleted(driver))
            SetLockToggled(ent, driver);

        if (ent.Comp.Gunner is { } gunner && gunner != ent.Comp.Driver && !TerminatingOrDeleted(gunner))
            SetLockToggled(ent, gunner);

        _audio.PlayPvs(ent.Comp.UnlockSound, ent);
    }

    private bool IsAbleCrew(EntityUid? crew)
    {
        return crew is { } uid && !TerminatingOrDeleted(uid) && !_mobState.IsIncapacitated(uid);
    }

    private void OnOccupantMobStateChanged(Entity<VehicleOccupantComponent> ent, ref MobStateChangedEvent args)
    {
        if (TryComp<VehicleSeatsComponent>(ent.Comp.Vehicle, out var seats) && IsCrew(seats, ent))
            ReleaseLockIfNoCrew((ent.Comp.Vehicle, seats));
    }

    private void OnSeatsExamined(Entity<VehicleSeatsComponent> ent, ref ExaminedEvent args)
    {
        if (ent.Comp.Locked)
            args.PushMarkup(Loc.GetString("luam-vehicle-examine-locked"));
    }

    // -- Водитель высаживает любого, стрелок — всех, кроме водителя
    private static bool CanEject(VehicleSeatsComponent seats, EntityUid user, EntityUid target)
    {
        if (user == target)
            return false;

        if (seats.Driver == user)
            return true;

        return seats.Gunner == user && seats.Driver != target;
    }

    private void AddEjectVerb(Entity<VehicleSeatsComponent> ent, EntityUid user, EntityUid target, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!CanEject(ent.Comp, user, target) ||
            !TryComp<BuckleComponent>(target, out var buckle) || buckle.BuckledTo != ent.Owner)
        {
            return;
        }

        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("luam-vehicle-verb-eject", ("target", Identity.Entity(target, EntityManager))),
            Category = VerbCategory.Unbuckle,
            Priority = -20,
            Act = () => Eject(ent, user, target),
        });
    }

    private void Eject(Entity<VehicleSeatsComponent> ent, EntityUid user, EntityUid target)
    {
        if (_net.IsClient || !CanEject(ent.Comp, user, target) ||
            !TryComp<BuckleComponent>(target, out var buckle) || buckle.BuckledTo != ent.Owner)
        {
            return;
        }

        _buckle.Unbuckle((target, buckle), null);
        if (buckle.Buckled)
            return;

        _popup.PopupEntity(Loc.GetString("luam-vehicle-ejected-you", ("vehicle", ent.Owner)), target, target, PopupType.MediumCaution);
        _popup.PopupEntity(Loc.GetString("luam-vehicle-ejected-other", ("target", Identity.Entity(target, EntityManager))), ent, user);
    }

    private void OnOccupantGetVerbs(Entity<VehicleOccupantComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (TryComp<VehicleSeatsComponent>(ent.Comp.Vehicle, out var seats))
            AddEjectVerb((ent.Comp.Vehicle, seats), args.User, ent, ref args);
    }

    private bool ShouldBlockAllHands(Entity<VehicleSeatsComponent> ent, VehicleSeatRole role)
    {
        return ent.Comp.BlockAllHands ||
               (role == VehicleSeatRole.Gunner || role == VehicleSeatRole.Driver && ent.Comp.DriverIsGunner) &&
               HasTurretWeapon(ent);
    }

    // -- Сняли или поставили оружие при сидящем стрелке: руки освобождаются или занимаются сразу, а не после пересадки
    private void OnHardpointsChanged(Entity<VehicleSeatsComponent> ent, ref HardpointsChangedEvent args)
    {
        if (_net.IsClient || ent.Comp.Gunner is not { } gunner || !TryComp<VehicleOccupantComponent>(gunner, out var occupant))
            return;

        var allHands = ShouldBlockAllHands(ent, occupant.Role);
        if (allHands == occupant.HandsBlocked)
            return;

        _virtualItem.DeleteInHandsMatching(gunner, ent);
        occupant.HandsBlocked = allHands;
        Dirty(gunner, occupant);

        if (allHands)
            BlockHands(ent, gunner, CompOrNull<HandsComponent>(gunner)?.Count ?? 0);
        else if (occupant.Role == VehicleSeatRole.Driver)
            BlockHands(ent, gunner, 1);
    }

    private void OnStrapped(Entity<VehicleSeatsComponent> ent, ref StrappedEvent args)
    {
        var occupant = args.Buckle.Owner;
        var seat = _buckle.GetSlotIndex(ent, Transform(occupant).LocalPosition);
        Seat(ent, occupant, seat);
    }

    private void OnUnstrapped(Entity<VehicleSeatsComponent> ent, ref UnstrappedEvent args)
    {
        Unseat(ent, args.Buckle.Owner);
        ReleaseLockIfNoCrew(ent);
    }

    private void Seat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        var role = ent.Comp.RoleAt(seat);

        // -- Без установленного оружия стрелок остаётся обычным пассажиром и стреляет из своего
        var allHands = ShouldBlockAllHands(ent, role);

        var comp = EnsureComp<VehicleOccupantComponent>(occupant);
        comp.Vehicle = ent;
        comp.Role = role;
        comp.Seat = seat;
        comp.HandsBlocked = allHands;
        Dirty(occupant, comp);
        _physics.RegenerateContacts(occupant);
        SetVehicleZoom(ent, occupant, comp);

        var handCount = CompOrNull<HandsComponent>(occupant)?.Count ?? 0;
        if (allHands)
            BlockHands(ent, occupant, handCount);
        else if (role == VehicleSeatRole.Driver)
            BlockHands(ent, occupant, 1);

        switch (role)
        {
            case VehicleSeatRole.Driver:
                ent.Comp.Driver = occupant;
                if (ent.Comp.DriverIsGunner)
                {
                    ent.Comp.Gunner = occupant;
                    AddActions(ent, occupant, ent.Comp.GunnerActions);
                }

                AddActions(ent, occupant, ent.Comp.DriverActions);
                break;
            case VehicleSeatRole.Gunner:
                ent.Comp.Gunner = occupant;
                AddActions(ent, occupant, ent.Comp.GunnerActions);
                break;
        }

        if (ent.Comp.Lockable && role is VehicleSeatRole.Driver or VehicleSeatRole.Gunner)
        {
            _actions.SetToggled(_actions.AddAction(occupant, ent.Comp.LockAction, ent), ent.Comp.Locked);
        }

        Dirty(ent);

        var ev = new VehicleSeatsChangedEvent(occupant, role, true);
        RaiseLocalEvent(ent, ref ev);
    }

    private void Unseat(Entity<VehicleSeatsComponent> ent, EntityUid occupant)
    {
        if (!TryComp<VehicleOccupantComponent>(occupant, out var comp) || comp.Vehicle != ent.Owner)
            return;

        var role = comp.Role;
        _actions.RemoveProvidedActions(occupant, ent);
        _virtualItem.DeleteInHandsMatching(occupant, ent);

        if (ent.Comp.Driver == occupant)
            ent.Comp.Driver = null;

        if (ent.Comp.Gunner == occupant)
            ent.Comp.Gunner = null;

        Dirty(ent);
        if (comp.PreviousMaxZoom is { } maxZoom)
            _eye.SetMaxZoom(occupant, maxZoom);

        _eye.ResetZoom(occupant);
        RemComp<VehicleOccupantComponent>(occupant);
        _physics.RegenerateContacts(occupant);

        var ev = new VehicleSeatsChangedEvent(occupant, role, false);
        RaiseLocalEvent(ent, ref ev);
    }

    private bool HasTurretWeapon(EntityUid vehicle)
    {
        return HasComp<VehicleTurretComponent>(vehicle) &&
               (_hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out _, out _) ||
                _hardpoints.TryGetWeapon(vehicle, HardpointType.Launcher, out _, out _));
    }

    // -- Предел зума поднимаем до машинного, иначе после ручного приближения отдалиться обратно уже нельзя
    private void SetVehicleZoom(Entity<VehicleSeatsComponent> ent, EntityUid occupant, VehicleOccupantComponent comp)
    {
        if (!TryComp<ContentEyeComponent>(occupant, out var eye))
            return;

        comp.PreviousMaxZoom ??= eye.MaxZoom;
        var max = Vector2.Max(comp.PreviousMaxZoom.Value, ent.Comp.Zoom);
        _eye.SetMaxZoom(occupant, max, eye);
        _eye.SetZoom(occupant, ent.Comp.Zoom, eye: eye);
    }

    // -- Водитель держит руль одной рукой и второй может стрелять, у стрелка заняты обе; выбросить блокировку нельзя
    private void BlockHands(EntityUid vehicle, EntityUid occupant, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (!_virtualItem.TrySpawnVirtualItemInHand(vehicle, occupant, out var item, dropOthers: true))
                break;

            EnsureComp<UnremoveableComponent>(item.Value);
        }
    }

    private void AddActions(EntityUid vehicle, EntityUid user, List<Robust.Shared.Prototypes.EntProtoId> actions)
    {
        foreach (var action in actions)
        {
            _actions.AddAction(user, action, vehicle);
        }
    }

    public bool IsSeatFree(Entity<VehicleSeatsComponent> ent, int seat)
    {
        if (!TryComp<StrapSlotsComponent>(ent, out var slots) || seat < 0 || seat >= slots.Offsets.Count ||
            !TryComp<StrapComponent>(ent, out var strap))
            return false;

        foreach (var buckled in strap.BuckledEntities)
        {
            if (TryComp<VehicleOccupantComponent>(buckled, out var occupant) && occupant.Seat == seat)
                return false;
        }

        return true;
    }

    public bool SwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        if (!IsAboard(ent, occupant) || !TryComp<StrapSlotsComponent>(ent, out var slots) ||
            !IsSeatFree(ent, seat))
        {
            return false;
        }

        Unseat(ent, occupant);
        _transform.SetLocalPositionNoLerp(occupant, slots.Offsets[seat]);
        Seat(ent, occupant, seat);
        ReleaseLockIfNoCrew(ent); // LuaM
        return true;
    }

    public void RequestSwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        if (ent.Comp.Driver != occupant || !_engine.TryDelaySeatSwitch(ent, occupant, seat))
            SwitchSeat(ent, occupant, seat);
    }

    private void OnGetVerbs(Entity<VehicleSeatsComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !TryComp<StrapSlotsComponent>(ent, out var slots))
            return;

        var user = args.User;
        var seated = TryComp<VehicleOccupantComponent>(user, out var occupant) && occupant.Vehicle == ent.Owner;
        if (seated && TryComp<StrapComponent>(ent, out var strap))
        {
            foreach (var other in strap.BuckledEntities)
            {
                AddEjectVerb(ent, user, other, ref args);
            }
        }

        if (!seated && !HasComp<BuckleComponent>(user))
            return;

        var passenger = 0;
        for (var i = 0; i < slots.Offsets.Count; i++)
        {
            var role = ent.Comp.RoleAt(i);
            var name = role switch
            {
                VehicleSeatRole.Driver => Loc.GetString("luam-vehicle-seat-driver"),
                VehicleSeatRole.Gunner => Loc.GetString("luam-vehicle-seat-gunner"),
                _ => Loc.GetString("luam-vehicle-seat-passenger", ("number", ++passenger)),
            };

            if (seated && occupant!.Seat == i || !IsSeatFree(ent, i))
                continue;

            var seat = i;
            args.Verbs.Add(new AlternativeVerb
            {
                Text = Loc.GetString(seated ? "luam-vehicle-verb-switch-seat" : "luam-vehicle-verb-take-seat", ("seat", name)),
                Category = VerbCategory.Buckle,
                Priority = -seat,
                Act = () =>
                {
                    if (seated)
                    {
                        RequestSwitchSeat(ent, user, seat);
                        return;
                    }

                    slots.Requested[user] = seat;
                    _buckle.TryBuckle(user, user, ent);
                    slots.Requested.Remove(user);
                },
            });
        }
    }

    // -- Из машины выходят сами: вытащить другого можно, только если он в крите или мёртв
    private void OnUnstrapAttempt(Entity<VehicleSeatsComponent> ent, ref UnstrapAttemptEvent args)
    {
        var occupant = args.Buckle.Owner;
        if (args.Cancelled || args.User is not { } user || user == occupant || _mobState.IsIncapacitated(occupant))
            return;

        args.Cancelled = true;
        if (args.Popup)
            _popup.PopupClient(Loc.GetString("luam-vehicle-cannot-pull-out"), ent, user);
    }

    private void OnVehiclePreventCollide(Entity<VehicleSeatsComponent> ent, ref PreventCollideEvent args)
    {
        if (IsAboard(ent, args.OtherEntity) || IsOwnShot(ent, args.OtherEntity))
            args.Cancelled = true;
    }

    private void OnOccupantPreventCollide(Entity<VehicleOccupantComponent> ent, ref PreventCollideEvent args)
    {
        if (args.OtherEntity == ent.Comp.Vehicle || IsAboard(ent.Comp.Vehicle, args.OtherEntity) || IsOwnShot(ent.Comp.Vehicle, args.OtherEntity))
            args.Cancelled = true;
    }

    private bool IsAboard(EntityUid vehicle, EntityUid other)
    {
        return TryComp<BuckleComponent>(other, out var buckle) && buckle.BuckledTo == vehicle;
    }

    private bool IsOwnShot(EntityUid vehicle, EntityUid other)
    {
        if (!TryComp<ProjectileComponent>(other, out var projectile))
            return false;

        if (projectile.Shooter == vehicle)
            return true;

        return projectile.Shooter is { } shooter &&
               TryComp<VehicleOccupantComponent>(shooter, out var occupant) &&
               occupant.Vehicle == vehicle;
    }

    private void OnOccupantAttackAttempt(Entity<VehicleOccupantComponent> ent, ref AttackAttemptEvent args)
    {
        if (args.Target == ent.Comp.Vehicle)
            args.Cancel();
    }

    // -- С занятыми руками движок берёт кулак как оружие, и стрелок бил ЛКМ и толкался ПКМ прямо из машины
    private void OnOccupantGetMeleeWeapon(Entity<VehicleOccupantComponent> ent, ref GetMeleeWeaponEvent args)
    {
        if (ent.Comp.HandsBlocked)
            args.Handled = true;
    }

    public bool TryGetDriver(EntityUid vehicle, out EntityUid driver)
    {
        driver = default;
        if (!TryComp<VehicleSeatsComponent>(vehicle, out var seats) || seats.Driver is not { } d)
            return false;

        driver = d;
        return true;
    }
}
