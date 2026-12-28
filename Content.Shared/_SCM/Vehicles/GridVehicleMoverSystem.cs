/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared._SCM.Water;
using Content.Shared._WG.Liquids; // SCM
using Content.Shared.ActionBlocker;
using Content.Shared.Damage;
using Content.Shared.CombatMode;
using Content.Shared.Movement.Events; // SCM
using Content.Shared.Movement.Pulling.Components; // SCM
using Content.Shared.Movement.Pulling.Events; // SCM
using Content.Shared.Movement.Pulling.Systems; // SCM
using Content.Shared.Gravity;
using Content.Shared.Item; // SCM
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Projectiles; // SCM
using Content.Shared.Movement.Systems;
using Content.Shared.Physics;
using Content.Shared.Standing;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class GridVehicleMoverSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private SharedCombatModeSystem _combat = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ISharedPlayerManager _player = default!;
    [Dependency] private PullingSystem _pulling = default!; // SCM
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SCMWaterSystem _water = default!;
    // SCM-start
    [Dependency] private WGLiquidSystem _ocean = default!;
    [Dependency] private VehicleEngineSystem _engines = default!;
    private readonly List<Vector2i> _waterCells = new();
    // SCM-end

    private const float FixedStep = 1f / 60f;
    private const int MaxStepsPerFrame = 6;
    private const float MinSpeed = 0.01f;
    private const float MinMove = 0.0001f;
    private static readonly TimeSpan UnstickRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly float[] UnstickSteps = { 0.05f, 0.1f, 0.2f, 0.3f, 0.4f, 0.5f };
    private static readonly Vector2[] UnstickDirections =
    {
        new(1f, 0f), new(-1f, 0f), new(0f, 1f), new(0f, -1f),
        new(0.7071f, 0.7071f), new(-0.7071f, 0.7071f), new(0.7071f, -0.7071f), new(-0.7071f, -0.7071f),
    };
    // SCM-start
    private const float DriftTurnStartFraction = 0.6f;
    private const float DriftSpeedRange = 2f;
    private const float DriftResponseTime = 0.17f;
    // SCM-end
    private const float Clearance = PhysicsConstants.PolygonRadius * 0.75f;
    private const int MobPassMask = (int) CollisionGroup.MobMask;
    private const int MobPassLayer = (int) CollisionGroup.MobLayer;
    private const float LandingSpeed = 0.5f;

    private EntityQuery<FixturesComponent> _fixturesQuery;
    private EntityQuery<PhysicsComponent> _physicsQuery;

    private readonly HashSet<EntityUid> _intersecting = new(); // SCM

    public override void Initialize()
    {
        base.Initialize();

        _fixturesQuery = GetEntityQuery<FixturesComponent>();
        _physicsQuery = GetEntityQuery<PhysicsComponent>();

        SubscribeLocalEvent<GridVehicleMoverComponent, PreventCollideEvent>(OnPreventCollide);
        // SCM-start
        SubscribeLocalEvent<GridVehicleMoverComponent, TileFrictionEvent>(OnTowFriction);
        SubscribeLocalEvent<GridVehicleMoverComponent, PullStartedMessage>(OnTowStart);
        SubscribeLocalEvent<GridVehicleMoverComponent, PullStoppedMessage>(OnTowEnd);
        SubscribeLocalEvent<GridVehicleMoverComponent, VehicleEngineStartAttemptEvent>(OnStartInWater);
        SubscribeLocalEvent<HoverVehicleComponent, DamageChangedEvent>(OnHoverDamage);
        // SCM-end
        SubscribeAllEvent<VehicleSpeedLimitEvent>(OnSpeedLimit);
        SubscribeAllEvent<VehicleSteeringEvent>(OnSteering);
    }

    private void OnSteering(VehicleSteeringEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } driver ||
            !TryGetEntity(msg.Vehicle, out var vehicle) ||
            !TryComp<VehicleSeatsComponent>(vehicle, out var seats) || seats.Driver != driver ||
            !seats.CursorSteering || !HasComp<GridVehicleMoverComponent>(vehicle) ||
            !TryComp<VehicleCursorInputComponent>(driver, out var input)) // SCM
            return;

        // SCM-start
        Angle? heading = msg.Heading is { } angle && float.IsFinite(angle) && Math.Abs(angle) <= MathF.Tau &&
                         _combat.IsInCombatMode(driver) ? new Angle(angle) : null;
        if (heading == null && input.Heading == null)
            return;

        input.Heading = heading;
        input.Expires = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        Dirty(driver, input);
    }

    private Angle? GetCursorHeading(VehicleSeatsComponent seats)
    {
        if (seats.CursorSteering && seats.Driver is { } driver &&
            TryComp<VehicleCursorInputComponent>(driver, out var input) && _timing.CurTime < input.Expires &&
            _combat.IsInCombatMode(driver))
            return input.Heading;

        return null;
    }
    // SCM-end

    private void OnSpeedLimit(VehicleSpeedLimitEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user ||
            !TryGetEntity(msg.Vehicle, out var vehicle) ||
            !TryComp<VehicleSeatsComponent>(vehicle, out var seats) || seats.Driver != user ||
            !TryComp<GridVehicleMoverComponent>(vehicle, out var mover) ||
            !float.IsFinite(msg.Limit))
        {
            return;
        }

        var limit = Math.Clamp(msg.Limit, mover.MinSpeedLimit, 1f);
        if (MathHelper.CloseTo(mover.SpeedLimit, limit))
            return;

        mover.SpeedLimit = limit;
        Dirty(vehicle.Value, mover);
    }

    private void OnPreventCollide(Entity<GridVehicleMoverComponent> ent, ref PreventCollideEvent args)
    {
        if (args.Cancelled)
            return;

        // При буксировке корпус двигает физика, а не наземная проверка движения.
        if (!ent.Comp.Floating && args.OtherBody.BodyType == BodyType.Static && !_pulling.IsPulled(ent.Owner)) // SCM
        {
            args.Cancelled = true;
            return;
        }

        // SCM-start
        // Probe пропускает вещи на полу. Физика тоже не должна сдвигать их корпусом.
        if (!ent.Comp.Floating && args.OurFixture.Hard && args.OtherFixture.Hard &&
            args.OtherBody.BodyStatus == BodyStatus.OnGround &&
            HasComp<ItemComponent>(args.OtherEntity) && !Transform(args.OtherEntity).Anchored &&
            !HasComp<ProjectileComponent>(args.OtherEntity) && !HasComp<MobStateComponent>(args.OtherEntity))
        {
            args.Cancelled = true;
            return;
        }
        // SCM-end

        if (HasComp<MobStateComponent>(args.OtherEntity) &&
            (_mobState.IsDead(args.OtherEntity) || _standing.IsDown(args.OtherEntity)))
        {
            args.Cancelled = true;
        }
    }

    // SCM-start
    private void OnTowFriction(Entity<GridVehicleMoverComponent> ent, ref TileFrictionEvent args)
    {
        if (ent.Comp.Floating || !_pulling.IsPulled(ent.Owner) || !_physicsQuery.TryComp(ent.Owner, out var body))
            return;

        // Одинаковое сопротивление для разной массы. 1080 кг — предел для мотоцикла
        // (216 кг) на стандартном полу при 30 Гц, выше демпфирование насыщается.
        const float referenceMass = 1080f;
        args.Modifier *= referenceMass / MathF.Max(1f, body.Mass);
    }

    private void OnTowStart(Entity<GridVehicleMoverComponent> ent, ref PullStartedMessage args)
    {
        _physics.RegenerateContacts(ent.Owner);
    }

    private void OnTowEnd(Entity<GridVehicleMoverComponent> ent, ref PullStoppedMessage args)
    {
        if (TerminatingOrDeleted(ent.Owner) || ent.Comp.Floating || !_physicsQuery.TryComp(ent.Owner, out var body))
            return;

        _physics.SetLinearVelocity(ent.Owner, Vector2.Zero, body: body);
        _physics.RegenerateContacts(ent.Owner);
    }
    // SCM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _ramStarts.Clear();

        var query = EntityQueryEnumerator<GridVehicleMoverComponent, VehicleSeatsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var mover, out var seats, out var xform))
        {
            // SCM-start
            if (_net.IsClient && (!_timing.InPrediction || seats.Driver == null || seats.Driver != _player.LocalEntity))
                continue;

            if (_net.IsClient && !mover.Floating)
                ResetDriverLerp(uid, xform);

            // При посадке и смене гравитации режим меняется до первого шага.
            UpdateFloating((uid, mover, xform));
            // Check before input and towing, including coasting, reverse and a running engine at rest.
            var waterFactor = 1f;
            if (!mover.Floating && (mover.IsMoving || mover.CurrentSpeed != 0f || mover.ImpactVelocity != Vector2.Zero ||
                mover.AngularVelocityDegrees != 0f || mover.ImpactSpinDegrees != 0f ||
                TryComp<VehicleEngineComponent>(uid, out var engine) && engine.EngineOn))
            {
                waterFactor = OceanSpeedFactor(uid, mover, xform);
                if (waterFactor <= 0f)
                {
                    StopInWater(uid);
                    continue;
                }
            }

            // Снимаем сцепку до первого шага под тягой водителя, в том числе у ховера.
            if (_net.IsServer && TryComp<PullableComponent>(uid, out var tow) && tow.BeingPulled)
            {
                var control = GetInput(uid, seats);
                if (mover.IsMoving || mover.AngularVelocityDegrees != 0f || control.Throttle != 0f || control.Steering != 0f)
                    _pulling.TryStopPull(uid, tow);
            }

            if (mover.Floating || xform.GridUid is not { } grid || xform.ParentUid != grid)
                continue;
            // SCM-end

            var (throttle, steering, handbrake) = GetInput(uid, seats);

            // SCM-start
            if (mover.SelectHeadingAtRest && throttle == 0f && steering != 0f && !handbrake &&
                MathF.Abs(mover.CurrentSpeed) <= MinSpeed && seats.Driver is { } driverId &&
                TryComp<VehicleStartHeadingComponent>(driverId, out var selected))
            {
                selected.OffsetDegrees = MathF.IEEERemainder(
                    selected.OffsetDegrees + steering * mover.MaxRotationSpeedDegrees * frameTime, 360f);
                Dirty(driverId, selected);
                steering = 0f;
            }
            // SCM-end

            // -- Стоящую машину без нажатых клавиш считать незачем
            if (throttle == 0f && steering == 0f && handbrake == mover.Handbrake && !mover.IsMoving &&
                mover.CurrentSpeed == 0f && mover.AngularVelocityDegrees == 0f && mover.DriftDegrees == 0f &&
                mover.ImpactVelocity == Vector2.Zero && mover.ImpactSpinDegrees == 0f)
            {
                continue;
            }

            var wasMoving = mover.IsMoving;
            var wasDrifting = mover.DriftDegrees != 0f;
            var wasTurning = mover.AngularVelocityDegrees != 0f;
            var handbrakeChanged = mover.Handbrake != handbrake;
            mover.Handbrake = handbrake;

            var startPosition = xform.LocalPosition;
            var startRotation = xform.LocalRotation;

            // -- Число шагов только от длины тика: с накопителем перепроигранный тик считался иначе и угол прыгал назад
            var steps = Math.Clamp((int) MathF.Round(frameTime / FixedStep), 1, MaxStepsPerFrame);
            var stepTime = frameTime / steps;
            var hull = GetHull(uid, grid, xform);
            var speedMultiplier = throttle == 0f ? 1f : GetSpeedMultiplier(uid, mover, xform, waterFactor); // SCM
            // SCM-start
            if (!_net.IsClient && mover.CurrentSpeed != 0f)
                _ramStarts[uid] = GetRamMotion(mover, hull.GridPos + hull.GridRot.RotateVec(startPosition),
                    hull.GridRot + startRotation);

            for (var i = 0; i < steps; i++)
            {
                Step((uid, mover, xform), seats, hull, speedMultiplier, throttle, steering, handbrake, stepTime);
                if (xform.ParentUid == hull.Grid)
                    continue;

                // GridTraversal может сменить родителя прямо внутри SetLocalPositionNoLerp.
                // Следующая проба уже должна быть в системе координат нового грида.
                if (xform.GridUid is not { } nextGrid || xform.ParentUid != nextGrid || IsFloating(uid, xform))
                    break;

                hull = GetHull(uid, nextGrid, xform);
            }

            var hadImpact = xform.ParentUid == hull.Grid && AdvanceImpact(uid, mover, seats, hull, xform, frameTime);
            if (xform.ParentUid != grid)
            {
                // На границе космоса передаём ход физике в том же тике.
                // Стартовую позу старого грида нельзя подставлять в новый.
                xform.ActivelyLerping = false;
                UpdateFloating((uid, mover, xform));
            }
            else if (_net.IsClient)
            {
                // На старте не возвращаем стрелку на прежний угол на один кадр.
                if (mover.SelectHeadingAtRest && !wasMoving && mover.CurrentSpeed != 0f)
                    startRotation = xform.LocalRotation;
                LerpDriverPrediction(uid, xform, startPosition, startRotation);
            }
            // SCM-end

            mover.IsMoving = MathF.Abs(mover.CurrentSpeed) > MinSpeed;
            // SCM — в Step отпускание газа и нажатие против хода тормозят до остановки.
            mover.Braking = mover.IsMoving && throttle * mover.CurrentSpeed <= 0f;

            if (mover.IsMoving || wasMoving || wasDrifting || wasTurning || handbrakeChanged || hadImpact ||
                mover.AngularVelocityDegrees != 0f)
                Dirty(uid, mover);
        }

        if (_net.IsClient)
            FlushPredictedImpacts(); // SCM
    }

    // -- Водитель видит свою машину только по предсказанию: интерполяция серверного состояния показывала отстающую позу
    private void ResetDriverLerp(EntityUid uid, TransformComponent xform)
    {
        if (!xform.ActivelyLerping)
            return;

        if (xform.PredictedLerp && xform.LerpParent == xform.ParentUid && _timing.IsFirstTimePredicted) // SCM
        {
            var position = xform.NextPosition ?? xform.LocalPosition;
            var rotation = xform.NextRotation ?? xform.LocalRotation;
            xform.ActivelyLerping = false;
            _transform.SetLocalPositionNoLerp(uid, position, xform);
            if (xform.LerpParent == xform.ParentUid) // SCM
                _transform.SetLocalRotationNoLerp(uid, rotation, xform);
        }

        xform.ActivelyLerping = false;
    }

    // -- Позицию и угол интерполируем вместе: с одной из них движок тянул бы вторую к устаревшей цели
    private void LerpDriverPrediction(EntityUid uid, TransformComponent xform, Vector2 startPosition, Angle startRotation)
    {
        if (!_timing.IsFirstTimePredicted)
            return;

        var position = xform.LocalPosition;
        var rotation = xform.LocalRotation;
        if (position.EqualsApprox(startPosition) && rotation.EqualsApprox(startRotation))
            return;

        _transform.SetLocalPositionNoLerp(uid, startPosition, xform);
        _transform.SetLocalRotationNoLerp(uid, startRotation, xform);
        xform.ActivelyLerping = false;
        _transform.SetLocalPositionRotation(uid, position, rotation, xform);
    }

    public (float Throttle, float Steering, bool Handbrake) GetInput(EntityUid uid, VehicleSeatsComponent seats)
    {
        // SCM-start
        var buttons = default(MoveButtons);
        var throttle = 0f;
        Angle? cursor;
        if (seats.Driver is { } driver)
        {
            if (!TryComp<InputMoverComponent>(driver, out var input))
                return default;

            buttons = input.HeldMoveButtons;
            cursor = (buttons & (MoveButtons.Left | MoveButtons.Right)) == 0 ? GetCursorHeading(seats) : null;
            if ((cursor == null && (buttons & (MoveButtons.AnyDirection | MoveButtons.Walk)) == 0) ||
                !_actionBlocker.CanConsciouslyPerformAction(driver))
                return default;
        }
        else if (_net.IsServer && TryComp<VehicleAutopilotComponent>(uid, out var pilot) && pilot.Heading != null)
        {
            cursor = pilot.Heading;
            throttle = pilot.Throttle;
        }
        else
            return default;
        // SCM-end

        var ev = new VehicleCanMoveEvent();
        RaiseLocalEvent(uid, ref ev);
        if (ev.Cancelled)
            return (0f, 0f, false);

        var steering = 0f;

        if ((buttons & MoveButtons.Up) != 0)
            throttle += 1f;
        if ((buttons & MoveButtons.Down) != 0)
            throttle -= 1f;
        if ((buttons & MoveButtons.Left) != 0)
            steering += 1f;
        if ((buttons & MoveButtons.Right) != 0)
            steering -= 1f;

        if (cursor is { } heading && TryComp<GridVehicleMoverComponent>(uid, out var mover)) // SCM
        {
            // SCM-start
            var from = _transform.GetWorldRotation(uid);
            var selecting = mover.SelectHeadingAtRest && !mover.Floating && MathF.Abs(mover.CurrentSpeed) <= MinSpeed;
            if (selecting && TryComp<VehicleStartHeadingComponent>(seats.Driver, out var selected))
                from += Angle.FromDegrees(selected.OffsetDegrees);

            var delta = (float) Angle.ShortestDistance(from, heading).Degrees;
            if (MathF.Abs(delta) > 1f && (mover.Floating || mover.PivotRotationSpeedDegrees > 0 || selecting ||
                                          MathF.Abs(mover.CurrentSpeed) > MinSpeed || throttle != 0))
            {
                // Замедляем поворот до цели с учётом инерции руля. На заднем ходу наводим нос.
                var speed = MathF.Max(1f, mover.MaxRotationSpeedDegrees);
                var decel = MathF.Max(1f, mover.RotationAccelerationDegrees);
                var limit = MathF.Sqrt(2f * decel * MathF.Abs(delta));
                steering = MathF.CopySign(MathF.Min(MathF.Min(limit, MathF.Abs(delta) * 6f) / speed, 1f), delta);
                if (!mover.Floating && (mover.CurrentSpeed < -MinSpeed || selecting && throttle < 0))
                    steering = -steering;
            }
            // SCM-end
        }

        return (throttle, steering, (buttons & MoveButtons.Walk) != 0);
    }

    // SCM-start
    // Ограничиваем путь самой удалённой точки корпуса, включая поворот на месте.
    private static int ProbeCount(GridVehicleMoverComponent mover, in Hull hull, float travel, float degrees)
    {
        if (degrees != 0f)
        {
            var bounds = hull.Bounds;
            var radius = (Vector2.Abs(bounds.Center) + bounds.Size * 0.5f).Length();
            travel += radius * MathF.Abs(MathHelper.DegreesToRadians(degrees));
        }

        return Math.Max(1, (int) MathF.Ceiling(travel / Math.Clamp(mover.ProbeStep, 0.02f, 0.5f)));
    }
    // SCM-end

    private void Step(
        Entity<GridVehicleMoverComponent, TransformComponent> ent,
        VehicleSeatsComponent seats,
        in Hull hull,
        float speedMultiplier,
        float throttle,
        float steering,
        bool handbrake,
        float dt)
    {
        var (uid, mover, xform) = ent;

        var rotation = xform.LocalRotation;
        var position = xform.LocalPosition;

        var stopped = MathF.Abs(mover.CurrentSpeed) <= MinSpeed; // SCM
        if (!stopped)
        {
            var reversing = mover.CurrentSpeed < -MinSpeed;
            var target = (reversing ? -steering : steering) * mover.MaxRotationSpeedDegrees;

            var accel = steering == 0f ? mover.RotationDecelerationDegrees : mover.RotationAccelerationDegrees;
            mover.AngularVelocityDegrees = StepTowards(mover.AngularVelocityDegrees, target, accel * dt);
        }
        else if (mover.PivotRotationSpeedDegrees > 0f && !handbrake)
        {
            var accel = steering == 0f ? mover.RotationDecelerationDegrees : mover.RotationAccelerationDegrees;
            mover.AngularVelocityDegrees = StepTowards(mover.AngularVelocityDegrees, steering * mover.PivotRotationSpeedDegrees, accel * dt);
        }
        else
        {
            mover.AngularVelocityDegrees = 0f;
        }

        if (steering == 0f && throttle != 0f && mover.DriftDegrees == 0f && mover.AlignmentAssistDegrees > 0f &&
            GetCursorHeading(seats) == null && // SCM
            MathF.Abs(mover.CurrentSpeed) > MinSpeed &&
            MathF.Abs(mover.CurrentSpeed) <= mover.AlignmentAssistMaxSpeed)
        {
            var delta = Angle.ShortestDistance(rotation, rotation.GetCardinalDir().ToAngle()).Degrees;
            if (Math.Abs(delta) <= mover.AlignmentAssistDegrees)
                mover.AngularVelocityDegrees = (float) Math.Clamp(delta / dt, -30, 30);
        }

        var turned = 0f;
        if (MathF.Abs(mover.AngularVelocityDegrees) > 0.001f)
        {
            // SCM-start
            var turn = mover.AngularVelocityDegrees * dt;
            var probes = ProbeCount(mover, hull, 0f, turn);
            for (var i = 0; i < probes; i++)
            {
                var desired = rotation + Angle.FromDegrees(turn / probes);
                if (!Probe(uid, mover, seats, hull, position, desired, true, out _, turnFrom: rotation))
                {
                    mover.AngularVelocityDegrees = 0f;
                    if (TryUnstick(uid, mover, seats, hull, ref position, rotation))
                    {
                        _transform.SetLocalPositionNoLerp(uid, position, xform);
                        if (xform.ParentUid != hull.Grid)
                            return;
                    }
                    break;
                }

                turned += turn / probes;
                rotation = desired;
            }

            if (turned != 0f)
                _transform.SetLocalRotationNoLerp(uid, rotation, xform);
            // SCM-end
        }

        UpdateDrift(mover, handbrake, turned, dt); // SCM

        // SCM-start
        var maxSpeed = mover.EffectiveMaxSpeed * speedMultiplier * mover.SpeedLimit;
        var maxReverse = MathF.Min(mover.MaxReverseSpeed * mover.ModuleSpeedMultiplier * speedMultiplier, maxSpeed);
        // SCM-end

        float targetSpeed;
        float rate;
        // SCM-start
        if (handbrake && TryComp<HoverVehicleComponent>(uid, out var hover))
        {
            targetSpeed = 0f;
            rate = hover.BrakeDeceleration(mover.EffectiveMaxSpeed);
        }
        // SCM-end
        else if (throttle == 0f || throttle * mover.CurrentSpeed < 0f)
        {
            targetSpeed = 0f;
            rate = mover.Deceleration + (handbrake ? mover.HandbrakeDeceleration : 0f);
        }
        else
        {
            targetSpeed = throttle > 0f ? maxSpeed : -maxReverse;
            rate = (throttle > 0f ? mover.Acceleration : mover.ReverseAcceleration) * mover.ModuleAccelerationMultiplier; // SCM
            if (handbrake)
            {
                targetSpeed *= mover.HandbrakeSpeedScale;
                rate *= mover.HandbrakeAccelerationScale;
            }

            if (MathF.Abs(mover.CurrentSpeed) > MathF.Abs(targetSpeed))
                rate = handbrake ? mover.HandbrakeDeceleration : mover.Deceleration;
        }

        mover.CurrentSpeed = StepTowards(mover.CurrentSpeed, targetSpeed, rate * dt);

        if (mover.DriftDegrees != 0f)
        {
            var drag = mover.DriftDrag * MathF.Abs(MathF.Sin(MathHelper.DegreesToRadians(mover.DriftDegrees))) * dt;
            if (handbrake && throttle * mover.CurrentSpeed > 0f)
                drag = MathF.Min(drag, rate * dt * 0.75f);
            mover.CurrentSpeed = StepTowards(mover.CurrentSpeed, 0f, drag);
        }

        var travel = MathF.Abs(mover.CurrentSpeed) * dt;
        if (travel <= MinMove)
            return;

        // SCM-start
        if (stopped && mover.SelectHeadingAtRest && seats.Driver is { } driver &&
            TryComp<VehicleStartHeadingComponent>(driver, out var selected) && selected.OffsetDegrees != 0f)
        {
            // До первого шага проверяем всю дугу без тарана и без выталкивания из препятствия.
            var turn = selected.OffsetDegrees;
            var probes = ProbeCount(mover, hull, 0f, turn);
            for (var i = 1; i <= probes; i++)
            {
                var desired = rotation + Angle.FromDegrees(turn * i / probes);
                if (!CanOccupy(uid, mover, seats, hull, position, desired))
                {
                    mover.CurrentSpeed = 0f;
                    return;
                }
            }

            rotation += Angle.FromDegrees(turn);
            if (!CanOccupy(uid, mover, seats, hull, position + rotation.ToWorldVec() * (mover.CurrentSpeed * dt), rotation))
            {
                mover.CurrentSpeed = 0f;
                return;
            }

            _transform.SetLocalRotationNoLerp(uid, rotation, xform);
            selected.OffsetDegrees = 0f;
            Dirty(driver, selected);
        }
        // SCM-end

        var heading = rotation - Angle.FromDegrees(mover.DriftDegrees);
        var forward = heading.ToWorldVec() * MathF.Sign(mover.CurrentSpeed);
        var start = position;
        var steps = ProbeCount(mover, hull, travel, 0f);
        var lastGood = start;
        var blocked = false;

        var stepDelta = forward * (travel / steps);
        for (var i = 0; i < steps; i++)
        {
            if (!Probe(uid, mover, seats, hull, lastGood + stepDelta, rotation, true, out var candidate, stepDelta))
            {
                blocked = true;
                break;
            }

            lastGood = candidate;
        }

        // SCM-start
        if (blocked && lastGood == start && !TryUnstick(uid, mover, seats, hull, ref lastGood, rotation) &&
            steering != 0f && throttle != 0f && !handbrake && turned == 0f &&
            !mover.SelectHeadingAtRest && mover.PivotRotationSpeedDegrees == 0f && MathF.Abs(mover.CurrentSpeed) < 0.5f)
        {
            // В тесном углу ход сбрасывается раньше, чем руль успевает повернуть корпус.
            var correction = steering * throttle * MathF.Min(15f, mover.MaxRotationSpeedDegrees) * dt;
            var desired = rotation + Angle.FromDegrees(correction);
            if (CanOccupy(uid, mover, seats, hull, position, desired))
                _transform.SetLocalRotationNoLerp(uid, desired, xform);
        }
        // SCM-end

        if (lastGood != start)
            _transform.SetLocalPositionNoLerp(uid, lastGood, xform);

        if (blocked)
        {
            mover.CurrentSpeed = 0f;
            mover.DriftDegrees = 0f;
        }

        _physics.WakeBody(uid);
    }

    // -- Корпус уже залез в препятствие (стену построили вплотную, дверь закрылась на машине): тогда любая поза занята и машина
    // -- стоит намертво. Только в этом случае выталкиваем её в ближайшее свободное место; обычное касание стены не трогаем
    private bool TryUnstick(
        EntityUid uid,
        GridVehicleMoverComponent mover,
        VehicleSeatsComponent seats,
        in Hull hull,
        ref Vector2 position,
        Angle rotation)
    {
        var now = _timing.CurTime;
        if (TryComp<VehicleRamContactsComponent>(uid, out var contacts) &&
            now < contacts.UnstickRetryAt && contacts.UnstickGrid == GetNetEntity(hull.Grid) &&
            contacts.UnstickCheckedPosition.EqualsApprox(position, 0.001) &&
            contacts.UnstickCheckedRotation.EqualsApprox(rotation, 0.001))
        {
            return false;
        }

        if (CanOccupy(uid, mover, seats, hull, position, rotation))
            return false;

        foreach (var distance in UnstickSteps)
        {
            foreach (var direction in UnstickDirections)
            {
                // SCM-start
                // Стены ориентированы по гриду, а не по осям повёрнутого корпуса.
                var candidate = position + direction * distance;
                if (!CanOccupy(uid, mover, seats, hull, candidate, rotation))
                {
                    candidate = position + rotation.RotateVec(direction) * distance;
                    if (!CanOccupy(uid, mover, seats, hull, candidate, rotation))
                        continue;
                }

                position = candidate;
                return true;
                // SCM-end
            }
        }

        // Запоминаем только полностью неудачный поиск, не касание стены и не выход из неё.
        contacts ??= EnsureComp<VehicleRamContactsComponent>(uid);
        contacts.UnstickGrid = GetNetEntity(hull.Grid);
        contacts.UnstickCheckedPosition = position;
        contacts.UnstickCheckedRotation = rotation;
        contacts.UnstickRetryAt = now + UnstickRetryDelay;
        Dirty(uid, contacts);
        return false;
    }

    // SCM-start
    internal static void UpdateDrift(GridVehicleMoverComponent mover, bool handbrake, float turned, float dt,
        HoverVehicleComponent? flight = null, float flightSpeed = 0f)
    {
        var speed = flight == null ? MathF.Abs(mover.CurrentSpeed) : flightSpeed;
        var threshold = flight?.DriftMinSpeed ?? mover.DriftMinSpeed;
        var maxTurn = flight?.RotationSpeedDegrees ?? mover.MaxRotationSpeedDegrees;
        if (speed <= MinSpeed || threshold <= 0f)
        {
            mover.DriftDegrees = 0f;
            return;
        }

        var current = mover.DriftDegrees;
        var target = 0f;
        var rate = flight?.DriftRecoverDegrees ?? mover.DriftRecoverDegrees;
        var minSpeed = handbrake ? mover.HandbrakeDriftMinSpeed : threshold;
        if (speed > minSpeed && turned != 0f)
        {
            // Реальный поворот корпуса учитывает и инерцию руля, и упор в препятствие.
            var turnRate = MathF.Abs(turned) / dt;
            var grip = (flight?.DriftGripDegrees ?? mover.DriftGripDegrees) * (handbrake ? 0.75f : 1f);
            var minTurn = MathF.Max(grip, maxTurn * DriftTurnStartFraction);
            var range = handbrake
                ? threshold - minSpeed
                : MathF.Min(DriftSpeedRange, (flight?.MaxSpeed ?? mover.MaxSpeed) - minSpeed);
            var speedSlip = SmoothSlip(speed - minSpeed, range);
            var slip = speedSlip * SmoothSlip(turnRate - minTurn, maxTurn - minTurn);
            target = MathF.CopySign((flight?.DriftMaxDegrees ?? mover.DriftMaxDegrees) * (handbrake ? 0.6f : 1f) * slip, turned);

            var build = MathF.Max(0f, turnRate - grip) * slip;
            if (current * target < 0f)
            {
                // При перекладке замедляем возврат до скорости набора следующего заноса.
                rate = MathF.Max(build, MathF.Min(rate, MathF.Abs(current) / DriftResponseTime));
            }
            else if (MathF.Abs(target) > MathF.Abs(current))
                rate = build;
            else if (current * turned > 0f && maxTurn > 0f)
            {
                // Курс меняют и поворот корпуса, и возврат сцепления. Разводим их пики.
                rate *= 1f - speedSlip * MathF.Min(1f, turnRate / maxTurn);
            }
        }

        if (current == target)
            return;

        // На подходе к нужному углу плавно замедляем снос и возврат сцепления.
        var delta = MathF.Abs(target - current);
        var step = MathF.Min(rate, delta / DriftResponseTime) * dt;
        mover.DriftDegrees = StepTowards(current, target, step);
        if (target == 0f && MathF.Abs(mover.DriftDegrees) < 0.05f)
            mover.DriftDegrees = 0f;
    }

    private static float SmoothSlip(float value, float range)
    {
        var t = Math.Clamp(value / MathF.Max(range, 0.01f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
    // SCM-end

    // SCM-start
    private void OnStartInWater(Entity<GridVehicleMoverComponent> ent, ref VehicleEngineStartAttemptEvent args)
    {
        if (OceanSpeedFactor(ent, ent.Comp, Transform(ent)) <= 0f)
            args.Cancelled = true;
    }

    private void OnHoverDamage(Entity<HoverVehicleComponent> ent, ref DamageChangedEvent args)
    {
        if (_net.IsClient || !args.DamageIncreased || !TryComp<GridVehicleMoverComponent>(ent, out var mover) ||
            !TryComp<VehicleEngineComponent>(ent, out var engine) || !engine.EngineOn)
            return;

        if (OceanSpeedFactor(ent, mover, Transform(ent), ignoreLift: true) <= 0f)
            StopInWater(ent);
    }

    /// <summary>Use the actual contact patch on both sides of prediction. A partly grounded hull can back out.</summary>
    private float OceanSpeedFactor(EntityUid uid, GridVehicleMoverComponent mover, TransformComponent xf, bool ignoreLift = false)
    {
        if (xf.GridUid is not { } grid || xf.ParentUid != grid)
            return 1f;
        if (HasComp<WGSwimBelowComponent>(grid))
            return _ocean.OpenSea(xf) ? 0f : 1f;
        if (!HasComp<WGSwimSurfaceComponent>(grid) || !ignoreLift && _ocean.Hovers(uid))
            return 1f;

        if (!TryGetVehicleFootprint(uid, grid, _waterCells))
            _waterCells.Add(xf.LocalPosition.Floored());

        var hover = HasComp<HoverVehicleComponent>(uid);
        var stall = hover ? WGSwimming.MinimumDepth : Math.Clamp(mover.StallDepth, 0.01f, WGSwimming.MinimumDepth);
        var traction = 0f;
        foreach (var cell in _waterCells)
        {
            var depth = _ocean.VehicleWaterAt(grid, cell).Depth;
            if (depth < stall)
                traction += Math.Clamp(1f - depth * mover.WaterDrag, 0.1f, 1f);
        }

        return traction <= 0f ? 0f : Math.Max(0.1f, traction / _waterCells.Count);
    }

    public void StopInWater(EntityUid uid)
    {
        if (!TryComp<GridVehicleMoverComponent>(uid, out var mover))
            return;
        _engines.Stall(uid);
        mover.IsMoving = false;
        mover.Handbrake = false;
        mover.HoverThrusting = false;
        mover.ImpactVelocity = Vector2.Zero;
        mover.ImpactSpinDegrees = 0f;
        Stop(uid, mover);
    }
    // SCM-end

    private float GetSpeedMultiplier(EntityUid uid, GridVehicleMoverComponent mover, TransformComponent xform, float waterFactor) // SCM
    {
        var speed = 1f;

        if (TryComp<VehicleOverchargeComponent>(uid, out var overcharge) && _timing.CurTime < overcharge.ActiveUntil)
            speed *= overcharge.SpeedMultiplier;

        if (TryComp<VehicleRamContactsComponent>(uid, out var contacts) && _timing.CurTime < contacts.SmashSlowUntil)
            speed *= contacts.SmashSlowMultiplier;

        if (TryComp<VehicleIntegrityComponent>(uid, out var integrity) &&
            TryComp<DamageableComponent>(uid, out var damageable) &&
            integrity.MaxIntegrity > 0f)
        {
            var ratio = Math.Clamp(1f - damageable.TotalDamage.Float() / integrity.MaxIntegrity, 0f, 1f);
            if (ratio < mover.FullSpeedIntegrityFraction && mover.FullSpeedIntegrityFraction > 0f)
                speed *= MathHelper.Lerp(mover.SpeedAtZeroIntegrity, 1f, ratio / mover.FullSpeedIntegrityFraction);
        }

        // SCM: retain grounded terrain penalties without stacking a second water slowdown.
        if (!HasComp<HoverVehicleComponent>(uid))
            speed *= Math.Min(waterFactor, _water.GetVehicleSpeedFactor(uid, mover.WeightClass, xform)); // SCM

        return speed;
    }

    public bool IsFloating(EntityUid uid, TransformComponent xform)
    {
        return xform.GridUid is not { } grid || xform.ParentUid != grid || !_gravity.EntityGridOrMapHaveGravity(uid);
    }

    private void UpdateFloating(Entity<GridVehicleMoverComponent, TransformComponent> ent)
    {
        var (uid, mover, xform) = ent;
        var floating = IsFloating(uid, xform);
        if (floating == mover.Floating || !_physicsQuery.TryComp(uid, out var body))
            return;

        var heading = _transform.GetWorldRotation(xform) - Angle.FromDegrees(mover.DriftDegrees);
        if (floating)
        {
            // SCM-start
            if (mover.SelectHeadingAtRest && TryComp<VehicleSeatsComponent>(uid, out var seats) &&
                seats.Driver is { } driver && TryComp<VehicleStartHeadingComponent>(driver, out var selected) &&
                selected.OffsetDegrees != 0f)
            {
                selected.OffsetDegrees = 0f;
                Dirty(driver, selected);
            }

            // При смене родителя физика уже учла скорость точки на движущемся шаттле.
            var velocity = body.LinearVelocity + heading.ToWorldVec() * mover.CurrentSpeed + mover.ImpactVelocity;
            _physics.SetLinearVelocity(uid, velocity, body: body);
            // SCM-end
            mover.CurrentSpeed = 0f;
        }
        else
        {
            var velocity = body.LinearVelocity;
            if (velocity.Length() > LandingSpeed)
            {
                var along = Vector2.Dot(velocity, heading.ToWorldVec());
                mover.CurrentSpeed = Math.Clamp(along, -mover.MaxReverseSpeed * mover.ModuleSpeedMultiplier, mover.EffectiveMaxSpeed);
            }

            _physics.SetLinearVelocity(uid, Vector2.Zero, body: body);
        }

        mover.AngularVelocityDegrees = 0f;
        mover.DriftDegrees = 0f;
        // SCM-start
        // У корпуса фиксировано вращение. Остаток наземного удара при посадке не воспроизводим.
        mover.ImpactVelocity = Vector2.Zero;
        mover.ImpactSpinDegrees = 0f;
        mover.HoverThrusting = false;
        mover.Braking = false; // SCM
        // SCM-end
        mover.Floating = floating;
        mover.IsMoving = MathF.Abs(mover.CurrentSpeed) > MinSpeed;
        _physics.SetAngularVelocity(uid, 0f, body: body);
        _physics.WakeBody(uid, body: body);
        _physics.RegenerateContacts(uid);
        Dirty(uid, mover);
    }

    // -- Машина двигается через трансформ, физической скорости у неё и пассажиров нет: эффектам отдаём её вручную
    public Vector2 GetCarrierVelocity(EntityUid entity)
    {
        var parent = Transform(entity).ParentUid;
        if (!TryComp<GridVehicleMoverComponent>(parent, out var mover) || MathF.Abs(mover.CurrentSpeed) <= MinSpeed)
            return Vector2.Zero;

        var heading = _transform.GetWorldRotation(parent) - Angle.FromDegrees(mover.DriftDegrees);
        return heading.ToWorldVec() * mover.CurrentSpeed;
    }

    public void Stop(EntityUid uid, GridVehicleMoverComponent? mover = null)
    {
        if (!Resolve(uid, ref mover, false))
            return;

        mover.CurrentSpeed = 0f;
        mover.Braking = false; // SCM
        mover.AngularVelocityDegrees = 0f;
        mover.DriftDegrees = 0f;
        Dirty(uid, mover);
    }

    internal static float StepTowards(float current, float target, float maxDelta) // SCM
    {
        if (current < target)
            return MathF.Min(current + maxDelta, target);

        if (current > target)
            return MathF.Max(current - maxDelta, target);

        return current;
    }
}
