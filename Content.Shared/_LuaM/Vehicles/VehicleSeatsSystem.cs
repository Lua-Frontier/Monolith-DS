/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared._LuaM.Buckle;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.ActionBlocker; // LuaM
using Content.Shared.Actions;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Camera; // LuaM
using Content.Shared.Examine;
using Content.Shared.Strip;
using Content.Shared.Strip.Components;
using Content.Shared.Hands.Components;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction; // LuaM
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
// LuaM-start
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Content.Shared.Physics;
// LuaM-end
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._LuaM.Vehicles;

public sealed partial class VehicleSeatsSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!; // LuaM
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedContentEyeSystem _eye = default!;
    [Dependency] private VehicleEngineSystem _engine = default!;
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!; // LuaM
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private EntityLookupSystem _lookup = default!; // LuaM
    [Dependency] private SharedMapSystem _maps = default!; // LuaM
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
        SubscribeLocalEvent<VehicleSeatsComponent, VehicleCursorSteeringActionEvent>(OnCursorSteering);
        SubscribeLocalEvent<VehicleWindowsComponent, VehicleWindowsActionEvent>(OnWindowsAction);
        SubscribeLocalEvent<VehicleWindowsComponent, GetVerbsEvent<Verb>>(OnWindowVerbs);
        SubscribeLocalEvent<VehicleSeatsComponent, ExaminedEvent>(OnSeatsExamined);
        SubscribeLocalEvent<VehicleSeatsComponent, HardpointsChangedEvent>(OnHardpointsChanged);
        SubscribeLocalEvent<VehicleOccupantComponent, GetVerbsEvent<AlternativeVerb>>(OnOccupantGetVerbs);
        SubscribeLocalEvent<VehicleOccupantComponent, GetEyePvsScaleEvent>(OnGetPvsScale); // LuaM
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

    private void OnCursorSteering(Entity<VehicleSeatsComponent> ent, ref VehicleCursorSteeringActionEvent args)
    {
        if (args.Handled || ent.Comp.Driver != args.Performer || !HasComp<GridVehicleMoverComponent>(ent) ||
            !IsAboard(ent, args.Performer))
            return;

        args.Handled = true;
        ent.Comp.CursorSteering = !ent.Comp.CursorSteering;
        ent.Comp.CursorHeading = null;
        Dirty(ent);
        _actions.SetToggled(args.Action, ent.Comp.CursorSteering);
    }

    private void OnWindowsAction(Entity<VehicleWindowsComponent> ent, ref VehicleWindowsActionEvent args)
    {
        if (!args.Handled)
            args.Handled = SetWindows(ent, args.Performer, !ent.Comp.Open);
    }

    private void OnWindowVerbs(Entity<VehicleWindowsComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !IsAboard(ent, user))
            return;

        var open = !ent.Comp.Open;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(open ? "luam-vehicle-windows-down" : "luam-vehicle-windows-up"),
            Act = () => SetWindows(ent, user, open),
        });
    }

    private bool SetWindows(Entity<VehicleWindowsComponent> ent, EntityUid user, bool open)
    {
        if (ent.Comp.Open == open || !IsAboard(ent, user) ||
            !TryComp<VehicleOccupantComponent>(user, out var rider) || rider.Vehicle != ent.Owner ||
            !_actionBlocker.CanConsciouslyPerformAction(user) || !TryComp<StrapComponent>(ent, out var strap))
            return false;

        ent.Comp.Open = open;
        Dirty(ent);
        foreach (var passenger in strap.BuckledEntities)
        {
            foreach (var (action, comp) in _actions.GetActions(passenger))
            {
                if (comp.Container == ent.Owner && comp is InstantActionComponent { Event: VehicleWindowsActionEvent })
                    _actions.SetToggled(action, open);
            }
        }

        return true;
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
        if (!args.CanAccess || !args.CanInteract || !CanEject(ent.Comp, user, target) || // LuaM
            !TryComp<BuckleComponent>(target, out var buckle) || buckle.BuckledTo != ent.Owner)
        {
            return;
        }

        var via = args.Target; // LuaM
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("luam-vehicle-verb-eject", ("target", Identity.Entity(target, EntityManager))),
            Category = VerbCategory.Unbuckle,
            Priority = -20,
            Act = () => Eject(ent, user, target, via), // LuaM
        });
    }

    // LuaM-start
    private void Eject(Entity<VehicleSeatsComponent> ent, EntityUid user, EntityUid target, EntityUid via)
    {
        // Повторно проверяем доступ через тот же объект, на котором открыли меню.
        if (_net.IsClient || !CanEject(ent.Comp, user, target) || !IsAboard(ent, user) ||
            !_actionBlocker.CanInteract(user, via) || !_interaction.InRangeAndAccessible(user, via) ||
            !TryComp<BuckleComponent>(target, out var buckle) || buckle.BuckledTo != ent.Owner)
        {
            return;
        }

        // Высадка из меню требует свободного места даже при наличии прав экипажа.
        _buckle.Unbuckle((target, buckle), user, requireFreeExit: true);
        // LuaM-end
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

    // LuaM-start
    internal EntityCoordinates? FindExit(EntityUid vehicle, EntityUid rider)
    {
        var hull = Transform(vehicle);
        if (hull.MapUid is not { } map || !TryComp<FixturesComponent>(vehicle, out var fixtures) ||
            !GridVehicleMoverSystem.TryGetLocalBounds(fixtures, out var bounds))
            return hull.Coordinates;

        var seat = Transform(rider).LocalPosition;
        var radius = 0.35f;
        if (TryComp<FixturesComponent>(rider, out var body) &&
            GridVehicleMoverSystem.TryGetLocalBounds(body, out var size))
            radius = MathF.Max(size.Width, size.Height) * 0.5f;

        var edge = bounds.Enlarged(radius + 0.08f);
        var primary = seat.X < bounds.Center.X ? edge.Left : edge.Right;
        var other = primary == edge.Left ? edge.Right : edge.Left;
        var matrix = _transform.GetWorldMatrix(hull);
        var rotation = _transform.GetWorldRotation(vehicle);
        var origin = new MapCoordinates(Vector2.Transform(seat, matrix), hull.MapID);
        EntityCoordinates? space = null;
        var nearby = new HashSet<Entity<PhysicsComponent>>();

        // Сперва свой борт, затем противоположный, корма и нос. На краю палубы
        // предпочитаем любой доступный пол выходу в пустоту.
        foreach (var local in new Vector2[]
        {
            new(primary, seat.Y), new(other, seat.Y),
            new(primary, bounds.Center.Y), new(other, bounds.Center.Y),
            new(seat.X, edge.Top), new(seat.X, edge.Bottom),
            new(primary, bounds.Top), new(other, bounds.Top),
            new(primary, bounds.Bottom), new(other, bounds.Bottom),
        })
        {
            var point = Vector2.Transform(local, matrix);
            var target = new MapCoordinates(point, hull.MapID);
            // Сам персонаж может поместиться в щели у стены, но остаться зажатым.
            // Проверяем весь путь на тайл от корпуса или вдоль него.
            var side = local.X == primary || local.X == other;
            var outward = side
                ? Vector2.UnitX * MathF.Sign(local.X - bounds.Center.X)
                : Vector2.UnitY * MathF.Sign(local.Y - bounds.Center.Y);
            var along = side ? Vector2.UnitY : Vector2.UnitX;
            if (!HasRoom(local, outward) && !HasRoom(local, along) && !HasRoom(local, -along))
                continue;

            if (!_interaction.InRangeUnobstructed(origin, target, range: 0f,
                    collisionMask: CollisionGroup.MobMask, predicate: uid => uid == vehicle || uid == rider))
                continue;

            if (_maps.TryFindGridAt(target, out var grid, out _))
                return _transform.ToCoordinates(grid, target);

            space ??= new EntityCoordinates(map, point);
        }

        return space;

        bool HasRoom(Vector2 local, Vector2 step)
        {
            var center = Vector2.Transform(local + step * 0.5f, matrix);
            var box = Box2.CenteredAround(center, new Vector2(2f * radius) + Vector2.Abs(step));
            nearby.Clear();
            _lookup.GetEntitiesIntersecting(hull.MapID, new Box2Rotated(box, rotation, center), nearby,
                LookupFlags.Static | LookupFlags.Dynamic);
            foreach (var (uid, physics) in nearby)
            {
                if (uid == vehicle || uid == rider || !physics.CanCollide || Transform(uid).ParentUid == vehicle ||
                    !TryComp<FixturesComponent>(uid, out var obstacle))
                    continue;

                if (body != null && !_physics.IsHardCollidable(body, obstacle))
                    continue;

                return false;
            }

            return true;
        }
    }
    // LuaM-end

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
                if (HasComp<GridVehicleMoverComponent>(ent))
                    _actions.AddAction(occupant, ent.Comp.SteeringAction, ent);
                break;
            case VehicleSeatRole.Gunner:
                ent.Comp.Gunner = occupant;
                AddActions(ent, occupant, ent.Comp.GunnerActions);
                break;
        }

        if (TryComp<VehicleWindowsComponent>(ent, out var windows))
            _actions.SetToggled(_actions.AddAction(occupant, windows.Action, ent), windows.Open);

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
        {
            ent.Comp.Driver = null;
            ent.Comp.CursorSteering = false;
            ent.Comp.CursorHeading = null;
        }

        if (ent.Comp.Gunner == occupant)
            ent.Comp.Gunner = null;

        Dirty(ent);
        if (comp.PreviousMaxZoom is { } maxZoom)
            _eye.SetMaxZoom(occupant, maxZoom);

        RemComp<VehicleOccupantComponent>(occupant);
        _eye.ResetZoom(occupant); // LuaM: пересчитываем дальность уже без места в машине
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
        // LuaM-start
        if (!_net.IsClient)
            _eye.UpdatePvsScale(occupant, eye);
    }

    private void OnGetPvsScale(Entity<VehicleOccupantComponent> ent, ref GetEyePvsScaleEvent args)
    {
        if (!TryComp<VehicleSeatsComponent>(ent.Comp.Vehicle, out var seats))
            return;

        // Загружаем объекты за краем кадра до того, как машина до них доедет.
        var zoom = MathF.Max(seats.Zoom.X, seats.Zoom.Y);
        args.Scale += MathF.Max(0f, zoom * 1.15f - 1f);
    }
    // LuaM-end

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

    // LuaM-start
    private bool CanSwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        return !_net.IsClient && IsAboard(ent, occupant) && IsSeatFree(ent, seat) &&
               _actionBlocker.CanInteract(occupant, ent);
    }

    public bool SwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        if (!CanSwitchSeat(ent, occupant, seat) || !TryComp<StrapSlotsComponent>(ent, out var slots))
            return false;
        // LuaM-end

        Unseat(ent, occupant);
        _transform.SetLocalPositionNoLerp(occupant, slots.Offsets[seat]);
        Seat(ent, occupant, seat);
        ReleaseLockIfNoCrew(ent); // LuaM
        return true;
    }

    public void RequestSwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        // LuaM-start
        // Проверяем место до остановки двигателя и ещё раз после задержки.
        if (ent.Comp.Driver == occupant &&
            (!CanSwitchSeat(ent, occupant, seat) || _engine.TryDelaySeatSwitch(ent, occupant, seat)))
            return;

        SwitchSeat(ent, occupant, seat);
        // LuaM-end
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
        // LuaM-start
        // Твёрдые контакты принимает корпус. Сохраняем сенсоры и попадания по открытому экипажу.
        if (args.OtherEntity == ent.Comp.Vehicle || IsAboard(ent.Comp.Vehicle, args.OtherEntity) ||
            IsOwnShot(ent.Comp.Vehicle, args.OtherEntity) ||
            args.OurFixture.Hard && args.OtherFixture.Hard && !HasComp<ProjectileComponent>(args.OtherEntity))
            args.Cancelled = true;
        // LuaM-end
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
        if (args.Target == ent.Comp.Vehicle ||
            ((args.Weapon != null || args.Disarm) && HasComp<VehicleCrewProtectionComponent>(ent.Comp.Vehicle)))
            args.Cancel();
    }

    // -- С занятыми руками движок берёт кулак как оружие, и стрелок бил ЛКМ и толкался ПКМ прямо из машины
    private void OnOccupantGetMeleeWeapon(Entity<VehicleOccupantComponent> ent, ref GetMeleeWeaponEvent args)
    {
        if (ent.Comp.HandsBlocked || HasComp<VehicleCrewProtectionComponent>(ent.Comp.Vehicle))
        {
            args.Weapon = null;
            args.Handled = true;
        }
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
