using System.Numerics;
using Content.Server._Mono.Projectiles.TargetGuided;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Server.Explosion.Components;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared._SCM.Performance;
using Content.Shared.CCVar;
using Content.Shared.Projectiles;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics.Joints;
using Robust.Shared.Physics.Events;

namespace Content.Server.Projectiles;

/// <summary>
/// Fast ship shots look for hits with a ray every tick, so while that ray finds nothing the solver has nothing to add:
/// it would only move the shot in a straight line, once per substep. Such a shot is taken out of the solver's body list
/// and moved here once per tick. Its physics state stays as it was, so clients see no difference, and on the first hit
/// it goes back to the solver, which handles the contact as usual.
/// </summary>
public sealed partial class ProjectileSystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private EntityQuery<ShipWeaponProjectileComponent> _shipShotQuery;
    [Dependency] private EntityQuery<TargetSeekingComponent> _seekingQuery;
    [Dependency] private EntityQuery<TargetGuidedComponent> _guidedQuery;
    [Dependency] private EntityQuery<TriggerOnProximityComponent> _proximityQuery;
    [Dependency] private EntityQuery<JointComponent> _jointQuery;

    private bool _freeFlight;
    private float _minFriction;
    private float _maxFlightSpeed;

    private void InitializeFreeFlight()
    {
        SubscribeLocalEvent<ProjectileComponent, PhysicsSleepEvent>(OnFlightSleep);
        SubscribeLocalEvent<ProjectileComponent, EntityTerminatingEvent>(OnFlightTerminating);
        SubscribeLocalEvent<ProjectileComponent, ComponentShutdown>(OnFlightShutdown);

        Subs.CVar(_config, PerformanceCVars.ProjectileFreeFlight, value => _freeFlight = value, true);
        Subs.CVar(_config, CCVars.MinFriction, value => _minFriction = value, true);
        Subs.CVar(_config, CVars.MaxLinVelocity, _ => UpdateMaxFlightSpeed(), true);
        Subs.CVar(_config, CVars.NetTickrate, _ => UpdateMaxFlightSpeed());
        Subs.CVar(_config, CVars.TargetMinimumTickrate, _ => UpdateMaxFlightSpeed());
    }

    /// <summary>The solver caps how far a body moves per substep. Anything faster is left to it.</summary>
    private void UpdateMaxFlightSpeed()
    {
        var substeps = MathF.Ceiling((float) _config.GetCVar(CVars.TargetMinimumTickrate) / _config.GetCVar(CVars.NetTickrate));
        _maxFlightSpeed = _config.GetCVar(CVars.MaxLinVelocity) * substeps;
    }

    private void OnFlightSleep(Entity<ProjectileComponent> ent, ref PhysicsSleepEvent args) => EndFreeFlight(ent);

    private void OnFlightTerminating(Entity<ProjectileComponent> ent, ref EntityTerminatingEvent args) => EndFreeFlight(ent);

    private void OnFlightShutdown(Entity<ProjectileComponent> ent, ref ComponentShutdown args) => EndFreeFlight(ent);

    /// <summary>Gives the shot back to the solver.</summary>
    private void EndFreeFlight(Entity<ProjectileComponent> ent)
    {
        if (!ent.Comp.FreeFlight)
            return;

        ent.Comp.FreeFlight = false;
        if (_physQuery.TryComp(ent, out var body))
            _physics.AwakeBodies.Add((ent, body, Transform(ent)));
    }

    /// <summary>Moves a shot whose path is clear for this tick, if the solver would do nothing else with it.</summary>
    private void TryFreeFlight(EntityUid uid, ProjectileComponent projectile, PhysicsComponent body, TransformComponent xform, float frameTime)
    {
        if (!_freeFlight
            || !_shipShotQuery.HasComp(uid)
            || projectile.LinearDampening != 0f
            || _minFriction > 0f
            // Leaving a turning ship adds its spin at that point, so a longer step over its deck would bend the shot.
            || xform.ParentUid != xform.MapUid
            || !body.Awake
            || body.BodyType != BodyType.Dynamic
            || body.BodyStatus != BodyStatus.InAir
            || body.Force != Vector2.Zero
            || body.Torque != 0f
            || body.LinearVelocity.LengthSquared() > _maxFlightSpeed * _maxFlightSpeed
            || !body.IgnoreGravity && _physics.Gravity != Vector2.Zero
            // Missiles steer and can be shot down, flak must not skip past its fuse radius, hooks hang on a joint.
            || _seekingQuery.HasComp(uid)
            || _guidedQuery.HasComp(uid)
            || _proximityQuery.HasComp(uid)
            || _jointQuery.HasComp(uid))
            return;

        projectile.FreeFlight = true;
        _physics.AwakeBodies.Remove((uid, body, xform));

        // Same as what friction gives such a shot, see TileFrictionController.
        _physics.SetLinearDamping(uid, body, 0f);
        _physics.SetAngularDamping(uid, body, 0f);

        _transformSystem.SetLocalPositionRotation(uid,
            xform.LocalPosition + body.LinearVelocity * frameTime,
            xform.LocalRotation + body.AngularVelocity * frameTime,
            xform);
    }
}
