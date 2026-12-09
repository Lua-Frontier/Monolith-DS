/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Server._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.Components; // LuaM
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Server.Explosion.EntitySystems; // LuaM
using Robust.Shared.Map; // LuaM
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server._CE.ZLevels.Core;

/// <summary>
/// Bounces a grid flying at a z-level off the walls standing on that level's terrain.
///
/// This cannot go through the physics solver: the engine only collides a grid's tile geometry
/// against ANOTHER grid's tile geometry (grid-versus-loose-entity is a documented gap), and a wall
/// is an anchored entity, not a tile, so no fixture we could add is reachable from a moving hull. So
/// the hull-versus-wall test (<see cref="CESharedZLevelsSystem.GetWallContacts"/>) and the response
/// are done here by hand. Floors are the skid system's job; this is only the vertical obstructions.
/// </summary>
public sealed partial class CEZLevelsSystem
{
    /// <summary>
    /// How much of the speed driven into a wall is returned as rebound. Below
    /// <see cref="WallBounceMinSpeed"/> the hull just stops against the wall instead of jittering on
    /// tiny reflected velocities.
    /// </summary>
    private const float WallRestitution = 0.4f;

    /// <summary>Speed (m/s) into a wall under which the hull stops dead rather than rebounding.</summary>
    private const float WallBounceMinSpeed = 0.4f;

    /// <summary>
    /// Ignore penetrations shallower than this (m) so a hull resting flush against a wall isn't
    /// nudged every tick by floating-point noise.
    /// </summary>
    private const float WallPenetrationDeadZone = 0.01f;

    private readonly List<CESharedZLevelsSystem.CEWallContact> _wallContacts = new();

    /// <summary>
    /// Pushes any flying grid out of the walls it has driven into and rebounds it.
    /// </summary>
    private void UpdateWallCollision()
    {
        var query = EntityQueryEnumerator<CEZGridFallerComponent, MapGridComponent, PhysicsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out _, out var body, out var xform))
        {
            if (body.BodyType == BodyType.Static) // Stopped.
                continue;

            if (!body.Awake) // WOLFGATE(Performance): a sleeping hull has not moved since its last check
                continue;

            if (xform.MapUid is not { } map
                || !_zMapQuery.HasComp(map) // wall collision only applies on Z levels
                || !_mapGridQuery.HasComp(map)) // only relevant if the map has a mapgrid
                continue;

            _wallContacts.Clear();

            GetWallContacts(uid, _wallContacts);
            if (_wallContacts.Count == 0)
                continue;

            if (WgPloughThroughWalls(uid, body)) // WOLFGATE(Planets): a skidding hull flattens obstacles instead of bouncing.
                continue;

            ResolveWallCollision(uid, body);
        }
    }

    private void ResolveWallCollision(EntityUid grid, PhysicsComponent body)
    {
        // Per-axis minimum translation: separate each contacting hull tile along whichever axis needs
        // the least movement, keeping the deepest overlap found against a wall on each side. Corners
        // (walls on two sides) resolve on both axes independently, which is the right escape. Named by
        // the side the WALL is on, so the sign of the fix and the reflected velocity stay in step.
        var wallPosX = 0f; // a wall on the hull's +X side (hull rammed it moving +X)
        var wallNegX = 0f;
        var wallPosY = 0f;
        var wallNegY = 0f;

        foreach (var contact in _wallContacts)
        {
            var ship = contact.ShipTile;
            var wall = contact.WallTile;

            var overlapX = MathF.Min(ship.Right, wall.Right) - MathF.Max(ship.Left, wall.Left);
            var overlapY = MathF.Min(ship.Top, wall.Top) - MathF.Max(ship.Bottom, wall.Bottom);

            if (overlapX <= WallPenetrationDeadZone || overlapY <= WallPenetrationDeadZone)
                continue;

            if (overlapX < overlapY)
            {
                if (ship.Center.X < wall.Center.X)
                    wallPosX = MathF.Max(wallPosX, overlapX); // wall to the hull's right
                else
                    wallNegX = MathF.Max(wallNegX, overlapX);
            }
            else
            {
                if (ship.Center.Y < wall.Center.Y)
                    wallPosY = MathF.Max(wallPosY, overlapY);
                else
                    wallNegY = MathF.Max(wallNegY, overlapY);
            }
        }

        // Push away from whichever side carries a wall: a wall on +X shoves the hull in -X.
        // WOLFGATE(Planets) START: pinned between walls an axis has no way out; pushing by the difference swaps the overlaps and shakes the hull forever.
        // var displacement = new Vector2(wallNegX - wallPosX, wallNegY - wallPosY);
        var displacement = new Vector2(
            wallNegX > 0f && wallPosX > 0f ? 0f : wallNegX - wallPosX,
            wallNegY > 0f && wallPosY > 0f ? 0f : wallNegY - wallPosY);
        // WOLFGATE END
        if (displacement == Vector2.Zero)
            return;

        _transform.SetWorldPosition(grid, _transform.GetWorldPosition(grid) + displacement);

        // Rebound only the velocity components actually driving into a wall, one axis at a time, so a
        // grazing hit on one axis leaves motion on the other untouched.
        var velocity = body.LinearVelocity;
        velocity.X = ReflectAxis(velocity.X, wallOnPositiveSide: wallPosX > 0f, wallOnNegativeSide: wallNegX > 0f);
        velocity.Y = ReflectAxis(velocity.Y, wallOnPositiveSide: wallPosY > 0f, wallOnNegativeSide: wallNegY > 0f);

        if (velocity != body.LinearVelocity)
            _physics.SetLinearVelocity(grid, velocity, body: body);
    }

    // LuaM-start
    private List<Entity<MapGridComponent>> _luamGapGrids = new();

    /// <summary>
    /// A hull flying in the gap between two levels flies through the storey of the level below it: that level's walls
    /// stand up to the floor above, so it hits them as it does at the level. Grids standing on the nearer level
    /// (stations, parked hulls) are rammed as if it flew at that level: up to the middle of the gap the level below,
    /// above it the level above. Only grid contacts the hull moved into this tick count; overlap left by crossing the
    /// middle of the gap vertically is the ceiling and landing checks' job.
    /// </summary>
    private void LuaMUpdateGapCollision(float frameTime)
    {
        var query = EntityQueryEnumerator<CEZGridFallerComponent, MapGridComponent, PhysicsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var faller, out var grid, out var body, out var xform))
        {
            if (body.BodyType == BodyType.Static || !body.Awake || body.LinearVelocity.LengthSquared() < 0.0001f
                || xform.MapUid is not { } map
                || !TryComp<CEZTransitMapComponent>(map, out var transit)
                || transit.TransitAbove != null || transit.TransitBelow != null // convoys keep their layers in step elsewhere
                || !ZPhysicsQuery.TryComp(uid, out var zPhys))
                continue;

            _wallContacts.Clear();
            if (transit.LowerMap is { } storey)
            {
                GetWallContacts(uid, _wallContacts, storey);
                // Only a wall under the floor above stands the storey high; rock and fences in the open stay under the hull.
                _wallContacts.RemoveAll(contact => !LuaMFloorAbove(transit.UpperMap, contact.WallTile.Center));
            }

            if ((zPhys.LocalPosition <= 0.5f ? transit.LowerMap : transit.UpperMap) is { } level)
                LuaMGetGapContacts((uid, grid), level, body.LinearVelocity * frameTime, _wallContacts);

            if (_wallContacts.Count == 0)
                continue;

            LuaMRamCrash((uid, faller, body), map);
            ResolveWallCollision(uid, body);
        }
    }

    /// <summary>Speed (m/s) at or above which a hull ramming a grid between levels crashes into it instead of bouncing.</summary>
    public const float LuaMRamCrashSpeed = 8f;

    /// <summary>A ram's blast on each side grows with the hull's speed squared: 32 at the crash speed, 200 at 20 m/s.</summary>
    private const float LuaMRamIntensityPerSpeedSquared = 0.5f;

    /// <summary>The most a ram's blast on each side grows to, reached at 20 m/s.</summary>
    private const float LuaMRamMaxIntensity = 200f;

    private readonly Dictionary<EntityUid, (Vector2 Sum, int Count)> _luamRamPoints = new();

    private const float LuaMRamSlope = 3f;
    private const float LuaMRamMaxTileIntensity = 10f;
    private static readonly TimeSpan LuaMRamCooldown = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A fast ram tears into both the hull and what it hit, as a ram at a level does; the rebound after it keeps the
    /// hull from sinking into the building. Only the speed driven into what was hit counts: a hull grazing a wall
    /// alongside it at full speed scrapes and bounces, it does not crash. Each map hit blasts at the middle of its own
    /// contacts, the hull's gap at the middle of all of them.
    /// </summary>
    private void LuaMRamCrash(Entity<CEZGridFallerComponent, PhysicsComponent> hull, EntityUid hullMap)
    {
        var speed = LuaMSpeedIntoContacts(hull.Comp2.LinearVelocity);
        if (!float.IsFinite(speed) || speed < LuaMRamCrashSpeed || _timing.CurTime < hull.Comp1.LuaMNextRamCrash)
            return;

        _luamRamPoints.Clear();
        var all = Vector2.Zero;
        var count = 0;
        foreach (var contact in _wallContacts)
        {
            if (!LuaMOverlaps(contact.ShipTile, contact.WallTile) || Transform(contact.Wall).MapUid is not { } map)
                continue;

            var point = contact.ShipTile.Intersect(contact.WallTile).Center;
            var (sum, hits) = _luamRamPoints.GetValueOrDefault(map);
            _luamRamPoints[map] = (sum + point, hits + 1);
            all += point;
            count++;
        }

        if (count == 0)
            return;

        hull.Comp1.LuaMNextRamCrash = _timing.CurTime + LuaMRamCooldown;
        _luamRamPoints[hullMap] = (all, count);

        var intensity = MathF.Min(LuaMRamIntensityPerSpeedSquared * speed * speed, LuaMRamMaxIntensity);
        foreach (var (map, (sum, hits)) in _luamRamPoints)
        {
            _explosion.QueueExplosion(new MapCoordinates(sum / hits, Transform(map).MapID),
                ExplosionSystem.DefaultExplosionPrototypeId,
                intensity,
                LuaMRamSlope,
                LuaMRamMaxTileIntensity,
                cause: hull);
        }
    }

    private bool LuaMFloorAbove(EntityUid? upper, Vector2 position)
    {
        return upper is { } map && _mapGridQuery.TryComp(map, out var floor)
            && _map.TryGetTileRef(map, floor, _map.WorldToTile(map, floor, position), out var tile) && !tile.Tile.IsEmpty;
    }

    /// <summary>The velocity's part along the contacts' normal, by the same least-overlap axis the rebound uses.</summary>
    private float LuaMSpeedIntoContacts(Vector2 velocity)
    {
        var normal = Vector2.Zero;
        foreach (var contact in _wallContacts)
        {
            var ship = contact.ShipTile;
            var wall = contact.WallTile;
            var overlapX = MathF.Min(ship.Right, wall.Right) - MathF.Max(ship.Left, wall.Left);
            var overlapY = MathF.Min(ship.Top, wall.Top) - MathF.Max(ship.Bottom, wall.Bottom);
            if (overlapX <= WallPenetrationDeadZone || overlapY <= WallPenetrationDeadZone)
                continue;

            normal += overlapX < overlapY
                ? new Vector2(MathF.Sign(wall.Center.X - ship.Center.X), 0f)
                : new Vector2(0f, MathF.Sign(wall.Center.Y - ship.Center.Y));
        }

        if (normal.LengthSquared() < 0.0001f)
            return 0f;

        return MathF.Max(0f, Vector2.Dot(velocity, Vector2.Normalize(normal)));
    }

    private void LuaMGetGapContacts(Entity<MapGridComponent> hull, EntityUid level, Vector2 step, List<CESharedZLevelsSystem.CEWallContact> contacts)
    {
        var hullMatrix = _transform.GetWorldMatrix(hull);
        var hullBounds = hullMatrix.TransformBox(hull.Comp.LocalAABB);
        _luamGapGrids.Clear();
        _map.FindGridsIntersecting(level, hullBounds, ref _luamGapGrids, approx: true, includeMap: false);

        var tileSize = hull.Comp.TileSize;
        var tileHalf = new Vector2(tileSize * 0.5f);
        foreach (var other in _luamGapGrids)
        {
            if (other.Owner == level || other.Owner == hull.Owner)
                continue;

            var otherMatrix = _transform.GetWorldMatrix(other);
            var area = hullBounds.Intersect(otherMatrix.TransformBox(other.Comp.LocalAABB));
            if (area.IsEmpty())
                continue;

            var otherHalf = new Vector2(other.Comp.TileSize * 0.5f);
            foreach (var shipTile in _map.GetTilesIntersecting(hull, hull.Comp, area.Enlarged(tileSize)))
            {
                var shipCentre = Vector2.Transform((shipTile.GridIndices + new Vector2(0.5f)) * tileSize, hullMatrix);
                var shipBox = new Box2(shipCentre - tileHalf, shipCentre + tileHalf);
                // Only a tile coming in from outside the grid rams it; one already over it (a hull lifting off a roof)
                // moves about freely.
                var before = shipBox.Translated(-step);
                var wasOver = false;
                foreach (var wallTile in _map.GetTilesIntersecting(other, other.Comp, before))
                {
                    var wallCentre = Vector2.Transform((wallTile.GridIndices + new Vector2(0.5f)) * other.Comp.TileSize, otherMatrix);
                    if (!LuaMOverlaps(before, new Box2(wallCentre - otherHalf, wallCentre + otherHalf)))
                        continue;

                    wasOver = true;
                    break;
                }

                if (wasOver)
                    continue;

                foreach (var wallTile in _map.GetTilesIntersecting(other, other.Comp, shipBox))
                {
                    var wallCentre = Vector2.Transform((wallTile.GridIndices + new Vector2(0.5f)) * other.Comp.TileSize, otherMatrix);
                    var wallBox = new Box2(wallCentre - otherHalf, wallCentre + otherHalf);
                    if (!LuaMOverlaps(shipBox, wallBox))
                        continue;

                    contacts.Add(new CESharedZLevelsSystem.CEWallContact(shipBox, wallBox, other));
                }
            }
        }
    }

    private static bool LuaMOverlaps(Box2 a, Box2 b)
    {
        return MathF.Min(a.Right, b.Right) - MathF.Max(a.Left, b.Left) > WallPenetrationDeadZone
            && MathF.Min(a.Top, b.Top) - MathF.Max(a.Bottom, b.Bottom) > WallPenetrationDeadZone;
    }
    // LuaM-end

    /// <summary>
    /// Reflects one velocity axis if it is moving into a wall on that side: a wall on the +side
    /// reverses +velocity, a wall on the -side reverses -velocity. Slow impacts stop instead of
    /// bouncing, so the hull doesn't jitter on tiny reflected speeds.
    /// </summary>
    private static float ReflectAxis(float v, bool wallOnPositiveSide, bool wallOnNegativeSide)
    {
        if (wallOnPositiveSide && v > 0f || wallOnNegativeSide && v < 0f)
            return MathF.Abs(v) < WallBounceMinSpeed ? 0f : -v * WallRestitution;

        return v;
    }
}
