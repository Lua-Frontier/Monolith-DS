/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared._SCM.Vehicles.Components;
using Content.Shared._WG.Liquids; // SCM
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Popups;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class VehicleEngineSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private VehicleSeatsSystem _seats = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VehicleEngineComponent, VehicleSeatsChangedEvent>(OnSeatsChanged);
        SubscribeLocalEvent<VehicleEngineComponent, VehicleCanMoveEvent>(OnCanMove);
        SubscribeLocalEvent<VehicleEngineComponent, UnstrapAttemptEvent>(OnUnstrapAttempt);
        SubscribeLocalEvent<VehicleOccupantComponent, PlayerAttachedEvent>(OnPlayerAttached);
        // SCM-start
        SubscribeLocalEvent<VehicleEngineComponent, AfterAutoHandleStateEvent>(
            (Entity<VehicleEngineComponent> ent, ref AfterAutoHandleStateEvent args) => RefreshWaterLift(ent));
    }

    private void RefreshWaterLift(EntityUid uid)
    {
        if (!HasComp<HoverVehicleComponent>(uid) || !HasComp<WGSwimSurfaceComponent>(Transform(uid).GridUid))
            return;

        var changed = new VehicleWaterLiftChangedEvent();
        RaiseLocalEvent(uid, ref changed);
    }
    // SCM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<VehicleEngineComponent>();
        while (query.MoveNext(out var uid, out var engine))
        {
            if (engine.Exiting is not { } exiting || now < engine.ExitAt)
                continue;

            var seat = engine.ExitSeat;
            ClearExit((uid, engine)); // SCM

            if (!TryComp<BuckleComponent>(exiting, out var buckle) || buckle.BuckledTo != uid)
                continue;

            if (seat == null)
            {
                // SCM-start
                // Пока глушили двигатель, выход мог перекрыться. Дадим водителю отъехать.
                if (!_buckle.TryUnbuckle((exiting, buckle), null, false))
                    TryStart(uid);
                // SCM-end
                continue;
            }

            if (!TryComp<VehicleSeatsComponent>(uid, out var seats) || !_seats.SwitchSeat((uid, seats), exiting, seat.Value))
                Start((uid, engine), exiting);
        }
    }

    // -- Пересадка с места водителя ждёт глушения так же, как выход, иначе через соседнее место выходили без задержки
    public bool TryDelaySeatSwitch(EntityUid vehicle, EntityUid driver, int seat)
    {
        if (!TryComp<VehicleEngineComponent>(vehicle, out var engine))
            return false;

        if (engine.Exiting == driver)
            return true;

        if (!engine.EngineOn)
            return false;

        BeginExit((vehicle, engine), driver, seat); // SCM
        return true;
    }

    // SCM-start
    private void BeginExit(Entity<VehicleEngineComponent> ent, EntityUid driver, int? seat)
    {
        if (_net.IsClient)
            return;

        // Keep the lift fans running until the driver actually leaves the seat.
        if (!HasComp<HoverVehicleComponent>(ent) || !HasComp<WGSwimSurfaceComponent>(Transform(ent).GridUid))
            Stop(ent);
        ent.Comp.Exiting = driver;
        ent.Comp.ExitSeat = seat;
        ent.Comp.ExitAt = _timing.CurTime + ent.Comp.ExitDelay;
        Dirty(ent);
        _popup.PopupEntity(Loc.GetString("scm-vehicle-engine-stopping"), ent, driver);
    }

    private void ClearExit(Entity<VehicleEngineComponent> ent)
    {
        ent.Comp.Exiting = null;
        ent.Comp.ExitSeat = null;
        ent.Comp.ExitAt = default;
        Dirty(ent);
    }
    // SCM-end

    public bool CanDrive(VehicleEngineComponent engine)
    {
        return engine.EngineOn && engine.Exiting == null && _timing.CurTime >= engine.ReadyAt;
    }

    private void OnSeatsChanged(Entity<VehicleEngineComponent> ent, ref VehicleSeatsChangedEvent args)
    {
        if (args.Role != VehicleSeatRole.Driver)
            return;

        if (args.Seated)
        {
            if (HasComp<ActorComponent>(args.Occupant))
                Start(ent, args.Occupant);

            return;
        }

        if (ent.Comp.Exiting == args.Occupant)
            ClearExit(ent); // SCM

        Stop(ent);
    }

    private void OnPlayerAttached(Entity<VehicleOccupantComponent> ent, ref PlayerAttachedEvent args)
    {
        if (ent.Comp.Role == VehicleSeatRole.Driver && TryComp<VehicleEngineComponent>(ent.Comp.Vehicle, out var engine))
            Start((ent.Comp.Vehicle, engine), ent);
    }

    private void OnCanMove(Entity<VehicleEngineComponent> ent, ref VehicleCanMoveEvent args)
    {
        if (!CanDrive(ent.Comp))
            args.Cancelled = true;
    }

    private void OnUnstrapAttempt(Entity<VehicleEngineComponent> ent, ref UnstrapAttemptEvent args)
    {
        var occupant = args.Buckle.Owner;
        if (args.Cancelled || args.User != occupant ||
            !TryComp<VehicleSeatsComponent>(ent, out var seats) || seats.Driver != occupant)
        {
            return;
        }

        if (ent.Comp.Exiting == occupant)
        {
            if (_timing.CurTime < ent.Comp.ExitAt)
                args.Cancelled = true;

            return;
        }

        if (!ent.Comp.EngineOn)
            return;

        args.Cancelled = true;
        BeginExit(ent, occupant, null); // SCM
    }

    // -- Уже работающий мотор повторно не заводим, иначе звук запуска ляжет поверх гула
    public void TryStart(EntityUid vehicle)
    {
        // SCM-start
        if (!TryComp<VehicleEngineComponent>(vehicle, out var engine) ||
            !TryComp<VehicleSeatsComponent>(vehicle, out var seats))
            return;

        if (seats.Driver is { } driver && HasComp<ActorComponent>(driver))
            Start((vehicle, engine), driver);
        else if (seats.Driver == null && HasComp<VehicleAutopilotComponent>(vehicle))
            Start((vehicle, engine), vehicle);
        // SCM-end
    }

    public void Stall(EntityUid vehicle)
    {
        if (TryComp<VehicleEngineComponent>(vehicle, out var engine))
            Stop((vehicle, engine));
    }

    private void Start(Entity<VehicleEngineComponent> ent, EntityUid driver)
    {
        if (_net.IsClient || ent.Comp.EngineOn || ent.Comp.Exiting != null) // SCM
            return;

        // SCM-start — посадка и дозаправка не запускают мотор до ремонта.
        if (TryComp<VehicleIntegrityComponent>(ent, out var integrity) && integrity.Wrecked)
            return;
        // SCM-end

        var attempt = new VehicleEngineStartAttemptEvent(driver);
        RaiseLocalEvent(ent, ref attempt);
        if (attempt.Cancelled)
            return;

        ent.Comp.EngineOn = true;
        RefreshWaterLift(ent); // SCM
        ent.Comp.ReadyAt = _timing.CurTime + ent.Comp.StartDelay;
        ent.Comp.StartStream = _audio.PlayPvs(ent.Comp.StartSound, ent, ent.Comp.EngineParams(ent.Comp.StartSound))?.Entity; // SCM
        Dirty(ent);
    }

    private void Stop(Entity<VehicleEngineComponent> ent)
    {
        if (!ent.Comp.EngineOn)
            return;

        ent.Comp.EngineOn = false;
        Dirty(ent);

        RefreshWaterLift(ent); // SCM

        if (_net.IsClient)
            return;

        ent.Comp.StartStream = _audio.Stop(ent.Comp.StartStream);
        _audio.PlayPvs(ent.Comp.StopSound, ent, ent.Comp.EngineParams(ent.Comp.StopSound)); // SCM
    }
}
