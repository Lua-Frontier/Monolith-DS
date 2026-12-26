// SCM-start
using System.Numerics;
using Content.Shared.Movement.Events;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
// SCM-end
using Content.Shared._SCM.Vehicles.Components;
using Robust.Shared.Network;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class HoverVehicleSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!; // SCM
    [Dependency] private GridVehicleMoverSystem _mover = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ISharedPlayerManager _player = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    // SCM-start
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<HoverVehicleComponent, TileFrictionEvent>(OnHoverFriction);
    }

    private void OnHoverFriction(Entity<HoverVehicleComponent> ent, ref TileFrictionEvent args)
    {
        // В полёте стабилизатор уже ограничил скорость. Не тормозим двигатель второй раз.
        if (TryComp<GridVehicleMoverComponent>(ent, out var mover) && mover.Floating &&
            TryComp<VehicleEngineComponent>(ent, out var engine) && engine.EngineOn && _timing.CurTime >= engine.ReadyAt)
            args.Modifier = 0f;
    }
    // SCM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<HoverVehicleComponent, GridVehicleMoverComponent, VehicleSeatsComponent, PhysicsComponent>();
        while (query.MoveNext(out var uid, out var hover, out var mover, out var seats, out var body))
        {
            // SCM-start
            if (!mover.Floating || (_net.IsClient &&
                (!_timing.InPrediction || seats.Driver == null || seats.Driver != _player.LocalEntity || !body.Predict)))
            {
                continue;
            }

            var (throttle, steering, brake) = _mover.GetInput(uid, seats, out var lateral);
            var precision = seats.FlightControls && brake && (throttle != 0f || lateral != 0f);
            brake &= !precision;
            var thrusting = lateral != 0f || throttle != 0f || (brake && body.LinearVelocity.LengthSquared() > 0.0001f);
            if (mover.HoverThrusting != thrusting || mover.Handbrake != brake)
            {
                mover.HoverThrusting = thrusting;
                mover.Handbrake = brake;
                Dirty(uid, mover);
            }

            var turnRate = steering * hover.RotationSpeedDegrees;
            if (hover.InertialSteering)
            {
                var accel = steering == 0f ? mover.RotationDecelerationDegrees : mover.RotationAccelerationDegrees;
                turnRate = GridVehicleMoverSystem.StepTowards(mover.AngularVelocityDegrees, turnRate, accel * frameTime);
                if (turnRate != mover.AngularVelocityDegrees)
                {
                    mover.AngularVelocityDegrees = turnRate;
                    Dirty(uid, mover);
                }
            }

            if (!TryComp<VehicleEngineComponent>(uid, out var engine) || !engine.EngineOn || _timing.CurTime < engine.ReadyAt)
                continue;

            var velocity = body.LinearVelocity;
            if (lateral == 0f && throttle == 0f && turnRate == 0f && !brake && mover.DriftDegrees == 0f &&
                velocity == Vector2.Zero)
                continue;

            var xform = Transform(uid);
            var rotation = _transform.GetWorldRotation(xform);
            var turn = turnRate * frameTime;
            if (turn != 0f)
            {
                rotation += Angle.FromDegrees(turn);
                _transform.SetWorldRotation(uid, rotation);
            }

            var (topSpeed, coast) = GetLimits(uid, hover, mover);
            if (seats.FlightControls)
            {
                var thrust = rotation.RotateVec(new Vector2(-lateral, -throttle));
                var target = FighterVelocity(hover, mover, velocity, thrust, topSpeed, precision, brake, frameTime);
                if (target != velocity)
                    _physics.SetLinearVelocity(uid, target, body: body);
                continue;
            }

            var speed = velocity.Length();
            var oldDrift = mover.DriftDegrees;
            GridVehicleMoverSystem.UpdateDrift(mover, brake, turn, frameTime, hover, speed);
            if (oldDrift != mover.DriftDegrees)
                Dirty(uid, mover);

            var course = (rotation - Angle.FromDegrees(mover.DriftDegrees)).ToWorldVec() * throttle;
            var next = Fly(hover, velocity, speed, course, brake, topSpeed, coast, mover, frameTime);
            if (next != velocity)
                _physics.SetLinearVelocity(uid, next, body: body);
            // SCM-end
        }
    }

    // SCM-start
    public float GetMaxSpeed(EntityUid uid, HoverVehicleComponent hover, GridVehicleMoverComponent mover)
        => GetLimits(uid, hover, mover).MaxSpeed;

    private (float MaxSpeed, float Coast) GetLimits(EntityUid uid, HoverVehicleComponent hover, GridVehicleMoverComponent mover)
    {
        // На обесточенной палубе стабилизатор тормозит как на земле. Байк сохраняет свободный ход.
        var xform = Transform(uid);
        if (!mover.Floating || xform.GridUid is { } grid &&
            TryComp<MapGridComponent>(grid, out var map) &&
            _map.TryGetTileRef(grid, map, xform.Coordinates, out var tile) && !tile.Tile.IsEmpty)
            return (mover.MaxSpeed, MathF.Min(mover.Deceleration, hover.CoastDeceleration));

        return (hover.MaxSpeed, hover.CoastDeceleration);
    }

    // Limit acceleration instead of rotating the velocity vector with the nose.
    private static Vector2 FighterVelocity(HoverVehicleComponent hover, GridVehicleMoverComponent mover,
        Vector2 velocity, Vector2 thrust, float topSpeed, bool precision, bool brake, float dt)
    {
        var deck = topSpeed == mover.MaxSpeed;
        var limit = topSpeed * mover.SpeedLimit * (precision ? hover.PrecisionSpeedFactor : 1f);
        var target = thrust == Vector2.Zero ? Vector2.Zero : Vector2.Normalize(thrust) * limit;
        var rate = deck ? mover.Acceleration : hover.Thrust;
        if (velocity.LengthSquared() > topSpeed * topSpeed)
            rate = hover.BrakeDeceleration(hover.MaxSpeed);
        else if (brake)
            rate = hover.BrakeDeceleration(topSpeed);
        else if (target == Vector2.Zero)
            rate = deck ? mover.Deceleration : hover.CoastDeceleration;
        else if (Vector2.Dot(velocity, target) < 0f)
            rate *= 1.5f;

        var delta = target - velocity;
        return delta.LengthSquared() <= rate * rate * dt * dt ? target : velocity + Vector2.Normalize(delta) * rate * dt;
    }

    private static Vector2 Fly(HoverVehicleComponent hover, Vector2 velocity, float speed, Vector2 course,
        bool brake, float topSpeed, float coast, GridVehicleMoverComponent mover, float dt)
    {
        var limit = topSpeed * mover.SpeedLimit;
        // При влёте на палубу гасим превышение скорости с прежней силой.
        var brakeRate = MathF.Max(coast, hover.BrakeDeceleration(speed > topSpeed ? hover.MaxSpeed : topSpeed));

        // При торможении сохраняем направление импульса. Без газа байк продолжает лететь.
        if (brake || course == Vector2.Zero || Vector2.Dot(velocity, course) < 0f)
        {
            var rate = brake || speed > limit ? brakeRate
                : course != Vector2.Zero ? MathF.Max(hover.Thrust, coast)
                : coast;
            return speed <= rate * dt ? Vector2.Zero : velocity * (1f - rate * dt / speed);
        }

        // После свободного полёта тяга не должна мгновенно разворачивать вектор скорости.
        if (speed > 0.001f)
        {
            var heading = Angle.FromWorldVec(velocity);
            var delta = Angle.ShortestDistance(heading, Angle.FromWorldVec(course)).Degrees;
            var step = (hover.RotationSpeedDegrees + hover.DriftRecoverDegrees) * dt;
            course = (heading + Angle.FromDegrees(Math.Clamp(delta, -step, step))).ToWorldVec();
        }

        var drag = hover.DriftDrag * MathF.Abs(MathF.Sin(MathHelper.DegreesToRadians(mover.DriftDegrees)));
        var acceleration = hover.Thrust - MathF.Min(drag, hover.Thrust * 0.75f);
        var change = speed > limit ? brakeRate : acceleration;
        return course * GridVehicleMoverSystem.StepTowards(speed, limit, change * dt);
    }
    // SCM-end
}
