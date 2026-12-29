/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
// SCM-start
using System.Linq;
using Content.Shared._SCM.Boombox;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Tools.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Pulling.Events;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Storage;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Utility;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
// SCM-end
using Content.Shared._SCM.Buckle;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.ActionBlocker; // SCM
using Content.Shared.Actions;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Camera; // SCM
using Content.Shared.Examine;
using Content.Shared.Strip;
using Content.Shared.Strip.Components;
using Content.Shared.Hands; // SCM
using Content.Shared.Hands.Components;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction; // SCM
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
// SCM-start
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Content.Shared.Physics;
// SCM-end
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class VehicleSeatsSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!; // SCM
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private VehicleCrewProtectionSystem _protection = default!; // SCM
    [Dependency] private SharedGunSystem _guns = default!; // SCM
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    // SCM-start
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedToolSystem _tool = default!;
    // SCM-end
    [Dependency] private SharedContainerSystem _containers = default!; // SCM
    [Dependency] private SharedContentEyeSystem _eye = default!;
    [Dependency] private VehicleEngineSystem _engine = default!;
    [Dependency] private VehicleTurretSystem _turrets = default!; // SCM
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!; // SCM
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private PullingSystem _pulling = default!; // SCM
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private EntityLookupSystem _lookup = default!; // SCM
    [Dependency] private SharedMapSystem _maps = default!; // SCM
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!; // SCM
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
        SubscribeLocalEvent<VehicleSeatsComponent, BoundUserInterfaceMessageAttempt>(OnSeatUiAttempt); // SCM
        SubscribeLocalEvent<VehicleSeatsComponent, VehicleLockActionEvent>(OnLockAction);
        // SCM-start
        SubscribeLocalEvent<VehicleSeatsComponent, InteractUsingEvent>(OnPryLock, before: [typeof(SharedStorageSystem)]);
        SubscribeLocalEvent<VehicleSeatsComponent, DoAfterAttemptEvent<VehicleAccessDoAfterEvent>>(OnAccessAttempt);
        SubscribeLocalEvent<VehicleSeatsComponent, VehicleAccessDoAfterEvent>(OnAccessFinished);
        // SCM-end
        SubscribeLocalEvent<VehicleSeatsComponent, VehicleCursorSteeringActionEvent>(OnCursorSteering);
        SubscribeLocalEvent<VehicleWindowsComponent, VehicleWindowsActionEvent>(OnWindowsAction);
        SubscribeLocalEvent<VehicleWindowsComponent, GetVerbsEvent<Verb>>(OnWindowVerbs);
        // SCM-start
        SubscribeLocalEvent<VehicleSeatsComponent, VehicleTurretControlActionEvent>(OnTurretControl);
        SubscribeLocalEvent<VehicleTurretComponent, GetVerbsEvent<Verb>>(OnTurretVerbs);
        SubscribeLocalEvent<VehicleOccupantComponent, VirtualItemDeletedEvent>(OnGripLost);
        // SCM-end
        SubscribeLocalEvent<VehicleSeatsComponent, ExaminedEvent>(OnSeatsExamined);
        SubscribeLocalEvent<VehicleSeatsComponent, HardpointsChangedEvent>(OnHardpointsChanged);
        SubscribeLocalEvent<VehicleOccupantComponent, GetVerbsEvent<AlternativeVerb>>(OnOccupantGetVerbs);
        SubscribeLocalEvent<VehicleOccupantComponent, GetEyePvsScaleEvent>(OnGetPvsScale); // SCM
        SubscribeLocalEvent<VehicleOccupantComponent, MobStateChangedEvent>(OnOccupantMobStateChanged);

        SubscribeLocalEvent<VehicleOccupantComponent, PreventCollideEvent>(OnOccupantPreventCollide);
        SubscribeLocalEvent<VehicleOccupantComponent, StripAccessAttemptEvent>(OnStripAccess);
        SubscribeLocalEvent<VehicleOccupantComponent, BoundUserInterfaceCheckRangeEvent>(OnUiRange);
        SubscribeLocalEvent<VehicleOccupantComponent, StartPullAttemptEvent>(OnStartPullAttempt); // SCM
        SubscribeLocalEvent<VehicleOccupantComponent, ThrowAttemptEvent>(OnThrowAttempt); // SCM
        SubscribeLocalEvent<VehicleOccupantComponent, AttackAttemptEvent>(OnOccupantAttackAttempt);
        SubscribeLocalEvent<VehicleOccupantComponent, GetMeleeWeaponEvent>(OnOccupantGetMeleeWeapon);
    }

    // SCM-start
    // PullStartedMessage отстёгивает и того, кто начал тянуть.
    private void OnStartPullAttempt(Entity<VehicleOccupantComponent> ent, ref StartPullAttemptEvent args)
        => args.Cancel();

    private void OnThrowAttempt(EntityUid uid, VehicleOccupantComponent occupant, ThrowAttemptEvent args)
        => args.Cancel();

    public bool CanReachItem(EntityUid user, EntityUid item)
        => !TryComp<VehicleOccupantComponent>(user, out var rider) || _transform.ContainsEntity(rider.Vehicle, item);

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
    // SCM-end

    private void OnStrapAttempt(Entity<VehicleSeatsComponent> ent, ref StrapAttemptEvent args)
    {
        // SCM-start
        if (_net.IsClient || ent.Comp.AccessDisabled || !TryComp<StrapSlotsComponent>(ent, out var slots) ||
            args.Strap.Comp.BuckledEntities.Count >= slots.Offsets.Count ||
            slots.Requested.TryGetValue(args.Buckle.Owner, out var seat) && !IsSeatFree(ent, seat))
        {
            args.Cancelled = true;
            return;
        }

        // SCM-end
        if (!ent.Comp.Locked)
            return;

        args.Cancelled = true;
        if (args.Popup && args.User is { } user)
            _popup.PopupEntity(Loc.GetString("scm-vehicle-doors-locked-cannot-enter"), ent, user, PopupType.SmallCaution);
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
        // SCM-start
        if (ent.Comp.CursorSteering)
            EnsureComp<VehicleCursorInputComponent>(args.Performer);
        else
            RemComp<VehicleCursorInputComponent>(args.Performer);
        // SCM-end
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
        if (!args.CanAccess || !args.CanInteract || !IsAboard(ent, user) ||
            !TryComp<VehicleOccupantComponent>(user, out var rider) || !ent.Comp.HasWindow(rider.Seat)) // SCM
            return;

        var open = !ent.Comp.Open;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(open ? "scm-vehicle-windows-down" : "scm-vehicle-windows-up"),
            // SCM-start
            Icon = new SpriteSpecifier.Texture(new(open
                ? "/Textures/_SCM/Interface/VerbIcons/window_down.png"
                : "/Textures/_SCM/Interface/VerbIcons/window_up.png")),
            // SCM-end
            Act = () => SetWindows(ent, user, open),
        });
    }

    private bool SetWindows(Entity<VehicleWindowsComponent> ent, EntityUid user, bool open)
    {
        if (ent.Comp.Open == open || !IsAboard(ent, user) ||
            !TryComp<VehicleOccupantComponent>(user, out var rider) || rider.Vehicle != ent.Owner ||
            !ent.Comp.HasWindow(rider.Seat) || // SCM
            !_actionBlocker.CanConsciouslyPerformAction(user) || !TryComp<StrapComponent>(ent, out var strap))
            return false;

        ent.Comp.Open = open;
        Dirty(ent);
        foreach (var passenger in strap.BuckledEntities)
        {
            // SCM-start
            if (!open)
                InterruptPersonalGuns(passenger);
            // SCM-end
            foreach (var (action, comp) in _actions.GetActions(passenger))
            {
                if (comp.Container == ent.Owner && comp is InstantActionComponent { Event: VehicleWindowsActionEvent })
                    _actions.SetToggled(action, open);
            }
        }

        return true;
    }

    // SCM-start
    internal void InterruptPersonalGuns(EntityUid user)
    {
        if (!TryComp<HandsComponent>(user, out var hands))
            return;

        foreach (var hand in hands.Hands.Values)
        {
            if (hand.HeldEntity is { } held && TryComp<GunComponent>(held, out var gun))
                _guns.InterruptShooting(held, gun);
        }
    }

    public bool CanAccessTrunk(EntityUid vehicle, EntityUid user)
        => !TryComp<VehicleSeatsComponent>(vehicle, out var seats) ||
           !seats.AccessDisabled && (!seats.Locked || IsAboard(vehicle, user));

    private void OnSeatUiAttempt(EntityUid uid, VehicleSeatsComponent component, ref BoundUserInterfaceMessageAttempt args) // SCM
    {
        if (args.UiKey is StorageComponent.StorageUiKey.Key && !CanAccessTrunk(uid, args.Actor))
            args.Cancel();

        if (args.UiKey is RadarConsoleUiKey.Key && (component.Driver != args.Actor || !IsAboard(uid, args.Actor)))
            args.Cancel();
    }
    // SCM-end

    private void OnLockAction(Entity<VehicleSeatsComponent> ent, ref VehicleLockActionEvent args)
    {
        if (args.Handled || !ent.Comp.Lockable || !IsCrew(ent.Comp, args.Performer))
            return;

        args.Handled = true;
        ent.Comp.Locked = !ent.Comp.Locked;
        Dirty(ent);

        // SCM-start
        if (_net.IsServer && ent.Comp.Locked)
        {
            const StorageComponent.StorageUiKey key = StorageComponent.StorageUiKey.Key;
            foreach (var actor in _ui.GetActors(ent.Owner, key).ToArray())
            {
                if (!IsAboard(ent, actor))
                    _ui.CloseUi(ent.Owner, key, actor);
            }
        }
        // SCM-end

        if (ent.Comp.Driver is { } driver)
            SetLockToggled(ent, driver);

        if (ent.Comp.Gunner is { } gunner && gunner != ent.Comp.Driver)
            SetLockToggled(ent, gunner);

        MarkCabinSound(ent, _audio.PlayPredicted(ent.Comp.Locked ? ent.Comp.LockSound : ent.Comp.UnlockSound, ent, args.Performer)?.Entity); // SCM
        _popup.PopupClient(Loc.GetString(ent.Comp.Locked ? "scm-vehicle-doors-locked" : "scm-vehicle-doors-unlocked"), ent, args.Performer);
    }

    // SCM-start
    public void MarkCabinSound(EntityUid vehicle, EntityUid? stream)
    {
        if (stream is { } uid && HasComp<VehicleCrewProtectionComponent>(vehicle))
            EnsureComp<VehicleCabinSoundComponent>(uid).Vehicle = vehicle;
    }
    // SCM-end

    private void SetLockToggled(Entity<VehicleSeatsComponent> ent, EntityUid crew)
    {
        foreach (var (action, comp) in _actions.GetActions(crew))
        {
            if (comp.Container == ent.Owner && comp is InstantActionComponent { Event: VehicleLockActionEvent })
                _actions.SetToggled(action, ent.Comp.Locked);
        }
    }

    // SCM-start
    private void ReleaseLockIfNoCrew(Entity<VehicleSeatsComponent> ent)
    {
        if (_net.IsClient || !ent.Comp.Locked || IsAbleCrew(ent.Comp.Driver) || IsAbleCrew(ent.Comp.Gunner))
            return;

        UnlockDoors(ent);
    }

    private void UnlockDoors(Entity<VehicleSeatsComponent> ent)
    {
        ent.Comp.Locked = false;
        Dirty(ent);

        if (ent.Comp.Driver is { } driver && !TerminatingOrDeleted(driver))
            SetLockToggled(ent, driver);

        if (ent.Comp.Gunner is { } gunner && gunner != ent.Comp.Driver && !TerminatingOrDeleted(gunner))
            SetLockToggled(ent, gunner);

        MarkCabinSound(ent, _audio.PlayPvs(ent.Comp.UnlockSound, ent)?.Entity); // SCM
    }

    private void OnPryLock(Entity<VehicleSeatsComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !ent.Comp.Locked || HasComp<VehicleOccupantComponent>(args.User) ||
            !_tool.HasQuality(args.Used, "Prying"))
            return;

        args.Handled = true;
        StartAccess(ent, args.User, null, args.Used);
    }

    internal bool TryHandleExtraction(EntityUid user, Entity<BuckleComponent> rider)
    {
        if (rider.Comp.BuckledTo is not { } vehicle || IsAboard(vehicle, user) ||
            !TryComp<VehicleSeatsComponent>(vehicle, out var seats))
            return false;

        StartAccess((vehicle, seats), user, rider.Owner, null);
        return true;
    }

    private void StartAccess(Entity<VehicleSeatsComponent> ent, EntityUid user, EntityUid? rider, EntityUid? tool)
    {
        if (_net.IsClient || HasComp<VehicleOccupantComponent>(user) || !_interaction.InRangeAndAccessible(user, ent.Owner))
            return;

        if (rider != null && ent.Comp.Locked)
        {
            _popup.PopupEntity(Loc.GetString("scm-vehicle-pry-required"), ent, user, PopupType.SmallCaution);
            return;
        }

        if (IsMoving(ent))
        {
            _popup.PopupEntity(Loc.GetString("scm-vehicle-must-stop"), ent, user, PopupType.SmallCaution);
            return;
        }

        var xform = Transform(ent);
        var access = new VehicleAccessDoAfterEvent
        {
            Occupant = GetNetEntity(rider),
            Position = GetNetCoordinates(xform.Coordinates),
            Rotation = xform.LocalRotation,
        };
        // Одинаковое время для всех инструментов, включая челюсти жизни и омнитул.
        var work = new DoAfterArgs(EntityManager, user, TimeSpan.FromSeconds(20), access, ent, ent, tool)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
            DamageThreshold = 0,
            MultiplyDelay = false,
            AttemptFrequency = AttemptFrequency.EveryTick,
            DuplicateCondition = DuplicateConditions.SameEvent,
        };
        if (_doAfter.TryStartDoAfter(work) && tool != null)
            _popup.PopupEntity(Loc.GetString("scm-vehicle-prying"), ent, user);
    }

    private bool IsMoving(EntityUid vehicle)
    {
        if (TryComp<GridVehicleMoverComponent>(vehicle, out var mover) &&
            (mover.IsMoving || MathF.Abs(mover.AngularVelocityDegrees) > 0.001f))
            return true;

        return TryComp<PhysicsComponent>(vehicle, out var body) &&
               (body.LinearVelocity.LengthSquared() > 0.0001f || MathF.Abs(body.AngularVelocity) > 0.001f);
    }

    private void OnAccessAttempt(Entity<VehicleSeatsComponent> ent, ref DoAfterAttemptEvent<VehicleAccessDoAfterEvent> args)
    {
        if (_net.IsClient)
            return;

        var access = args.Event;
        var xform = Transform(ent);
        // Сравниваем с палубой, чтобы поворот на месте прерывал действие, а полёт самого корабля — нет.
        if (IsMoving(ent) || xform.LocalRotation != access.Rotation ||
            !GetNetCoordinates(xform.Coordinates).Equals(access.Position) ||
            HasComp<VehicleOccupantComponent>(access.User) || !_interaction.IsAccessible(access.User, ent.Owner))
        {
            args.Cancel();
            return;
        }

        if (access.Occupant is { } rider)
        {
            if (ent.Comp.Locked || !TryGetEntity(rider, out var target) ||
                !TryComp<BuckleComponent>(target.Value, out var buckle) || buckle.BuckledTo != ent.Owner ||
                buckle.BuckleTime > access.DoAfter.StartTime)
                args.Cancel();
            return;
        }

        if (!ent.Comp.Locked || access.Used is not { } tool || _hands.GetActiveItem(access.User) != tool ||
            !_tool.HasQuality(tool, "Prying") || !_actionBlocker.CanUseHeldEntity(access.User, tool))
            args.Cancel();
    }

    private void OnAccessFinished(Entity<VehicleSeatsComponent> ent, ref VehicleAccessDoAfterEvent args)
    {
        if (_net.IsClient || args.Handled || args.Cancelled)
            return;

        args.Handled = true;
        if (args.Occupant is not { } rider)
        {
            UnlockDoors(ent);
            _popup.PopupEntity(Loc.GetString("scm-vehicle-doors-unlocked"), ent, args.User);
            return;
        }

        if (TryGetEntity(rider, out var target) && TryComp<BuckleComponent>(target.Value, out var buckle))
            FinishEject(ent, args.User, target.Value, buckle);
    }
    // SCM-end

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
            args.PushMarkup(Loc.GetString("scm-vehicle-examine-locked"));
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
        if (!args.CanAccess || !args.CanInteract || !CanEject(ent.Comp, user, target) || // SCM
            !TryComp<BuckleComponent>(target, out var buckle) || buckle.BuckledTo != ent.Owner)
        {
            return;
        }

        var via = args.Target; // SCM
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("scm-vehicle-verb-eject", ("target", Identity.Entity(target, EntityManager))),
            Category = VerbCategory.Unbuckle,
            Priority = -20,
            Act = () => Eject(ent, user, target, via), // SCM
        });
    }

    // SCM-start
    private void Eject(Entity<VehicleSeatsComponent> ent, EntityUid user, EntityUid target, EntityUid via)
    {
        // Повторно проверяем доступ через тот же объект, на котором открыли меню.
        if (_net.IsClient || !CanEject(ent.Comp, user, target) || !IsAboard(ent, user) ||
            !_actionBlocker.CanInteract(user, via) || !_interaction.InRangeAndAccessible(user, via) ||
            !TryComp<BuckleComponent>(target, out var buckle) || buckle.BuckledTo != ent.Owner)
        {
            return;
        }

        FinishEject(ent, user, target, buckle);
    }

    private void FinishEject(Entity<VehicleSeatsComponent> ent, EntityUid user, EntityUid target, BuckleComponent buckle)
    {
        // Высадка из меню требует свободного места даже при наличии прав экипажа.
        _buckle.Unbuckle((target, buckle), user, requireFreeExit: true);
        // SCM-end
        if (buckle.Buckled)
            return;

        _popup.PopupEntity(Loc.GetString("scm-vehicle-ejected-you", ("vehicle", ent.Owner)), target, target, PopupType.MediumCaution);
        _popup.PopupEntity(Loc.GetString("scm-vehicle-ejected-other", ("target", Identity.Entity(target, EntityManager))), ent, user);
    }

    private void OnOccupantGetVerbs(Entity<VehicleOccupantComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (TryComp<VehicleSeatsComponent>(ent.Comp.Vehicle, out var seats))
            AddEjectVerb((ent.Comp.Vehicle, seats), args.User, ent, ref args);
    }

    // SCM-start
    private void OnTurretControl(Entity<VehicleSeatsComponent> ent, ref VehicleTurretControlActionEvent args)
    {
        if (!args.Handled && TryComp<VehicleTurretComponent>(ent, out var turret))
            args.Handled = SetTurretControl(ent, turret, args.Performer, !turret.Manned);
    }

    private void OnTurretVerbs(Entity<VehicleTurretComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !TryComp<VehicleSeatsComponent>(ent, out var seats) ||
            seats.Gunner != user || !IsAboard(ent, user) ||
            (ent.Comp.FixedState == null && !_turrets.TryGetSelectedWeapon(ent, ent.Comp, out _, out _)))
            return;

        var take = !ent.Comp.Manned;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(take ? "scm-vehicle-turret-take" : "scm-vehicle-turret-release"),
            Icon = new SpriteSpecifier.Texture(new("/Textures/_SCM/Interface/VerbIcons/turret.png")),
            Act = () => SetTurretControl((ent.Owner, seats), ent.Comp, user, take),
        });
    }

    private bool SetTurretControl(Entity<VehicleSeatsComponent> ent, VehicleTurretComponent turret, EntityUid user, bool take)
    {
        if (_net.IsClient || turret.Manned == take || ent.Comp.Gunner != user || !IsAboard(ent, user) ||
            !_actionBlocker.CanConsciouslyPerformAction(user) ||
            !TryComp<VehicleOccupantComponent>(user, out var occupant) || occupant.Vehicle != ent.Owner)
            return false;

        if (!take)
        {
            ReleaseTurret(ent, turret, user, occupant);
            return true;
        }

        var mount = ent.Owner;
        EntityUid? weapon = null;
        if (turret.FixedState == null)
        {
            if (_hardpoints.GetSlotItem(ent, turret.TurretSlot) is not { } item ||
                !_turrets.TryGetSelectedWeapon(ent, turret, out weapon, out _))
                return false;

            mount = item;
        }

        var required = ent.Comp.Driver == user ? 1 : 2;
        if (!TryComp<HandsComponent>(user, out var hands) || hands.CountFreeHands() < required)
        {
            _popup.PopupEntity(Loc.GetString(required == 1 ? "scm-vehicle-turret-hand" : "scm-vehicle-turret-hands"), ent, user);
            return false;
        }

        // У встроенной турели нет предмета башни. Запоминаем её рукоятку отдельно от руля.
        var handle = mount;
        for (var i = 0; i < required; i++)
        {
            if (!_virtualItem.TrySpawnVirtualItemInHand(mount, user, out var grip))
            {
                if (turret.FixedState == null)
                    _virtualItem.DeleteInHandsMatching(user, mount);
                return false;
            }

            EnsureComp<UnremoveableComponent>(grip.Value);
            if (turret.FixedState != null)
                handle = grip.Value;
        }

        InterruptPersonalGuns(user);
        turret.MannedTurret = handle;
        if (weapon != null)
            turret.SelectedWeapon = Comp<HardpointItemComponent>(weapon.Value).Type;
        _turrets.SetMode((ent.Owner, turret), VehicleTurretMode.Manual, weapon);
        var control = new VehicleTurretControlChangedEvent(user, true);
        RaiseLocalEvent(ent, ref control);
        occupant.HandsBlocked = true;
        Dirty(user, occupant);
        SyncTurretActions(ent, turret, user);
        return true;
    }

    private void OnGripLost(EntityUid user, VehicleOccupantComponent occupant, VirtualItemDeletedEvent args)
    {
        if (_net.IsServer && TryComp<VehicleTurretComponent>(occupant.Vehicle, out var turret) &&
            (turret.FixedState != null ? occupant.Vehicle : turret.MannedTurret) == args.BlockingEntity &&
            _turrets.IsManning(occupant.Vehicle, user))
            ReleaseTurret(occupant.Vehicle, turret, user, occupant);
    }

    private void ReleaseTurret(EntityUid vehicle, VehicleTurretComponent turret, EntityUid user, VehicleOccupantComponent occupant)
    {
        if (turret.MannedTurret is not { } mount)
            return;

        // До удаления рукояток: каждая из них вызывает OnGripLost.
        turret.MannedTurret = null;
        _turrets.SetMode((vehicle, turret), VehicleTurretMode.Locked);
        occupant.HandsBlocked = false;
        Dirty(user, occupant);
        if (turret.FixedState != null)
            QueueDel(mount);
        else
            _virtualItem.DeleteInHandsMatching(user, mount);
        var control = new VehicleTurretControlChangedEvent(user, false);
        RaiseLocalEvent(vehicle, ref control);
        SyncTurretActions(vehicle, turret, user);
    }

    internal void SyncTurretActions(EntityUid vehicle, VehicleTurretComponent turret, EntityUid user)
    {
        if (_net.IsServer && !TerminatingOrDeleted(user) && TryComp<ContentEyeComponent>(user, out var eye))
            _eye.UpdatePvsScale(user, eye);

        foreach (var (id, action) in _actions.GetActions(user))
        {
            if (action.Container != vehicle || action is not InstantActionComponent instant)
                continue;

            if (instant.Event is VehicleTurretControlActionEvent)
            {
                _actions.SetEnabled(id, turret.FixedState != null || _turrets.TryGetSelectedWeapon(vehicle, turret, out _, out _));
                _actions.SetToggled(id, turret.Manned);
            }
            else if (instant.Event is VehicleSwitchWeaponActionEvent)
                _actions.SetEnabled(id, turret.Manned && _turrets.HasAlternateWeapon(vehicle, turret));
            else if (instant.Event is VehicleSwitchShellActionEvent)
                _actions.SetEnabled(id, turret.Manned && HasComp<VehicleShellMagazineComponent>(turret.ActiveGun));
        }
    }

    private void OnHardpointsChanged(Entity<VehicleSeatsComponent> ent, ref HardpointsChangedEvent args)
    {
        if (_net.IsClient || !TryComp<VehicleTurretComponent>(ent, out var turret))
            return;

        // Не переключаем удерживаемый спуск с демонтированной пушки на гранатомёт.
        if (turret.Manned && turret.FixedState == null &&
            (!_turrets.TryGetSelectedWeapon(ent, turret, out var weapon, out _) || weapon != turret.ActiveGun))
        {
            if (ent.Comp.Gunner is { } gunner && TryComp<VehicleOccupantComponent>(gunner, out var occupant))
                ReleaseTurret(ent, turret, gunner, occupant);
            else
                _turrets.SetMode((ent.Owner, turret), VehicleTurretMode.Locked);
        }
        else if (ent.Comp.Gunner is { } user)
            SyncTurretActions(ent, turret, user);
    }
    // SCM-end

    private void OnStrapped(Entity<VehicleSeatsComponent> ent, ref StrappedEvent args)
    {
        var occupant = args.Buckle.Owner;
        // SCM-start: не тащить за машиной предмет, захваченный до посадки.
        if (_net.IsServer && TryComp<PullerComponent>(occupant, out var puller) &&
            puller.Pulling is { } target && TryComp<PullableComponent>(target, out var pullable))
            _pulling.TryStopPull(target, pullable, occupant);
        // SCM-end

        var seat = _buckle.GetSlotIndex(ent, Transform(occupant).LocalPosition);
        Seat(ent, occupant, seat);
    }

    // SCM-start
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
    // SCM-end

    private void OnUnstrapped(Entity<VehicleSeatsComponent> ent, ref UnstrappedEvent args)
    {
        Unseat(ent, args.Buckle.Owner);
        ReleaseLockIfNoCrew(ent);

        // SCM-start
        if (_net.IsServer)
        {
            if (ent.Comp.Locked)
                _ui.CloseUi(ent.Owner, StorageComponent.StorageUiKey.Key, args.Buckle.Owner);
            if (HasComp<VehicleRadioComponent>(ent))
                _ui.CloseUi(ent.Owner, BoomboxUiKey.Key, args.Buckle.Owner);
        }
        // SCM-end
    }

    private void Seat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        var role = ent.Comp.RoleAt(seat);

        // SCM-start
        var gunner = role == VehicleSeatRole.Gunner || role == VehicleSeatRole.Driver && ent.Comp.DriverIsGunner;
        var allHands = ent.Comp.BlockAllHands && !gunner;
        // SCM-end

        var comp = EnsureComp<VehicleOccupantComponent>(occupant);
        comp.Vehicle = ent;
        comp.Role = role;
        comp.Seat = seat;
        comp.HandsBlocked = allHands;
        Dirty(occupant, comp);
        // SCM-start
        if (_protection.BlocksPersonalGun(comp))
            InterruptPersonalGuns(occupant);
        // SCM-end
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
                // SCM-start
                if (TryComp<GridVehicleMoverComponent>(ent, out var mover))
                {
                    if (mover.SelectHeadingAtRest)
                        EnsureComp<VehicleStartHeadingComponent>(occupant);
                    _actions.SetToggled(GrantSeatAction(ent, occupant, ent.Comp.SteeringAction), ent.Comp.CursorSteering);
                }
                // SCM-end
                break;
            case VehicleSeatRole.Gunner:
                ent.Comp.Gunner = occupant;
                AddActions(ent, occupant, ent.Comp.GunnerActions);
                break;
        }

        // SCM-start
        if (gunner && TryComp<VehicleTurretComponent>(ent, out var turret))
        {
            GrantSeatAction(ent, occupant, "ActionSCMVehicleTurretControl");
            SyncTurretActions(ent, turret, occupant);
        }
        // SCM-end

        if (TryComp<VehicleWindowsComponent>(ent, out var windows) && windows.HasWindow(seat)) // SCM
            _actions.SetToggled(GrantSeatAction(ent, occupant, windows.Action), windows.Open); // SCM

        if (ent.Comp.Lockable && role is VehicleSeatRole.Driver or VehicleSeatRole.Gunner)
        {
            _actions.SetToggled(GrantSeatAction(ent, occupant, ent.Comp.LockAction), ent.Comp.Locked); // SCM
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
        // SCM-start
        if (ent.Comp.Gunner == occupant && TryComp<VehicleTurretComponent>(ent, out var turret))
            ReleaseTurret(ent, turret, occupant, comp);
        // SCM-end

        _actions.RemoveProvidedActions(occupant, ent);
        _virtualItem.DeleteInHandsMatching(occupant, ent);

        if (ent.Comp.Driver == occupant)
        {
            ent.Comp.Driver = null;
            _ui.CloseUi(ent.Owner, RadarConsoleUiKey.Key, occupant); // SCM
            ent.Comp.CursorSteering = false;
            RemComp<VehicleCursorInputComponent>(occupant); // SCM
            RemComp<VehicleStartHeadingComponent>(occupant); // SCM
        }

        if (ent.Comp.Gunner == occupant)
            ent.Comp.Gunner = null;

        Dirty(ent);
        if (comp.PreviousMaxZoom is { } maxZoom)
            _eye.SetMaxZoom(occupant, maxZoom);

        RemComp<VehicleOccupantComponent>(occupant);
        _eye.ResetZoom(occupant); // SCM: пересчитываем дальность уже без места в машине
        _physics.RegenerateContacts(occupant);

        var ev = new VehicleSeatsChangedEvent(occupant, role, false);
        RaiseLocalEvent(ent, ref ev);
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
        // SCM-start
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
        if (seats.Gunner == ent.Owner && TryComp<VehicleTurretComponent>(ent.Comp.Vehicle, out var turret) &&
            turret.Manned && TryComp<HardpointItemComponent>(_hardpoints.GetSlotItem(ent.Comp.Vehicle, "support"), out var support))
            args.Scale += support.GunnerPvsBonus;
    }
    // SCM-end

    // -- Водитель держит руль одной рукой; выбросить блокировку нельзя
    private void BlockHands(EntityUid vehicle, EntityUid occupant, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (!_virtualItem.TrySpawnVirtualItemInHand(vehicle, occupant, out var item, dropOthers: true))
                break;

            EnsureComp<UnremoveableComponent>(item.Value);
        }
    }

    // SCM-start
    private void AddActions(EntityUid vehicle, EntityUid user, List<EntProtoId> actions)
    {
        foreach (var action in actions)
            GrantSeatAction(vehicle, user, action);
    }

    // RemoveProvidedActions освобождает действие в контейнере машины, сохраняя его задержку.
    // Одинаковые кнопки у нескольких пассажиров должны оставаться независимыми.
    private EntityUid? GrantSeatAction(EntityUid vehicle, EntityUid user, EntProtoId prototype)
    {
        if (_net.IsClient)
            return null;

        if (_containers.TryGetContainer(vehicle, ActionsContainerComponent.ContainerId, out var container))
        {
            foreach (var id in container.ContainedEntities)
            {
                if (MetaData(id).EntityPrototype?.ID != prototype.Id || EntityManager.IsQueuedForDeletion(id) ||
                    !_actions.TryGetActionData(id, out var action) || action.AttachedEntity != null)
                    continue;

                if (_actions.AddAction(user, id, vehicle, action: action))
                    return id;
            }
        }

        return _actions.AddAction(user, prototype, vehicle);
    }
    // SCM-end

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

    // SCM-start
    private bool CanSwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        return !_net.IsClient && IsAboard(ent, occupant) && IsSeatFree(ent, seat) &&
               _actionBlocker.CanInteract(occupant, ent);
    }

    public bool SwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        if (!CanSwitchSeat(ent, occupant, seat) || !TryComp<StrapSlotsComponent>(ent, out var slots))
            return false;

        var mount = ent.Comp.Gunner == occupant ? CompOrNull<VehicleTurretComponent>(ent)?.MannedTurret : null;
        Unseat(ent, occupant);
        // DeleteInHandsMatching ставит удаление в очередь, а новое место выдаёт руль в этом же тике.
        if (TryComp<HandsComponent>(occupant, out var hands))
        {
            foreach (var hand in hands.Hands.Values)
            {
                if (hand.HeldEntity is { } held && EntityManager.IsQueuedForDeletion(held) &&
                    TryComp<VirtualItemComponent>(held, out var item) &&
                    (item.BlockingEntity == ent.Owner || item.BlockingEntity == mount))
                    Del(held);
            }
        }
        // SCM-end

        _transform.SetLocalPositionNoLerp(occupant, slots.Offsets[seat]);
        Seat(ent, occupant, seat);
        ReleaseLockIfNoCrew(ent); // SCM
        return true;
    }

    public void RequestSwitchSeat(Entity<VehicleSeatsComponent> ent, EntityUid occupant, int seat)
    {
        // SCM-start
        // Проверяем место до остановки двигателя и ещё раз после задержки.
        if (ent.Comp.Driver == occupant &&
            (!CanSwitchSeat(ent, occupant, seat) || _engine.TryDelaySeatSwitch(ent, occupant, seat)))
            return;

        SwitchSeat(ent, occupant, seat);
        // SCM-end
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
                VehicleSeatRole.Driver => Loc.GetString("scm-vehicle-seat-driver"),
                VehicleSeatRole.Gunner => Loc.GetString("scm-vehicle-seat-gunner"),
                _ => Loc.GetString("scm-vehicle-seat-passenger", ("number", ++passenger)),
            };

            if (seated && occupant!.Seat == i || !IsSeatFree(ent, i))
                continue;

            var seat = i;
            args.Verbs.Add(new AlternativeVerb
            {
                Text = Loc.GetString(seated ? "scm-vehicle-verb-switch-seat" : "scm-vehicle-verb-take-seat", ("seat", name)),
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

    // SCM-start
    // Снаружи нельзя обойти таймер через перетягивание или Ctrl даже для мёртвого члена экипажа.
    private void OnUnstrapAttempt(Entity<VehicleSeatsComponent> ent, ref UnstrapAttemptEvent args)
    {
        var occupant = args.Buckle.Owner;
        if (args.Cancelled || args.User is not { } user || user == occupant ||
            IsAboard(ent, user) && _mobState.IsIncapacitated(occupant))
            return;
        // SCM-end

        args.Cancelled = true;
        if (args.Popup)
            _popup.PopupClient(Loc.GetString("scm-vehicle-cannot-pull-out"), ent, user);
    }

    private void OnVehiclePreventCollide(Entity<VehicleSeatsComponent> ent, ref PreventCollideEvent args)
    {
        if (IsAboard(ent, args.OtherEntity) || IsOwnShot(ent, args.OtherEntity))
            args.Cancelled = true;
    }

    private void OnOccupantPreventCollide(Entity<VehicleOccupantComponent> ent, ref PreventCollideEvent args)
    {
        // SCM-start
        // Твёрдые контакты принимает корпус. Сохраняем сенсоры и попадания по открытому экипажу.
        if (args.OtherEntity == ent.Comp.Vehicle || IsAboard(ent.Comp.Vehicle, args.OtherEntity) ||
            IsOwnShot(ent.Comp.Vehicle, args.OtherEntity) ||
            args.OurFixture.Hard && args.OtherFixture.Hard && !HasComp<ProjectileComponent>(args.OtherEntity))
            args.Cancelled = true;
        // SCM-end
    }

    internal bool IsAboard(EntityUid vehicle, EntityUid other) // SCM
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
