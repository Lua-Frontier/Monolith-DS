using Content.Server.Shuttles.Components;
using Content.Server._NF.Shuttles.Components;
using Content.Shared._CE.ZLevels.Core.Components; // LuaM
using Content.Shared._Crescent.ShipShields;
using Content.Shared._LuaM.Performance; // LuaM
using Content.Shared._Mono;
using Content.Shared.Atmos.Components;
using Content.Shared.Audio;
using Content.Shared.CCVar;
using Content.Shared.Clothing;
using Content.Shared.Damage;
using Content.Shared.Database;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Content.Shared.Shuttles.Components; // LuaM
using Content.Shared.Shuttles.Systems; // LuaM
using Content.Shared.Slippery;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility; // LuaM
using System.Numerics;

using Content.Server._Mono.Cleanup;
using Content.Shared._Mono.CCVar;

namespace Content.Server.Shuttles.Systems;

// shuttle impact damage ported from Goobstation (AGPLv3) with agreement of all coders involved
public sealed partial class ShuttleSystem
{
    [Dependency] private SpaceCleanupSystem _sweep = default!;
    [Dependency] private ITileDefinitionManager _impactTileDefs = default!; // LuaM

    private bool _enabled;
    private float _minimumImpactInertia;
    private float _minimumImpactVelocity;
    private float _tileBreakEnergyMultiplier;
    private float _damageMultiplier;
    private float _structuralDamage;
    private float _sparkEnergy;
    private float _impactRadius;
    private float _impactSlowdown;
    private float _minThrowVelocity;
    private float _massBias;
    private float _inertiaScaling;
    // this doesn't update if plating mass is changed but edgecase
    private float _platingMass;

    // Mono
    private float _sweepAggression;
    private float _sweepDelay;
    private float _sweepRadius;

    // LuaM-start
    private float _impactWallShare;
    private TimeSpan _impactRepeatDelay;
    private bool _impactTileLayers;
    private float _impactSpeedPerHit;
    private TimeSpan _impactHitDelay;

    // A contact this much faster than the recorded one is a new hit, not an echo of it.
    private const float ImpactRepeatSpeedMargin = 1.25f;
    // Guards against floors whose base turfs form a loop.
    private const int ImpactMaxTileLayers = 8;
    private const int ImpactMaxHits = 9;
    // Contacts jitter within a tile, so tiles only count as new this far from all that touched before.
    private const float ImpactNewTouch = 0.75f;
    // How much deeper a hit lands than the one before it at the same place, in tiles.
    private const float ImpactHitDepth = 2f;
    // Grids moving away from each other this fast, in m/s, have parted. Distance says nothing, physics pushes apart those that overlap.
    private const float ImpactPartingSpeed = 5f;
    // Fast ships get this many tiles deep into each other before physics notices. Furthest and finest a stuck one is moved back.
    private const float ImpactMaxSeparation = 16f;
    private const float ImpactSeparationStep = 0.5f;
    // Corners of a tile checked for being over another grid, from its middle. Grids that merely touch have to pass the first one.
    private const float ImpactStuckCorner = 0.3f;
    private const float ImpactFreeCorner = 0.4f;
    // A grid that can't be shifted this far to either side is wedged. Leaves alone those with room to back out.
    private const float ImpactWedgeSlack = 0.2f;
    // Back the way it came first, then sideways. Never forward, which would take it through what it hit.
    private static readonly Angle[] ImpactSeparationTurns =
        [Angle.Zero, Angle.FromDegrees(45), Angle.FromDegrees(-45), Angle.FromDegrees(90), Angle.FromDegrees(-90)];

    // Walls, windows and doors have all of these, machines and furniture don't.
    private const int ImpactCoverLayer = (int) (CollisionGroup.HighImpassable | CollisionGroup.MidImpassable | CollisionGroup.BulletImpassable);
    // Thinner than this is a window or a door along the edge of its tile.
    private const float ImpactCoverThickness = 0.5f;

    private EntityQuery<FixturesComponent> _fixturesQuery;
    private readonly List<RecentImpact> _recentImpacts = new();
    private readonly HashSet<Vector2i> _impactCover = new();
    private List<Entity<MapGridComponent>> _impactNearby = new();
    private readonly HashSet<EntityUid> _impactPassable = new();
    // LuaM-end

    private const float _sparkChance = 0.2f;
    // shuttle mass to consider the neutral point for inertia scaling
    private const float _baseShuttleMass = 50f;
    // exists primarily for optimisation so not a cvar
    private const float _minImpulseVelocity = 0.07f;
    // high-speed collisions tend to be a series of increasingly smaller collisions so don't spam admin logs
    private readonly TimeSpan _adminLogSpacing = TimeSpan.FromSeconds(3);

    private readonly SoundCollectionSpecifier _shuttleImpactSound = new("ShuttleImpactSound");
    private readonly ProtoId<ContentTileDefinition> _platingId = "Plating";
    private readonly EntProtoId _sparkEffect = "EffectSparks";

    private EntityQuery<DamageableComponent> _dmgQuery;
    private EntityQuery<ProjectileComponent> _projQuery;

    private HashSet<EntityUid> _countedEnts = new();
    private HashSet<EntityUid> _intersecting = new();
    // for _adminLogSpacing
    private Dictionary<EntityUid, TimeSpan> _impactedAt = new();

    private void InitializeImpact()
    {
        SubscribeLocalEvent<ShuttleComponent, StartCollideEvent>(OnShuttleCollide);

        _dmgQuery = GetEntityQuery<DamageableComponent>();
        _projQuery = GetEntityQuery<ProjectileComponent>();
        _fixturesQuery = GetEntityQuery<FixturesComponent>(); // LuaM

        Subs.CVar(_cfg, CCVars.ImpactEnabled, value => _enabled = value, true);
        Subs.CVar(_cfg, CCVars.MinimumImpactInertia, value => _minimumImpactInertia = value, true);
        Subs.CVar(_cfg, CCVars.MinimumImpactInertia, value => _minimumImpactInertia = value, true);
        Subs.CVar(_cfg, CCVars.MinimumImpactVelocity, value => _minimumImpactVelocity = value, true);
        Subs.CVar(_cfg, CCVars.TileBreakEnergyMultiplier, value => _tileBreakEnergyMultiplier = value, true);
        Subs.CVar(_cfg, CCVars.ImpactDamageMultiplier, value => _damageMultiplier = value, true);
        Subs.CVar(_cfg, CCVars.ImpactStructuralDamage, value => _structuralDamage = value, true);
        Subs.CVar(_cfg, CCVars.SparkEnergy, value => _sparkEnergy = value, true);
        Subs.CVar(_cfg, CCVars.ImpactRadius, value => _impactRadius = value, true);
        Subs.CVar(_cfg, CCVars.ImpactSlowdown, value => _impactSlowdown = value, true);
        Subs.CVar(_cfg, CCVars.ImpactMinThrowVelocity, value => _minThrowVelocity = value, true);
        Subs.CVar(_cfg, CCVars.ImpactMassBias, value => _massBias = value, true);
        Subs.CVar(_cfg, CCVars.ImpactInertiaScaling, value => _inertiaScaling = value, true);

        // Mono
        Subs.CVar(_cfg, MonoCVars.ImpactSweepAggression, val => _sweepAggression = val, true);
        Subs.CVar(_cfg, MonoCVars.ImpactSweepDelay, val => _sweepDelay = val, true);
        Subs.CVar(_cfg, MonoCVars.ImpactSweepRadius, val => _sweepRadius = val, true);

        // LuaM-start
        Subs.CVar(_cfg, PerformanceCVars.ImpactWallShare,
            val => _impactWallShare = float.IsFinite(val) ? Math.Clamp(val, 0f, 1f) : 1f, true);
        Subs.CVar(_cfg, PerformanceCVars.ImpactRepeatDelay,
            val =>
            {
                _impactRepeatDelay = TimeSpan.FromSeconds(float.IsFinite(val) ? Math.Clamp(val, 0f, 10f) : 0f);
                _recentImpacts.Clear();
            }, true);
        Subs.CVar(_cfg, PerformanceCVars.ImpactTileLayers, val => _impactTileLayers = val, true);
        Subs.CVar(_cfg, PerformanceCVars.ImpactSpeedPerHit, val => _impactSpeedPerHit = float.IsFinite(val) ? val : 0f, true);
        Subs.CVar(_cfg, PerformanceCVars.ImpactHitDelay,
            val => _impactHitDelay = TimeSpan.FromSeconds(float.IsFinite(val) ? Math.Clamp(val, 0f, 5f) : 0f), true);
        // LuaM-end

        _platingMass = _protoManager.Index(_platingId).Mass;
    }

    /// <summary>
    /// Handles collision between two shuttles, applying impact damage and effects.
    /// </summary>
    private void OnShuttleCollide(EntityUid uid, ShuttleComponent component, ref StartCollideEvent args)
    {

        if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid)
            || TerminatingOrDeleted(args.OtherEntity) || EntityManager.IsQueuedForDeletion(args.OtherEntity)
        )
            return;

        if (!_gridQuery.TryComp(args.OurEntity, out var ourGrid) ||
            !_gridQuery.TryComp(args.OtherEntity, out var otherGrid)
        )
            return;

        var ourBody = args.OurBody;
        var otherBody = args.OtherBody;

        // TODO: Would also be nice to have a continuous sound for scraping.
        var ourXform = Transform(args.OurEntity);
        var otherXform = Transform(args.OtherEntity);
        var worldPoints = args.WorldPoints;
        var worldNormal = args.WorldNormal;

        for (var i = 0; i < worldPoints.Length; i++)
        {
            var worldPoint = worldPoints[i];

            // LuaM-start
            // The previous point might have broken the last tile of either grid.
            if (TerminatingOrDeleted(args.OurEntity) || TerminatingOrDeleted(args.OtherEntity))
                return;
            // LuaM-end

            var ourPoint = _transform.ToCoordinates((args.OurEntity, ourXform), new MapCoordinates(worldPoint, ourXform.MapID));
            var otherPoint = _transform.ToCoordinates((args.OtherEntity, otherXform), new MapCoordinates(worldPoint, otherXform.MapID));

            var ourVelocity = _physics.GetLinearVelocity(args.OurEntity, ourPoint.Position, ourBody, ourXform);
            var otherVelocity = _physics.GetLinearVelocity(args.OtherEntity, otherPoint.Position, otherBody, otherXform);
            var topDiff = (ourVelocity - otherVelocity);
            var jungleDiff = topDiff.Length();

            // Get the velocity in relation to the contact normal
            // If this still causes issues see https://box2d.org/posts/2020/06/ghost-collisions/
            // This should only be a potential problem on chunk seams.
            var dotProduct = MathF.Abs(Vector2.Dot(topDiff.Normalized(), worldNormal.Normalized()));
            jungleDiff *= dotProduct;

            // this is cursed but makes it so that collisions of small grid with large grid count the inertia as being approximately the small grid's
            var effectiveInertiaMult = (ourBody.FixturesMass * otherBody.FixturesMass) / (ourBody.FixturesMass + otherBody.FixturesMass);
            var effectiveInertia = jungleDiff * effectiveInertiaMult;

            // TODO: squish damage so that a tiny splinter grid can't stop 2 big grids by being in the way
            if (jungleDiff < _minimumImpactVelocity && effectiveInertia < _minimumImpactInertia
                || ourXform.MapUid == null
                || float.IsNaN(jungleDiff))
            {
                continue;
            }

            // LuaM-start
            // One collision raises many contacts at the same spot. Damage it once, but keep braking so grids don't slice through.
            if (TryGetRecentImpact(args.OurEntity, args.OtherEntity, ourPoint.Position, otherPoint.Position, jungleDiff, out var recent))
            {
                if (IsImpactPrevented(args.OurEntity, args.OtherEntity))
                    continue;

                var commonVelocity = (ourVelocity * recent.OurMass + otherVelocity * recent.OtherMass) / (recent.OurMass + recent.OtherMass);
                SlowOnImpact(args.OurEntity, ourBody, args.OurFixture, commonVelocity, ourVelocity, recent.OurTiles);
                SlowOnImpact(args.OtherEntity, otherBody, args.OtherFixture, commonVelocity, otherVelocity, recent.OtherTiles);
                recent.Hits?.TryTouch(args.OurEntity, ourPoint.Position, otherPoint.Position);
                continue;
            }
            // LuaM-end

            // Play impact sound
            var coordinates = new EntityCoordinates(ourXform.MapUid.Value, worldPoint);

            var volume = MathF.Min(10f, MathF.Pow(jungleDiff, 0.5f) - 5f);
            var audioParams = AudioParams.Default.WithVariation(SharedContentAudioSystem.DefaultVariation).WithVolume(volume);
            _audio.PlayPvs(_shuttleImpactSound, coordinates, audioParams);

            // if we're not enabled, stop after playing sound
            if (!_enabled)
                continue;


            if (IsImpactPrevented(args.OurEntity, args.OtherEntity)) // LuaM
                continue;

            // Convert the collision point directly to tile indices
            var ourTile = new Vector2i((int)Math.Floor(ourPoint.X / ourGrid.TileSize), (int)Math.Floor(ourPoint.Y / ourGrid.TileSize));
            var otherTile = new Vector2i((int)Math.Floor(otherPoint.X / otherGrid.TileSize), (int)Math.Floor(otherPoint.Y / otherGrid.TileSize));

            var ourMass = GetRegionMass(args.OurEntity, ourGrid, ourTile, _impactRadius, out var ourTiles);
            var otherMass = GetRegionMass(args.OtherEntity, otherGrid, otherTile, _impactRadius, out var otherTiles);

            // just in case
            if (ourTiles == 0 || otherTiles == 0)
                continue;

            // LuaM: Info > Debug, fired for every contact point and duplicates the admin log below
            if (Log.IsLogLevelEnabled(LogLevel.Debug))
                Log.Debug($"Shuttle impact of {ToPrettyString(args.OurEntity)} with {ToPrettyString(args.OtherEntity)}; our mass: {ourMass}, other: {otherMass}, velocity {jungleDiff}, impact point {worldPoint}");

            // E = MV^2/2
            var energyMult = MathF.Pow(jungleDiff, 2) / 2;
            // mass-based damage reduction to grid with more mass so that plastitanium block rammer doesn't die to lattice
            var ourMassDR = MathF.Max(otherMass / ourMass, 1f);
            var otherMassDR = MathF.Max(ourMass / otherMass, 1f);
            // multiplier to make large grids not just bonk against each other
            var inertiaMult = MathF.Pow(effectiveInertiaMult / _baseShuttleMass, _inertiaScaling);
            var toUsEnergy = otherMass * energyMult * inertiaMult * ourMassDR;
            var toOtherEnergy = ourMass * energyMult * inertiaMult * otherMassDR;

            var impact = LogImpact.High;
            // if impact isn't tiny, log it as extreme
            if (toUsEnergy + toOtherEnergy > 2f * _tileBreakEnergyMultiplier * _platingMass)
            {
                impact = LogImpact.Extreme;

                // Mono - also queue cleanup sweeps
                _sweep.QueueSweep(ourPoint, TimeSpan.FromSeconds(_sweepDelay), _sweepRadius, _sweepAggression);
            }
            // TODO: would be nice for it to also log who is piloting the grid(s)
            if (CheckShouldLog(args.OurEntity) && CheckShouldLog(args.OtherEntity))
                _logger.Add(LogType.ShuttleImpact, impact, $"Shuttle impact of {ToPrettyString(args.OurEntity)} with {ToPrettyString(args.OtherEntity)} at {worldPoint}");

            _impactedAt[args.OurEntity] = _gameTiming.CurTime;
            _impactedAt[args.OtherEntity] = _gameTiming.CurTime;

            // uses local region mass for slowdown calculation so lattice doesn't have same slowdown as wall block
            var totalInertia = ourVelocity * ourMass + otherVelocity * otherMass;
            var inelasticVel = totalInertia / (ourMass + otherMass);

            // Mono Edit - partial credit to https://github.com/Sector-Crescent/Hullrot/pull/692
            //ShipShieldedComp is removed when shields are broken, reduces both energies when shields are active. ShipShieldsSystem ln 256.
            float shieldFactor = 1f;
            if (TryComp<ShipShieldedComponent>(args.OurEntity, out var ShipShieldedComponent) //Our ship collision resistance
                && TryComp<ShipShieldEmitterComponent>(ShipShieldedComponent.Source, out var ShipShieldEmitterComponent)
            )
                shieldFactor *= ShipShieldEmitterComponent.CollisionResistanceMultiplier;

            if (TryComp<ShipShieldedComponent>(args.OtherEntity, out var OtherShipShieldedComponent) //Other ship collision resistance
                && TryComp<ShipShieldEmitterComponent>(OtherShipShieldedComponent.Source, out var OtherShipShieldEmitterComponent)
            )
                shieldFactor *= OtherShipShieldEmitterComponent.CollisionResistanceMultiplier;
            toUsEnergy *= shieldFactor;
            toOtherEnergy *= shieldFactor;
            // Mono Edit end

            // LuaM-start
            if (_impactRepeatDelay > TimeSpan.Zero)
            {
                // Only what both grids were hit within is dealt with, but contacts jitter within a tile.
                var radius = MathF.Max(1f, MathF.Min(GetImpactRadius(toUsEnergy), GetImpactRadius(toOtherEnergy)));
                var extra = _impactSpeedPerHit > 0f ? (int) MathF.Min(ImpactMaxHits - 1, jungleDiff / _impactSpeedPerHit) : 0;
                var hits = extra > 0 ? new ImpactHits(args.OurEntity, ourPoint.Position, otherPoint.Position, toUsEnergy, toOtherEnergy, extra, _gameTiming.CurTime + _impactHitDelay) : null;

                // Lasts long enough for every hit to land.
                var lasts = _impactRepeatDelay > _impactHitDelay * (extra + 1) ? _impactRepeatDelay : _impactHitDelay * (extra + 1);
                _recentImpacts.Add(new RecentImpact(args.OurEntity, args.OtherEntity, ourPoint.Position, otherPoint.Position,
                    ourMass, otherMass, ourTiles, otherTiles, radius, jungleDiff, topDiff, _gameTiming.CurTime + lasts, hits));
            }
            // LuaM-end

            DoGridImpact((args.OurEntity, ourGrid, ourXform, ourBody), args.OurFixture, inelasticVel, ourVelocity, ourTile, ourTiles, toUsEnergy);
            DoGridImpact((args.OtherEntity, otherGrid, otherXform, otherBody), args.OtherFixture, inelasticVel, otherVelocity, otherTile, otherTiles, toOtherEnergy);
        }

    }

    private void DoGridImpact(Entity<MapGridComponent, TransformComponent, PhysicsComponent> ent,
                              Fixture fix,
                              Vector2 inelasticVelocity,
                              Vector2 velocity,
                              Vector2i tile,
                              int tiles,
                              float energy)
    {
        // for readability to not have .Comp1 .Comp2 for everything
        var (_, grid, xform, body) = ent;

        // radius in which to actually do things so we don't hurt person 4 tiles away on slow bump
        var radius = GetImpactRadius(energy); // LuaM

        var deltaV = SlowOnImpact(ent, body, fix, inelasticVelocity, velocity, tiles); // LuaM

        // process tile and entity damage
        ProcessImpactZone(ent, grid, tile, energy, deltaV.Normalized(), radius);

        if (TerminatingOrDeleted(ent)) // LuaM
            return;

        // throw every entity on grid if the impulse is not negligible
        if (deltaV.Length() > _minImpulseVelocity)
            ThrowEntitiesOnGrid(ent, xform, -deltaV);
    }

    // LuaM-start
    /// <summary>What an impact did to two grids at one spot, in the order the collision named them.</summary>
    private readonly record struct RecentImpact(
        EntityUid Our,
        EntityUid Other,
        Vector2 OurPoint,
        Vector2 OtherPoint,
        float OurMass,
        float OtherMass,
        int OurTiles,
        int OtherTiles,
        float Radius,
        float Speed,
        Vector2 Approach,
        TimeSpan Expires,
        ImpactHits? Hits);

    /// <summary>A place where tiles of two grids met, on each of them, and how deep the hits there have got.</summary>
    private sealed class ImpactTouch(Vector2 our, Vector2 other)
    {
        public readonly Vector2 Our = our;
        public readonly Vector2 Other = other;
        public int OurDepth;
        public int OtherDepth;
    }

    /// <summary>Extra hits of a fast impact. Every place the grids touch gets one, what is left goes deeper from those places in turn.</summary>
    private sealed class ImpactHits(EntityUid our, Vector2 ourPoint, Vector2 otherPoint, float ourEnergy, float otherEnergy, int left, TimeSpan next)
    {
        // The first one is where the impact itself landed.
        private readonly List<ImpactTouch> _touches = new() { new ImpactTouch(ourPoint, otherPoint) };
        private int _landed = 1;
        private int _deeper;

        public readonly float OurEnergy = ourEnergy;
        public readonly float OtherEnergy = otherEnergy;
        public int Left = left;
        public TimeSpan Next = next;

        /// <summary>Whether every place had its hit, so the next one goes deeper at one of them.</summary>
        public bool OnlyDeeper => _landed == _touches.Count;

        /// <summary>Gives a touch a hit of its own.</summary>
        /// <returns>False if it is with new tiles but there are no hits left for it.</returns>
        public bool TryTouch(EntityUid uid, Vector2 point, Vector2 otherPoint)
        {
            var (ours, others) = uid == our ? (point, otherPoint) : (otherPoint, point);
            foreach (var old in _touches)
            {
                if (Vector2.Distance(old.Our, ours) <= ImpactNewTouch && Vector2.Distance(old.Other, others) <= ImpactNewTouch)
                    return true;
            }

            if (_touches.Count - _landed >= Left)
                return false;

            _touches.Add(new ImpactTouch(ours, others));
            return true;
        }

        /// <param name="deeper">Whether that place was already hit.</param>
        public ImpactTouch Land(out bool deeper)
        {
            Left--;
            deeper = OnlyDeeper;
            return deeper ? _touches[_deeper++ % _touches.Count] : _touches[_landed++];
        }
    }

    /// <summary>
    /// Finds an impact of the same grids at the same spot that was already dealt with, as seen from <paramref name="our"/>.
    /// The spot has to match on both grids, so a hull cutting deeper or sliding along makes a new impact, unless this one has hits left for it.
    /// </summary>
    private bool TryGetRecentImpact(EntityUid our, EntityUid other, Vector2 ourPoint, Vector2 otherPoint, float speed, out RecentImpact recent)
    {
        for (var i = _recentImpacts.Count - 1; i >= 0; i--)
        {
            recent = _recentImpacts[i];
            if (recent.Expires <= _gameTiming.CurTime)
                continue;

            // Both grids get their own event for the same contact.
            if (recent.Our == other && recent.Other == our)
            {
                recent = new RecentImpact(our, other, recent.OtherPoint, recent.OurPoint, recent.OtherMass, recent.OurMass,
                    recent.OtherTiles, recent.OurTiles, recent.Radius, recent.Speed, -recent.Approach, recent.Expires, recent.Hits);
            }

            if (recent.Our == our && recent.Other == other
                && speed <= recent.Speed * ImpactRepeatSpeedMargin
                && (Vector2.Distance(recent.OurPoint, ourPoint) <= recent.Radius
                    && Vector2.Distance(recent.OtherPoint, otherPoint) <= recent.Radius
                    || recent.Hits?.TryTouch(our, ourPoint, otherPoint) == true))
                return true;
        }

        recent = default;
        return false;
    }

    /// <summary>Lands the next hit of an impact on both grids. Those that bounce off each other are hit where they touched, but no deeper.</summary>
    private void LandImpactHit(RecentImpact impact, ImpactHits hits)
    {
        if (TerminatingOrDeleted(impact.Our) || TerminatingOrDeleted(impact.Other) || IsImpactPrevented(impact.Our, impact.Other))
            return;

        var direction = impact.Approach.Normalized();
        if (hits.OnlyDeeper
            && Vector2.Dot(_physics.GetMapLinearVelocity(impact.Other) - _physics.GetMapLinearVelocity(impact.Our), direction) > ImpactPartingSpeed)
            return;

        hits.Next = _gameTiming.CurTime + _impactHitDelay;
        var touch = hits.Land(out var deeper);

        // Each is hit and thrown the way the other one was going.
        touch.OurDepth = HitGrid(impact.Our, touch.Our, touch.OurDepth, hits.OurEnergy, -direction);
        touch.OtherDepth = HitGrid(impact.Other, touch.Other, touch.OtherDepth, hits.OtherEnergy, direction);

        int HitGrid(EntityUid uid, Vector2 point, int depth, float energy, Vector2 inward)
        {
            if (TerminatingOrDeleted(uid) || !_gridQuery.TryComp(uid, out var grid))
                return depth;

            point /= grid.TileSize;
            var step = (-_transform.GetWorldRotation(uid)).RotateVec(inward) * ImpactHitDepth;

            // Goes on through the breach, but while a wall still stands in the way it hits the same place again.
            if (deeper && !IsImpactPathBlocked((uid, grid), point.Floored(), (point + step * (depth + 1)).Floored()))
                depth++;

            ProcessImpactZone(uid, grid, (point + step * depth).Floored(), energy, inward, GetImpactRadius(energy));
            return depth;
        }
    }

    /// <summary>Whether a wall stands on the way from one tile to another, both included.</summary>
    private bool IsImpactPathBlocked(Entity<MapGridComponent> grid, Vector2i from, Vector2i to)
    {
        foreach (var tile in GetImpactPath(from, to))
        {
            if (IsImpactTileCovered(grid, tile))
                return true;
        }

        return IsImpactTileCovered(grid, to);
    }

    private bool IsImpactTileCovered(Entity<MapGridComponent> grid, Vector2i tile)
    {
        var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(grid, grid.Comp, tile);
        while (anchored.MoveNext(out var uid))
        {
            if (_physicsQuery.TryComp(uid.Value, out var physics) && !TerminatingOrDeleted(uid.Value) && IsImpactCover(uid.Value, physics))
                return true;
        }

        return false;
    }

    /// <summary>Lands the hits that are due, forgets impacts that are over and frees the grids they left stuck in each other.</summary>
    private void UpdateRecentImpacts()
    {
        for (var i = _recentImpacts.Count - 1; i >= 0; i--)
        {
            var impact = _recentImpacts[i];
            if (_enabled && impact.Hits is { Left: > 0 } hits && hits.Next <= _gameTiming.CurTime)
                LandImpactHit(impact, hits);

            if (impact.Expires > _gameTiming.CurTime)
                continue;

            _recentImpacts.RemoveSwap(i);

            // Two grids often have several impacts that end together, but only need to be looked at once.
            var last = true;
            foreach (var other in _recentImpacts)
            {
                if (other.Expires <= _gameTiming.CurTime
                    && (other.Our == impact.Our && other.Other == impact.Other || other.Our == impact.Other && other.Other == impact.Our))
                {
                    last = false;
                    break;
                }
            }

            if (last)
                SeparateStuckGrids(impact);
        }
    }

    /// <summary>
    /// Fast grids end up inside each other before they collide, and whatever survives there locks them together for good.
    /// Moves the lighter one back out the way it came, or sideways if that is closer, but never on through the other.
    /// </summary>
    private void SeparateStuckGrids(RecentImpact impact)
    {
        if (TerminatingOrDeleted(impact.Our) || TerminatingOrDeleted(impact.Other)
            || !_gridQuery.TryComp(impact.Our, out var ourGrid) || !_gridQuery.TryComp(impact.Other, out var otherGrid)
            || !_physicsQuery.TryComp(impact.Our, out var ourBody) || !_physicsQuery.TryComp(impact.Other, out var otherBody)
            || Transform(impact.Our).MapUid is not { } map || Transform(impact.Other).MapUid != map
            || IsImpactPrevented(impact.Our, impact.Other))
            return;

        // The heavier one only moves if the lighter one never does. A ship can't push others away by being docked or about to jump.
        var ourStatic = (ourBody.BodyType & BodyType.Static) != 0;
        var otherStatic = (otherBody.BodyType & BodyType.Static) != 0;
        var moveOur = !ourStatic && (otherStatic || ourBody.FixturesMass <= otherBody.FixturesMass);

        Entity<MapGridComponent> moved = moveOur ? (impact.Our, ourGrid) : (impact.Other, otherGrid);
        Entity<MapGridComponent> stuckIn = moveOur ? (impact.Other, otherGrid) : (impact.Our, ourGrid);
        var back = moveOur ? -impact.Approach : impact.Approach;
        if (back.LengthSquared() < 0.01f || !CanBeSeparated(moved, moveOur ? ourBody : otherBody))
            return;

        back = back.Normalized();
        var side = new Vector2(-back.Y, back.X) * ImpactWedgeSlack;
        if (!AreGridsOverlapping(moved, stuckIn, Vector2.Zero, ImpactStuckCorner) && !IsWedged(Vector2.Zero))
            return;

        // What it is over already doesn't stand in its way, anything else does.
        _impactPassable.Clear();
        _impactPassable.Add(stuckIn);
        IsImpactSpotTaken(moved, map, Vector2.Zero, out _, _impactPassable);

        Span<bool> closed = stackalloc bool[ImpactSeparationTurns.Length];
        for (var distance = ImpactSeparationStep; distance <= ImpactMaxSeparation; distance += ImpactSeparationStep)
        {
            for (var turn = 0; turn < ImpactSeparationTurns.Length; turn++)
            {
                if (closed[turn])
                    continue;

                var offset = ImpactSeparationTurns[turn].RotateVec(back) * distance;
                if (IsImpactSpotTaken(moved, map, offset, out closed[turn]) || IsWedged(offset))
                    continue;

                _transform.SetWorldPosition(moved, _transform.GetWorldPosition(moved) + offset);
                return;
            }
        }

        // A nose that fits its breach tightly jams there, though nothing is on top of each other.
        bool IsWedged(Vector2 offset)
        {
            return AreGridsOverlapping(moved, stuckIn, offset + side, ImpactFreeCorner)
                && AreGridsOverlapping(moved, stuckIn, offset - side, ImpactFreeCorner);
        }
    }

    /// <summary>Whether a grid can be moved on its own: it isn't static, on its way through FTL, docked or a deck of a bigger ship.</summary>
    private bool CanBeSeparated(EntityUid uid, PhysicsComponent body)
    {
        return (body.BodyType & BodyType.Static) == 0
            && !(TryComp<FTLComponent>(uid, out var ftl) && (ftl.State & (FTLState.Starting | FTLState.Travelling | FTLState.Arriving)) != 0)
            && !(TryComp<JointComponent>(uid, out var joints) && joints.JointCount > 0)
            && !(TryComp<CEZGridComponent>(uid, out var deck) && deck.NetworkId != string.Empty);
    }

    /// <summary>Whether a grid moved this far would be over any other.</summary>
    /// <param name="blocked">Whether one of those is new, that is not in <see cref="_impactPassable"/>.</param>
    /// <param name="found">If given, gets every grid it would be over.</param>
    private bool IsImpactSpotTaken(Entity<MapGridComponent> grid, EntityUid map, Vector2 offset, out bool blocked, HashSet<EntityUid>? found = null)
    {
        var bounds = _transform.GetWorldMatrix(grid).TransformBox(grid.Comp.LocalAABB).Translated(offset);
        _impactNearby.Clear();
        _mapSystem.FindGridsIntersecting(map, bounds, ref _impactNearby, approx: true, includeMap: false);

        blocked = false;
        var taken = false;
        foreach (var other in _impactNearby)
        {
            if (other.Owner == grid.Owner || !AreGridsOverlapping(grid, other, offset, ImpactFreeCorner))
                continue;

            taken = true;
            found?.Add(other);
            blocked |= !_impactPassable.Contains(other);
        }

        return taken;
    }

    /// <summary>
    /// Whether any tiles of two grids are on top of each other once the first grid is moved.
    /// Checks corners of its tiles that far from their middle.
    /// </summary>
    private bool AreGridsOverlapping(Entity<MapGridComponent> grid, Entity<MapGridComponent> other, Vector2 offset, float corner)
    {
        var toWorld = _transform.GetWorldMatrix(grid);
        var toOther = _transform.GetInvWorldMatrix(other);
        var shared = _transform.GetInvWorldMatrix(grid)
            .TransformBox(_transform.GetWorldMatrix(other).TransformBox(other.Comp.LocalAABB).Translated(-offset))
            .Intersect(grid.Comp.LocalAABB);

        if (shared.IsEmpty())
            return false;

        var tiles = _mapSystem.GetLocalTilesIntersecting(grid, grid.Comp, shared);
        while (tiles.MoveNext(out var tile))
        {
            var middle = (tile.GridIndices + new Vector2(0.5f, 0.5f)) * grid.Comp.TileSize;
            if (IsOverOther(middle + new Vector2(corner, corner)) || IsOverOther(middle + new Vector2(corner, -corner))
                || IsOverOther(middle + new Vector2(-corner, corner)) || IsOverOther(middle + new Vector2(-corner, -corner)))
                return true;
        }

        return false;

        bool IsOverOther(Vector2 local)
        {
            var position = Vector2.Transform(Vector2.Transform(local, toWorld) + offset, toOther) / other.Comp.TileSize;
            return _mapSystem.TryGetTileRef(other, other.Comp, position.Floored(), out var tileRef) && !tileRef.Tile.IsEmpty;
        }
    }

    /// <summary>Whether either grid is protected or they are docked together.</summary>
    private bool IsImpactPrevented(EntityUid our, EntityUid other)
    {
        return HasComp<GridGodModeComponent>(our) || HasComp<ForceAnchorComponent>(our)
            || HasComp<GridGodModeComponent>(other) || HasComp<ForceAnchorComponent>(other)
            || _dockSystem.AreGridsDocked(our, other);
    }

    private float GetImpactRadius(float energy)
    {
        return Math.Min(_impactRadius, MathF.Sqrt(energy / _tileBreakEnergyMultiplier / _platingMass));
    }

    /// <summary>
    /// Slows a grid down since destroying impacting grid tiles prevents the collision.
    /// Without this impacts which destroy tiles just make grids slice straight through each other.
    /// </summary>
    /// <returns>The change in the grid's velocity.</returns>
    private Vector2 SlowOnImpact(EntityUid uid, PhysicsComponent body, Fixture fix, Vector2 inelasticVelocity, Vector2 velocity, int tiles)
    {
        var postImpactVelocity = Vector2.Lerp(velocity, inelasticVelocity, MathF.Min(1f, _impactSlowdown * tiles * fix.Density / body.FixturesMass));
        var deltaV = -velocity + postImpactVelocity;
        _physics.ApplyLinearImpulse(uid, deltaV * body.FixturesMass, body: body);
        return deltaV;
    }

    /// <summary>Whether this is a part of the hull that shelters what is behind it: a wall, a window or a closed door.</summary>
    private bool IsImpactCover(EntityUid uid, PhysicsComponent? physics)
    {
        // An open door keeps its layers but stops colliding.
        if (physics == null
            || (physics.BodyType & BodyType.Static) == 0
            || !physics.CanCollide
            || (physics.CollisionLayer & ImpactCoverLayer) != ImpactCoverLayer
            || !_fixturesQuery.TryComp(uid, out var fixtures))
            return false;

        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard || (fixture.CollisionLayer & ImpactCoverLayer) != ImpactCoverLayer)
                continue;

            var bounds = fixture.Shape.ComputeAABB(Robust.Shared.Physics.Transform.Empty, 0);
            if (MathF.Min(bounds.Width, bounds.Height) > ImpactCoverThickness)
                return true;
        }

        return false;
    }

    /// <summary>How many walls that survived an impact stand on the way from one tile to another, which doesn't count itself.</summary>
    private int CountImpactCover(Vector2i from, Vector2i to)
    {
        if (_impactCover.Count == 0)
            return 0;

        var count = 0;
        foreach (var tile in GetImpactPath(from, to))
        {
            if (_impactCover.Contains(tile))
                count++;
        }

        return count;
    }

    /// <summary>Tiles in a line from one tile to another, the last one not included.</summary>
    private static IEnumerable<Vector2i> GetImpactPath(Vector2i from, Vector2i to)
    {
        var delta = to - from;
        var steps = Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));

        for (var i = 0; i < steps; i++)
        {
            var part = (float) i / steps;
            yield return from + new Vector2i(
                (int) MathF.Round(delta.X * part, MidpointRounding.AwayFromZero),
                (int) MathF.Round(delta.Y * part, MidpointRounding.AwayFromZero));
        }
    }

    /// <summary>What is left of a floor once every layer broken has taken its toll on the impact, or null if it held.</summary>
    private Tile? BreakImpactTile(ContentTileDefinition def, float energy)
    {
        Tile? left = null;

        for (var i = 0; i < ImpactMaxTileLayers && energy > def.Mass * _tileBreakEnergyMultiplier; i++)
        {
            energy -= def.Mass * _tileBreakEnergyMultiplier;

            if (!_impactTileLayers
                || string.IsNullOrEmpty(def.BaseTurf)
                || !_impactTileDefs.TryGetDefinition(def.BaseTurf, out var next)
                || next is not ContentTileDefinition nextDef
                || nextDef.TileId == Tile.Empty.TypeId)
                return Tile.Empty;

            def = nextDef;
            left = new Tile(def.TileId);
        }

        return left;
    }
    // LuaM-end

    /// <summary>
    /// Knocks and throws all unbuckled entities on the specified grid.
    /// </summary>
    private void ThrowEntitiesOnGrid(EntityUid gridUid, TransformComponent xform, Vector2 direction)
    {
        var movedByPressureQuery = GetEntityQuery<MovedByPressureComponent>();
        var knockdownTime = TimeSpan.FromSeconds(5);

        var minsq = _minThrowVelocity * _minThrowVelocity;

        // iterate all dynamic entities on the grid
        if (!TryComp<BroadphaseComponent>(gridUid, out var lookup) || !_gridQuery.TryComp(gridUid, out var gridComp))
            return;

        var gridBox = gridComp.LocalAABB;
        List<Entity<PhysicsComponent>> list = new();
        HashSet<EntityUid> processed = new();
        var state = (list, processed, _physicsQuery);
        lookup.DynamicTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);
        lookup.SundriesTree.QueryAabb(ref state, GridQueryCallback, gridBox, true);

        // LuaM-start
        // The impact vector and speed limit are shared by all objects in this impact.
        var shouldThrow = direction.LengthSquared() > minsq;
        var capped = shouldThrow ? CapImpactThrow(direction) : Vector2.Zero;
        var speed = capped.Length();
        // LuaM-end

        foreach (var ent in list)
        {
            // don't throw if buckled
            if (_buckle.IsBuckled(ent, _buckleQuery.CompOrNull(ent)))
                continue;

            // don't throw them if they have magboots
            if (movedByPressureQuery.TryComp(ent, out var moved) && !moved.Enabled)
                continue;

            if (shouldThrow) // LuaM
            {
                _stuns.TryKnockdown(ent.Owner, knockdownTime, true);
                _throwing.TryThrow(ent, capped, ent.Comp, Transform(ent), _projQuery, speed, playSound: false); // LuaM
            }
            else
            {
                _physics.ApplyLinearImpulse(ent, direction * ent.Comp.Mass, body: ent.Comp);
            }
        }
    }

    private static bool GridQueryCallback(
        ref (List<Entity<PhysicsComponent>> List, HashSet<EntityUid> Processed, EntityQuery<PhysicsComponent> PhysicsQuery) state,
        in EntityUid uid)
    {
        if (state.Processed.Add(uid) && state.PhysicsQuery.TryComp(uid, out var body))
            state.List.Add((uid, body));

        return true;
    }

    private static bool GridQueryCallback(
        ref (List<Entity<PhysicsComponent>> List, HashSet<EntityUid> Processed, EntityQuery<PhysicsComponent> PhysicsQuery) state,
        in FixtureProxy proxy)
    {
        var owner = proxy.Entity;
        return GridQueryCallback(ref state, in owner);
    }

    /// <summary>
    /// Structure to hold impact tile processing data for batch processing
    /// </summary>
    private record struct ImpactTileData(Vector2i Tile, float Energy, float DistanceFactor);

    /// <summary>
    /// Gets the total mass of all entities and tiles (using ContentTileDefinition.Mass) belonging to this grid in a circle
    /// </summary>
    private float GetRegionMass(EntityUid uid, MapGridComponent grid, Vector2i centerTile, float radius, out int tileCount)
    {
        tileCount = 0;
        var mass = 0f;
        _countedEnts.Clear();

        foreach (var tileRef in _mapSystem.GetLocalTilesIntersecting(uid, grid, new Circle(centerTile, radius)))
        {
            var def = _turf.GetContentTileDefinition(tileRef);
            mass += def.Mass;
            tileCount++;

            _intersecting.Clear();
            _lookup.GetLocalEntitiesIntersecting(uid, tileRef.GridIndices, _intersecting, gridComp: grid);
            foreach (var localUid in _intersecting)
            {
                if (!_countedEnts.Add(localUid))
                    continue;

                if (_physicsQuery.TryComp(localUid, out var physics))
                    mass += physics.FixturesMass;
            }
        }
        return mass;
    }

    /// <summary>
    /// Processes a zone of tiles around the impact point
    /// </summary>
    private void ProcessImpactZone(EntityUid uid, MapGridComponent grid, Vector2i centerTile, float energy, Vector2 dir, float radius)
    {
        // Create a list of all tiles to process
        var tilesToProcess = new List<ImpactTileData>();

        // Pre-calculate all tiles that need processing
        foreach (var tileRef in _mapSystem.GetLocalTilesIntersecting(uid, grid, new Circle(centerTile, radius)))
        {
            var distance = centerTile - tileRef.GridIndices;
            // Calculate distance-based energy falloff
            float distanceFactor = 1.0f - distance.Length / (radius + 1);
            float tileEnergy = energy * distanceFactor;

            tilesToProcess.Add(new ImpactTileData(tileRef.GridIndices, tileEnergy, distanceFactor));
        }

        tilesToProcess.Sort((a, b) => b.DistanceFactor.CompareTo(a.DistanceFactor)); // LuaM: walls have to take the hit before what they cover

        // Process tiles sequentially for safety
        var brokenTiles = new List<(Vector2i, Tile)>();
        var sparkTiles = new List<Vector2i>();

        ProcessTileBatch(uid, grid, centerTile, tilesToProcess, dir, 0, tilesToProcess.Count, brokenTiles, sparkTiles); // LuaM: centerTile

        // Only proceed with visual effects if the entity still exists
        if (Exists(uid))
        {
            ProcessBrokenTilesAndSparks(uid, grid, brokenTiles, sparkTiles);
        }
    }

    /// <summary>
    /// Process a batch of tiles from the impact zone
    /// </summary>
    private void ProcessTileBatch(
        EntityUid uid,
        MapGridComponent grid,
        Vector2i centerTile, // LuaM
        List<ImpactTileData> tilesToProcess,
        Vector2 throwDirection,
        int startIndex,
        int endIndex,
        List<(Vector2i, Tile)> brokenTiles,
        List<Vector2i> sparkTiles)
    {
        // here so we don't have to `new` it every iteration
        var damageSpec = new DamageSpecifier()
        {
            DamageDict = { ["Blunt"] = 0, ["Structural"] = 0 }
        };

        var entitiesOnTile = new HashSet<Entity<TransformComponent>>();
        var tileCenter = new Vector2(grid.TileSize / 2f, grid.TileSize / 2f);
        _impactCover.Clear(); // LuaM

        for (var i = startIndex; i < endIndex; i++)
        {
            var tileData = tilesToProcess[i];

            bool canBreakTile = true;
            var coveredEnergy = tileData.Energy * MathF.Pow(_impactWallShare, CountImpactCover(centerTile, tileData.Tile)); // LuaM

            // Process entities on this tile
            entitiesOnTile.Clear();
            _lookup.GetLocalEntitiesIntersecting(uid, tileData.Tile, entitiesOnTile, gridComp: grid);

            // this loop is a hotspot so tell if you know how to optimise it
            foreach (var localEnt in entitiesOnTile)
            {
                // the query can ocassionally return entities barely touching this tile so check for that
                var toCenter = tileData.Tile + tileCenter - localEnt.Comp.Coordinates.Position;
                if (MathF.Abs(toCenter.X) > 0.5f || MathF.Abs(toCenter.Y) > 0.5f)
                    continue;

                // LuaM-start
                _physicsQuery.TryComp(localEnt, out var physics);
                var isCover = IsImpactCover(localEnt, physics);
                // LuaM-end

                if (_dmgQuery.TryComp(localEnt, out var damageable))
                {
                    // Apply damage scaled by distance but capped to prevent gibbing
                    var scaledDamage = (isCover ? tileData.Energy : coveredEnergy) * _damageMultiplier; // LuaM: the hull itself isn't covered
                    damageSpec.DamageDict["Blunt"] = scaledDamage;
                    damageSpec.DamageDict["Structural"] = scaledDamage * _structuralDamage;

                    _damageSys.TryChangeDamage(localEnt, damageSpec, damageable: damageable);
                }
                // might've been destroyed
                if (TerminatingOrDeleted(localEnt) || EntityManager.IsQueuedForDeletion(localEnt))
                    continue;

                // LuaM-start
                if (physics == null)
                    continue;

                if (isCover)
                    _impactCover.Add(tileData.Tile);
                // LuaM-end

                // no breaking tiles under walls that haven't been destroyed
                if ((physics.BodyType & BodyType.Static) != 0
                    && (physics.CollisionLayer & (int)CollisionGroup.Impassable) != 0)
                {
                    canBreakTile = false;
                }
                else
                {
                    var direction = CapImpactThrow(throwDirection * tileData.DistanceFactor); // LuaM
                    _throwing.TryThrow(localEnt, direction, physics, localEnt.Comp, _projQuery, direction.Length(), playSound: false);
                }
            }

            // Mark tiles for spark effects
            if (tileData.Energy > _sparkEnergy && tileData.DistanceFactor > 0.7f && _random.Prob(_sparkChance))
                sparkTiles.Add(tileData.Tile);

            if (!canBreakTile)
                continue;

            // Mark tiles for breaking/effects
            var def = _turf.GetContentTileDefinition(_mapSystem.GetTileRef(uid, grid, tileData.Tile));
            // LuaM-start
            if (BreakImpactTile(def, coveredEnergy) is { } left)
                brokenTiles.Add((tileData.Tile, left));
            // LuaM-end
        }
    }

    /// <summary>
    /// Process visual effects and tile breaking after entity processing
    /// </summary>
    private void ProcessBrokenTilesAndSparks(
        EntityUid uid,
        MapGridComponent grid,
        List<(Vector2i, Tile)> brokenTiles,
        List<Vector2i> sparkTiles)
    {
        // Break tiles
        _mapSystem.SetTiles(uid, grid, brokenTiles);

        if (TerminatingOrDeleted(uid))
            return;

        // Spawn spark effects
        foreach (var tile in sparkTiles)
        {
            var coords = _mapSystem.GridTileToLocal(uid, grid, tile);
            Spawn(_sparkEffect, coords);
        }
    }

    /// <summary>
    /// Check whether this impact should be logged to admins.
    /// Used to prevent spamming logs.
    /// </summary>
    private bool CheckShouldLog(EntityUid uid)
    {
        return !(_impactedAt.ContainsKey(uid) && _gameTiming.CurTime < _impactedAt[uid] + _adminLogSpacing);
    }
}
