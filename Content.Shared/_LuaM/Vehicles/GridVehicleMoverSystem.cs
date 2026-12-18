/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared._LuaM.Water;
using Content.Shared.ActionBlocker;
using Content.Shared.Damage;
using Content.Shared.CombatMode;
using Content.Shared.Ghost;
using Content.Shared.Gravity;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Pulling.Events;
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

namespace Content.Shared._LuaM.Vehicles;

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
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private LuaMWaterSystem _water = default!;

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
    private const float HardTurnFraction = 0.8f;
    private const float Clearance = PhysicsConstants.PolygonRadius * 0.75f;
    private const int MobPassMask = (int) CollisionGroup.MobMask;
    private const int MobPassLayer = (int) CollisionGroup.MobLayer;
    private const float LandingSpeed = 0.5f;

    private EntityQuery<FixturesComponent> _fixturesQuery;
    private EntityQuery<PhysicsComponent> _physicsQuery;

    private readonly HashSet<Entity<PhysicsComponent>> _intersecting = new();

    public override void Initialize()
    {
        base.Initialize();

        _fixturesQuery = GetEntityQuery<FixturesComponent>();
        _physicsQuery = GetEntityQuery<PhysicsComponent>();

        SubscribeLocalEvent<GridVehicleMoverComponent, PreventCollideEvent>(OnPreventCollide);
        SubscribeLocalEvent<GridVehicleMoverComponent, BeingPulledAttemptEvent>((_, _, args) => OnBeingPulledAttempt(args));
        SubscribeAllEvent<VehicleSpeedLimitEvent>(OnSpeedLimit);
        SubscribeAllEvent<VehicleSteeringEvent>(OnSteering);
    }

    private void OnSteering(VehicleSteeringEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } driver ||
            !TryGetEntity(msg.Vehicle, out var vehicle) ||
            !TryComp<VehicleSeatsComponent>(vehicle, out var seats) || seats.Driver != driver ||
            !seats.CursorSteering || !HasComp<GridVehicleMoverComponent>(vehicle))
            return;

        seats.CursorHeading = msg.Heading is { } angle && float.IsFinite(angle) && Math.Abs(angle) <= MathF.Tau &&
                              _combat.IsInCombatMode(driver) ? new Angle(angle) : null;
        seats.CursorExpires = _timing.CurTime + TimeSpan.FromSeconds(0.5);
    }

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

        if (!ent.Comp.Floating && args.OtherBody.BodyType == BodyType.Static)
        {
            args.Cancelled = true;
            return;
        }

        if (HasComp<MobStateComponent>(args.OtherEntity) &&
            (_mobState.IsDead(args.OtherEntity) || _standing.IsDown(args.OtherEntity)))
        {
            args.Cancelled = true;
        }
    }

    private void OnBeingPulledAttempt(BeingPulledAttemptEvent args)
    {
        if (!HasComp<GhostComponent>(args.Puller))
            args.Cancel();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _ramStarts.Clear();

        var query = EntityQueryEnumerator<GridVehicleMoverComponent, VehicleSeatsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var mover, out var seats, out var xform))
        {
            // LuaM-start
            if (_net.IsClient && (!_timing.InPrediction || seats.Driver == null || seats.Driver != _player.LocalEntity))
                continue;

            if (_net.IsClient && !mover.Floating)
                ResetDriverLerp(uid, xform);

            // При посадке и смене гравитации режим меняется до первого шага.
            UpdateFloating((uid, mover, xform));
            if (mover.Floating || xform.GridUid is not { } grid || xform.ParentUid != grid)
                continue;
            // LuaM-end

            var (throttle, steering, handbrake) = GetInput(uid, seats);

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
            var speedMultiplier = GetSpeedMultiplier(uid, mover);
            // LuaM-start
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
                LerpDriverPrediction(uid, xform, startPosition, startRotation);
            }
            // LuaM-end

            mover.IsMoving = MathF.Abs(mover.CurrentSpeed) > MinSpeed;
            // LuaM — в Step отпускание газа и нажатие против хода тормозят до остановки.
            mover.Braking = mover.IsMoving && throttle * mover.CurrentSpeed <= 0f;
            if (mover.IsMoving != wasMoving)
            {
                var ev = new SpriteMoveEvent(mover.IsMoving);
                RaiseLocalEvent(uid, ref ev);
            }

            if (mover.IsMoving || wasMoving || wasDrifting || wasTurning || handbrakeChanged || hadImpact ||
                mover.AngularVelocityDegrees != 0f)
                Dirty(uid, mover);
        }
    }

    // -- Водитель видит свою машину только по предсказанию: интерполяция серверного состояния показывала отстающую позу
    private void ResetDriverLerp(EntityUid uid, TransformComponent xform)
    {
        if (!xform.ActivelyLerping)
            return;

        if (xform.PredictedLerp && xform.LerpParent == xform.ParentUid && _timing.IsFirstTimePredicted) // LuaM
        {
            var position = xform.NextPosition ?? xform.LocalPosition;
            var rotation = xform.NextRotation ?? xform.LocalRotation;
            xform.ActivelyLerping = false;
            _transform.SetLocalPositionNoLerp(uid, position, xform);
            if (xform.LerpParent == xform.ParentUid) // LuaM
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
        if (seats.Driver is not { } driver ||
            !TryComp<InputMoverComponent>(driver, out var input))
        {
            return (0f, 0f, false);
        }

        var buttons = input.HeldMoveButtons;
        var follow = seats.CursorSteering && seats.CursorHeading.HasValue && _timing.CurTime < seats.CursorExpires &&
                     (buttons & (MoveButtons.Left | MoveButtons.Right)) == 0 && _combat.IsInCombatMode(driver);
        if ((!follow && (buttons & (MoveButtons.AnyDirection | MoveButtons.Walk)) == 0) ||
            !_actionBlocker.CanConsciouslyPerformAction(driver))
        {
            return (0f, 0f, false);
        }

        var ev = new VehicleCanMoveEvent();
        RaiseLocalEvent(uid, ref ev);
        if (ev.Cancelled)
            return (0f, 0f, false);

        var throttle = 0f;
        var steering = 0f;

        if ((buttons & MoveButtons.Up) != 0)
            throttle += 1f;
        if ((buttons & MoveButtons.Down) != 0)
            throttle -= 1f;
        if ((buttons & MoveButtons.Left) != 0)
            steering += 1f;
        if ((buttons & MoveButtons.Right) != 0)
            steering -= 1f;

        if (follow && seats.CursorHeading is { } heading && TryComp<GridVehicleMoverComponent>(uid, out var mover))
        {
            var delta = (float) Angle.ShortestDistance(_transform.GetWorldRotation(uid), heading).Degrees;
            if (MathF.Abs(delta) > 1f && (mover.Floating || mover.PivotRotationSpeedDegrees > 0 ||
                                          MathF.Abs(mover.CurrentSpeed) > MinSpeed || throttle != 0))
            {
                // Замедляем поворот до цели с учётом инерции руля. На заднем ходу наводим нос.
                var speed = MathF.Max(1f, mover.MaxRotationSpeedDegrees);
                var decel = MathF.Max(1f, mover.RotationAccelerationDegrees);
                var limit = MathF.Sqrt(2f * decel * MathF.Abs(delta));
                steering = MathF.CopySign(MathF.Min(MathF.Min(limit, MathF.Abs(delta) * 6f) / speed, 1f), delta);
                if (!mover.Floating && mover.CurrentSpeed < -MinSpeed)
                    steering = -steering;
            }
        }

        return (throttle, steering, (buttons & MoveButtons.Walk) != 0);
    }

    // LuaM-start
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
    // LuaM-end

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

        if (MathF.Abs(mover.CurrentSpeed) > MinSpeed)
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
            !(seats.CursorSteering && seats.CursorHeading.HasValue && _timing.CurTime < seats.CursorExpires &&
              _combat.IsInCombatMode(seats.Driver)) &&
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
            // LuaM-start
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
            // LuaM-end
        }

        UpdateDrift(mover, steering, handbrake, turned, dt);

        var maxSpeed = mover.MaxSpeed * speedMultiplier * mover.SpeedLimit;
        var maxReverse = MathF.Min(mover.MaxReverseSpeed * speedMultiplier, maxSpeed);

        float targetSpeed;
        float rate;
        if (throttle == 0f || throttle * mover.CurrentSpeed < 0f)
        {
            targetSpeed = 0f;
            rate = mover.Deceleration + (handbrake ? mover.HandbrakeDeceleration : 0f);
        }
        else
        {
            targetSpeed = throttle > 0f ? maxSpeed : -maxReverse;
            rate = throttle > 0f ? mover.Acceleration : mover.ReverseAcceleration;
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

        // LuaM-start
        if (blocked && lastGood == start && !TryUnstick(uid, mover, seats, hull, ref lastGood, rotation) &&
            steering != 0f && throttle != 0f && !handbrake && turned == 0f &&
            mover.PivotRotationSpeedDegrees == 0f && MathF.Abs(mover.CurrentSpeed) < 0.5f)
        {
            // В тесном углу ход сбрасывается раньше, чем руль успевает повернуть корпус.
            var correction = steering * throttle * MathF.Min(15f, mover.MaxRotationSpeedDegrees) * dt;
            var desired = rotation + Angle.FromDegrees(correction);
            if (CanOccupy(uid, mover, seats, hull, position, desired))
                _transform.SetLocalRotationNoLerp(uid, desired, xform);
        }
        // LuaM-end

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
                // LuaM-start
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
                // LuaM-end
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

    // -- Занос: при резком повороте на скорости или с ручником корпус поворачивается быстрее, чем меняется направление движения
    private static void UpdateDrift(GridVehicleMoverComponent mover, float steering, bool handbrake, float turned, float dt)
    {
        var speed = MathF.Abs(mover.CurrentSpeed);
        var minSpeed = handbrake ? mover.HandbrakeDriftMinSpeed : mover.DriftMinSpeed;
        var sliding = mover.DriftMinSpeed > 0f && steering != 0f && speed > minSpeed &&
                      MathF.Abs(mover.AngularVelocityDegrees) >= mover.MaxRotationSpeedDegrees * HardTurnFraction;

        if (!sliding && mover.DriftDegrees == 0f)
            return;

        var grip = sliding ? mover.DriftGripDegrees : mover.DriftRecoverDegrees;
        var limit = mover.DriftMaxDegrees;
        if (sliding && handbrake)
        {
            // На малом ходу колёса держат курс. С ростом скорости разрешаем больший снос.
            var slip = Math.Clamp((speed - minSpeed) / MathF.Max(1f, mover.DriftMinSpeed - minSpeed), 0f, 1f);
            grip = float.Lerp(mover.MaxRotationSpeedDegrees, mover.DriftGripDegrees * 0.75f, slip);
            // Не обрываем уже начавшийся занос при нажатии ручника.
            limit = MathF.Max(limit * 0.6f * slip, MathF.Abs(mover.DriftDegrees) - mover.DriftRecoverDegrees * dt);
        }

        var drift = StepTowards(mover.DriftDegrees + turned, 0f, grip * dt);
        mover.DriftDegrees = Math.Clamp(drift, -limit, limit);

        if (MathF.Abs(mover.CurrentSpeed) <= MinSpeed)
            mover.DriftDegrees = 0f;
    }

    private float GetSpeedMultiplier(EntityUid uid, GridVehicleMoverComponent mover)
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

        // -- В воде колёсная техника вязнет: чем легче машина, тем сильнее, набранная скорость гасится торможением
        if (!HasComp<HoverVehicleComponent>(uid))
            speed *= _water.GetVehicleSpeedFactor(uid, mover.WeightClass);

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
            // LuaM-start
            // При смене родителя физика уже учла скорость точки на движущемся шаттле.
            var velocity = body.LinearVelocity + heading.ToWorldVec() * mover.CurrentSpeed + mover.ImpactVelocity;
            _physics.SetLinearVelocity(uid, velocity, body: body);
            // LuaM-end
            mover.CurrentSpeed = 0f;
        }
        else
        {
            var velocity = body.LinearVelocity;
            if (velocity.Length() > LandingSpeed)
            {
                var along = Vector2.Dot(velocity, heading.ToWorldVec());
                mover.CurrentSpeed = Math.Clamp(along, -mover.MaxReverseSpeed, mover.MaxSpeed);
            }

            _physics.SetLinearVelocity(uid, Vector2.Zero, body: body);
        }

        mover.AngularVelocityDegrees = 0f;
        mover.DriftDegrees = 0f;
        // LuaM-start
        // У корпуса фиксировано вращение. Остаток наземного удара при посадке не воспроизводим.
        mover.ImpactVelocity = Vector2.Zero;
        mover.ImpactSpinDegrees = 0f;
        mover.HoverThrusting = false;
        mover.Braking = false; // LuaM
        // LuaM-end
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
        mover.Braking = false; // LuaM
        mover.AngularVelocityDegrees = 0f;
        mover.DriftDegrees = 0f;
        Dirty(uid, mover);
    }

    private static float StepTowards(float current, float target, float maxDelta)
    {
        if (current < target)
            return MathF.Min(current + maxDelta, target);

        if (current > target)
            return MathF.Max(current - maxDelta, target);

        return current;
    }
}
