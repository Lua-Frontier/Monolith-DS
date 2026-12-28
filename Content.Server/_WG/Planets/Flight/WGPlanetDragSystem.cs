using System.Numerics;
using Content.Server._NF.Shuttles.Components;
using Content.Server._WG.Planets.Bounds;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.Planets.Flight;
using Content.Shared._WG.Planets;
// SCM-start
using Content.Server.Shuttles.Components;
using Content.Shared._SCM.Salvage;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Physics.Events;
// SCM-end
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server._WG.Planets.Flight;

/// <summary>Speed cap and heavy damping on planet layers so hulls don't outrun terrain streaming.</summary>
// A per-tick sweep, not subscriptions: grids change maps through transit, FTL and CE hops this module doesn't own.
public sealed partial class WGPlanetDragSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!; // SCM
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WGPlanetBoundsSystem _bounds = default!;
    [Dependency] private Content.Server._CE.ZLevels.Core.CEZLevelsSystem _zLevels = default!; // SCM

    /// <summary>Speed cap multiplier for a hull that has lost lift and is gliding.</summary>
    public const float LiftLostAllowance = 1.5f;

    /// <summary>Metres a second a hull past the world's edge is pushed back towards its centre.</summary>
    public const float PushBackSpeed = 2f;

    private readonly List<EntityUid> _leaving = new();
    // SCM-start
    private readonly List<EntityUid> _padHulls = new();
    private readonly Dictionary<EntityUid, Angle> _lockedHeading = new();
    // SCM-end

    private EntityQuery<WGPlanetLayerComponent> _layerQuery;
    private EntityQuery<CEZTransitMapComponent> _transitQuery;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();
        _layerQuery = GetEntityQuery<WGPlanetLayerComponent>();
        _transitQuery = GetEntityQuery<CEZTransitMapComponent>();
        SubscribeLocalEvent<ShuttleComponent, PhysicsBodyStatusChangedEvent>(OnShuttleStatusChanged); // SCM
        SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(AfterFlightStep); // SCM
    }

    // SCM-start: adapted from Wolfgate #1185.
    private void OnShuttleStatusChanged(Entity<ShuttleComponent> ent, ref PhysicsBodyStatusChangedEvent args)
    {
        if (args.NewStatus != BodyStatus.InAir || !ent.Comp.Running || !_zLevels.WgIsPlanetFlight(ent))
            return;

        // TileFrictionController skips a stationary hull. Ground damping can then cancel its first
        // thrust or turn entirely. Keep any active atmospheric drag until Release restores flight damping.
        var damping = MathF.Max(_config.GetCVar(CCVars.MinFriction),
            _config.GetCVar(CCVars.AirFriction) * ent.Comp.DampingModifier);
        if (TryComp<WGPlanetDragComponent>(ent, out var drag))
            drag.OriginalDamping = damping;
        else
            _physics.SetLinearDamping(ent, args.PhysicsComponent, damping);

        _physics.SetAngularDamping(ent, args.PhysicsComponent, damping);
    }
    // SCM-end

    /// <inheritdoc/>
    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _padHulls.Clear(); // SCM

        // Walk the grids, not the layers' children: a planet's ground is itself a grid, so every mob and item on it is a
        // child of the layer.
        var grids = EntityQueryEnumerator<MapGridComponent, PhysicsComponent, TransformComponent>();
        while (grids.MoveNext(out var uid, out _, out var body, out var xform))
        {
            // Only hulls that move under their own power are turned back or dragged.
            if (body.BodyType != BodyType.Dynamic)
                continue;

            if (xform.ParentUid != xform.MapUid || xform.MapUid is not { } map || map == uid)
                continue;

            // Every layer of a bounded world turns hulls back at its edge, the ground and the gaps between layers too.
            if (!_transitQuery.HasComp(map) && !_layerQuery.HasComp(map)) // SCM: gaps are dragged too, below
                continue;

            // SCM-start
            var expedition = _bounds.IsExpeditionLayer(map);
            if (expedition)
            {
                _padHulls.Add(uid);
                ConstrainFlight(uid, body);
            }
            else
                TurnBack(uid, body, xform);
            // SCM-end

            if (!TryGetLimits(uid, xform, out var maxSpeed, out var damping))
                continue;

            // SCM-start: no damping keeps the hull's own
            if (damping > 0f)
                Hold(uid, body, damping, expedition);
            else
                Release(uid, body);
            // SCM-end
            Clamp(uid, body, maxSpeed);
        }

        // A hull that has left its layer gets its own damping back.
        _leaving.Clear();
        var dragged = EntityQueryEnumerator<WGPlanetDragComponent, TransformComponent>();
        while (dragged.MoveNext(out var uid, out _, out var draggedXform))
        {
            if (!TryGetLimits(uid, draggedXform, out _, out _))
                _leaving.Add(uid);
        }

        foreach (var uid in _leaving)
        {
            if (TryComp<PhysicsComponent>(uid, out var body))
                Release(uid, body);
        }

        // SCM-start
        foreach (var uid in _lockedHeading.Keys)
        {
            if (!_padHulls.Contains(uid))
                _lockedHeading.Remove(uid);
        }
        // SCM-end
    }

    // SCM-start
    private void AfterFlightStep(ref PhysicsUpdateAfterSolveEvent args)
    {
        foreach (var uid in _padHulls)
        {
            if (!TerminatingOrDeleted(uid) && TryComp<PhysicsComponent>(uid, out var body) &&
                body.BodyType == BodyType.Dynamic && Transform(uid).MapUid is { } map &&
                _bounds.IsExpeditionLayer(map))
                ConstrainFlight(uid, body);
        }
    }

    private void ConstrainFlight(EntityUid uid, PhysicsComponent body)
    {
        // Keep vertical CE motion and engine power intact even on a hull too large to turn.
        if (_bounds.HullReach(uid) >= ExpeditionFlightZoneComponent.Radius)
        {
            var rotation = _transform.GetWorldRotation(uid);
            if (!_lockedHeading.TryGetValue(uid, out var heading))
                _lockedHeading.Add(uid, rotation);
            else if (rotation != heading)
                _transform.SetWorldRotation(uid, heading);
        }
        else
        {
            _lockedHeading.Remove(uid);
            if (_bounds.IsHullInside(uid))
                return;
        }

        _bounds.ClampHull(uid);
        _physics.SetLinearVelocity(uid, Vector2.Zero, body: body);
        _physics.SetAngularVelocity(uid, 0f, body: body);
    }
    // SCM-end

    /// <summary>
    /// A hull flying into the margin inside a bounded world's circle loses its outward speed and is pushed back in. One
    /// whose hull reaches the circle itself is put back inside outright, on every layer, so no hull is ever past it.
    /// </summary>
    private void TurnBack(EntityUid grid, PhysicsComponent body, TransformComponent xform)
    {
        // Only what moves under its own power: cities, wrecks and broken-off terrain stay where they were put.
        if (body.BodyType != BodyType.Dynamic || HasComp<WGDetachedTerrainComponent>(grid) || HasComp<ForceAnchorComponent>(grid)
            || xform.MapUid is not { } map || !_bounds.TryGetBounds(map, out var centre, out var radius))
            return;

        var reach = _bounds.HullReach(grid) + WGPlanetBoundsSystem.HullMargin;
        var offset = _bounds.HullCentre(grid) - centre;
        var distance = offset.Length();

        if (distance <= 0f || distance + reach <= radius)
            return;

        // On the ground friction eats the push, so the margin is hard there too.
        var grounded = _zLevels.WgIsGroundUnder(grid, map); // SCM: a city roof too
        if (grounded || distance + reach > radius + WGPlanetBoundsSystem.HullMargin)
        {
            _bounds.ClampHull(grid);
            _physics.SetLinearVelocity(grid, Vector2.Zero, body: body);
            return;
        }

        var outward = offset / distance;
        var velocity = body.LinearVelocity;
        var along = Vector2.Dot(velocity, outward);

        if (along > 0f)
            velocity -= outward * along;

        _physics.SetLinearVelocity(grid, velocity - outward * PushBackSpeed, body: body);
    }

    /// <summary>The speed cap and damping for this grid, or false when it should not be dragged.</summary>
    private bool TryGetLimits(EntityUid grid, TransformComponent xform, out float maxSpeed, out float damping)
    {
        maxSpeed = 0f;
        damping = 0f;

        if (xform.MapUid is not { } mapUid)
            return false;

        // SCM-start: a gap between a planet's layers flies like the air layer under it, or a hull between two levels
        // outran one at a level
        if (_transitQuery.TryComp(mapUid, out var transit))
        {
            if (transit.LowerMap is not { } lower || !_layerQuery.TryComp(lower, out var lowerLayer)
                || HasComp<WGOrbitLayerComponent>(lower)
                || HasComp<WGDetachedTerrainComponent>(grid) || HasComp<ForceAnchorComponent>(grid))
                return false;

            maxSpeed = lowerLayer.MaxSpeed;
            damping = lowerLayer.LinearDamping;
            return true;
        }
        // SCM-end

        if (!_layerQuery.TryComp(mapUid, out var layer))
            return false;

        // The ground layer is left to CE friction and skids.
        if (_zLevels.WgIsGroundUnder(grid, mapUid)) // SCM: a city roof too
            return false;

        if (HasComp<WGDetachedTerrainComponent>(grid) || HasComp<ForceAnchorComponent>(grid))
            return false;

        if (TryComp<WGOrbitLayerComponent>(mapUid, out var orbit))
        {
            maxSpeed = orbit.MaxSpeed;
            damping = orbit.LinearDamping;
            return true;
        }

        maxSpeed = layer.MaxSpeed;
        damping = layer.LinearDamping;
        return true;
    }

    /// <summary>Applies the layer's damping, saving the grid's own the first time.</summary>
    private void Hold(EntityUid grid, PhysicsComponent body, float damping, bool expedition) // SCM
    {
        if (!TryComp<WGPlanetDragComponent>(grid, out var comp))
        {
            comp = AddComp<WGPlanetDragComponent>(grid);
            comp.OriginalDamping = body.LinearDamping;
        }

        // SCM-start
        // CE moves a whole grid without changing its tile contact. Otherwise the friction controller
        // reapplies ground damping on the empty air layer and on the way up.
        if (expedition && body.BodyStatus == BodyStatus.OnGround)
            _physics.SetBodyStatus(grid, body, BodyStatus.InAir);
        // SCM-end
        _physics.SetLinearDamping(grid, body, damping);
    }

    /// <summary>Restores the grid's own damping once it leaves a dragged layer.</summary>
    private void Release(EntityUid grid, PhysicsComponent body)
    {
        if (!TryComp<WGPlanetDragComponent>(grid, out var comp))
            return;

        // SCM-start
        // An evacuation can leave the air layer directly for hyperspace or the sector.
        if (body.BodyStatus == BodyStatus.InAir && Transform(grid).MapUid is { } map &&
            HasComp<ExpeditionFlightZoneComponent>(map) && _zLevels.WgIsGroundUnder(grid, map))
            _physics.SetBodyStatus(grid, body, BodyStatus.OnGround);
        // SCM-end
        _physics.SetLinearDamping(grid, body, comp.OriginalDamping);
        RemComp<WGPlanetDragComponent>(grid);
    }

    /// <summary>Clamps a grid to the layer's speed cap; damping alone doesn't bound speed.</summary>
    private void Clamp(EntityUid grid, PhysicsComponent body, float maxSpeed)
    {
        if (maxSpeed <= 0f)
            return;

        if (HasComp<WGLiftLostComponent>(grid))
            maxSpeed *= LiftLostAllowance;

        var speedSquared = body.LinearVelocity.LengthSquared();

        // Skip non-finite speed; scaling it would write NaN velocity.
        if (!float.IsFinite(speedSquared) || speedSquared <= maxSpeed * maxSpeed)
            return;

        _physics.SetLinearVelocity(grid, body.LinearVelocity * (maxSpeed / MathF.Sqrt(speedSquared)), body: body);
    }
}
