using System.Numerics;
using Content.Server.Parallax;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._LuaM.Vehicles.Components; // LuaM
using Content.Shared._WG.LandingGuide;
using Content.Shared._WG.Planets;
using Content.Shared.Doors.Components; // LuaM
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;

namespace Content.Server._CE.ZLevels.Core;

public sealed partial class CEZLevelsSystem
{
    [Dependency] private BiomeSystem _wgLandingBiome = default!;
    /// <summary>Clearance, in metres, broken around an impacting hull's tiles.</summary>
    public const float WGLandingClearance = 1f;

    /// <summary>
    /// Clearance, in metres, broken around a hull that set down gently: what it would rest against, such as a tree
    /// beside it, and no more. Left standing, those shove the hull about as it settles.
    /// </summary>
    public const float WGSetDownClearance = 0.25f;

    private readonly List<CESharedZLevelsSystem.CEWallContact> _wgLandedContacts = new();

    /// <summary>Clear breathing room around a hull that came down, without touching other grids or occupants.</summary>
    /// <param name="grownOnly">Break only what the planet grew, such as trees and rock, and leave what someone built.</param>
    public void WgClearLandingObstacles(EntityUid hull, bool reportImpacts = false, float clearance = WGLandingClearance,
        bool grownOnly = false)
    {
        if (HasComp<WGDetachedTerrainComponent>(hull) || !WgHasSkidGround(hull)
            || !TryComp<MapGridComponent>(hull, out var hullGrid)
            || Transform(hull).MapUid is not { } ground
            || !TryComp<MapGridComponent>(ground, out var groundGrid))
            return;

        var bounds = _transform.GetWorldMatrix(hull).TransformBox(hullGrid.LocalAABB).Enlarged(clearance + 1f);
        var obstacles = new HashSet<EntityUid>();
        foreach (var obstacle in _map.GetAnchoredEntities(ground, groundGrid, new Box2Rotated(bounds, Angle.Zero)))
        {
            if (TerminatingOrDeleted(obstacle) || Transform(obstacle).GridUid != ground
                || HasComp<FTLSmashImmuneComponent>(obstacle) // LuaM
                || !TryComp<FixturesComponent>(obstacle, out var fixtures) || !WGLandingSurveySystem.IsSolid(fixtures))
                continue;

            var pos = _transform.GetWorldPosition(obstacle);

            if (grownOnly
                && !(TryComp<Content.Shared.Parallax.Biomes.BiomeComponent>(ground, out var biome)
                     && _wgLandingBiome.WgIsBiomeSpawned((ground, biome), obstacle, _map.WorldToTile(ground, groundGrid, pos))))
                continue;
            var half = new Vector2(groundGrid.TileSize * 0.5f + clearance);
            // Query real hull tiles so empty corners and large gaps between wings are preserved, even at an angle.
            foreach (var tile in _map.GetTilesIntersecting(hull, hullGrid, new Box2(pos - half, pos + half)))
            {
                if (tile.Tile.IsEmpty)
                    continue;
                obstacles.Add(obstacle);
                break;
            }
        }

        foreach (var obstacle in obstacles)
        {
            WgBreakLandingObstacle(hull, (ground, groundGrid), obstacle, reportImpacts);
        }
    }

    /// <summary>
    /// Breaks anything solid a hull that just came down overlaps and would keep being shoved out of, grown or placed,
    /// so no way of landing leaves a hull wedged. A wall it barely touches stays; the hull slides off that by itself.
    /// </summary>
    public void WgBreakLandedContacts(EntityUid hull)
    {
        if (HasComp<WGDetachedTerrainComponent>(hull) || !WgHasSkidGround(hull)
            || Transform(hull).MapUid is not { } ground
            || !TryComp<MapGridComponent>(ground, out var groundGrid))
            return;

        _wgLandedContacts.Clear();
        GetWallContacts(hull, _wgLandedContacts);

        var margin = (0.5f - WGLandingSurveySystem.ObstacleHalfExtent) * groundGrid.TileSize;
        foreach (var contact in _wgLandedContacts)
        {
            var overlapX = MathF.Min(contact.ShipTile.Right, contact.WallTile.Right) - MathF.Max(contact.ShipTile.Left, contact.WallTile.Left);
            var overlapY = MathF.Min(contact.ShipTile.Top, contact.WallTile.Top) - MathF.Max(contact.ShipTile.Bottom, contact.WallTile.Bottom);
            var wall = contact.Wall;

            if (TerminatingOrDeleted(wall) || EntityManager.IsQueuedForDeletion(wall)
                || Transform(wall).GridUid != ground || HasComp<FTLSmashImmuneComponent>(wall))
                continue;

            // Crushable things go at any overlap; a wall only where the survey would have called it under the hull.
            var least = _wgLandingSurvey.IsCrushable(wall) ? WallPenetrationDeadZone : margin;
            if (overlapX > least && overlapY > least)
                WgBreakLandingObstacle(hull, (ground, groundGrid), wall, false);
        }
    }

    private void WgBreakLandingObstacle(EntityUid hull, Entity<MapGridComponent> ground, EntityUid obstacle, bool reportImpact)
    {
        var index = _map.WorldToTile(ground, ground.Comp, _transform.GetWorldPosition(obstacle));
        var min = new Vector2(index.X, index.Y) * ground.Comp.TileSize;
        var reserved = new List<(Vector2i, Tile)>();
        _wgLandingBiome.ReserveTiles(ground, new Box2(min, min + new Vector2(ground.Comp.TileSize)), reserved, mapGrid: ground.Comp);
        if (reportImpact)
            _wgFlight.GroundObstacleImpact(hull, _transform.GetWorldPosition(obstacle));
        LuaMDropCrushed(hull, obstacle); // LuaM
        _wgDestructible.BreakEntity(obstacle);
        if (!TerminatingOrDeleted(obstacle))
            QueueDel(obstacle);
    }

    // LuaM-start
    /// <summary>How far, in half-metre steps, a crushed obstacle's drop is carried out from under a hull.</summary>
    private const int LuaMDropSearchSteps = 64;

    /// <summary>Half the side, in metres, of a crushable thing's box: a tree whose box reaches under the hull goes.</summary>
    private const float LuaMCrushHalfExtent = 0.35f;

    /// <summary>
    /// Breaks the crushable things, such as trees, a hull is about to set down on, anchored or loose, before it arrives:
    /// a loose tree left under it was picked up by the hull's grid and flown off with it. Their logs land beside it.
    /// </summary>
    private void LuaMCrushUnder(EntityUid hull, EntityUid destination)
    {
        if (!TryComp<MapGridComponent>(hull, out var hullGrid) || !TryComp<MapComponent>(destination, out var map))
            return;

        var bounds = _transform.GetWorldMatrix(hull).TransformBox(hullGrid.LocalAABB).Enlarged(LuaMCrushHalfExtent);
        var found = new HashSet<Entity<VehicleCrushableComponent>>();
        _luamDebrisLookup.GetEntitiesIntersecting(map.MapId, bounds, found,
            LookupFlags.Static | LookupFlags.Dynamic | LookupFlags.Sundries);

        foreach (var obstacle in found)
        {
            if (TerminatingOrDeleted(obstacle) || HasComp<FTLSmashImmuneComponent>(obstacle)
                || HasComp<DoorComponent>(obstacle)) // LuaM: rammable shop doors still follow normal landing clearance.
                continue;

            var xform = Transform(obstacle);
            var pos = _transform.GetWorldPosition(xform);
            if (xform.GridUid == hull || !LuaMBoxOverHull(hull, hullGrid, pos))
                continue;

            if (xform.GridUid is { } ground && TryComp<MapGridComponent>(ground, out var groundGrid))
            {
                WgBreakLandingObstacle(hull, (ground, groundGrid), obstacle, false);
                continue;
            }

            LuaMDropCrushed(hull, obstacle);
            _wgDestructible.BreakEntity(obstacle);
            if (!TerminatingOrDeleted(obstacle))
                QueueDel(obstacle);
        }
    }

    private bool LuaMBoxOverHull(EntityUid hull, MapGridComponent grid, Vector2 centre)
    {
        if (LuaMOverHull(hull, grid, centre))
            return true;

        for (var x = -1; x <= 1; x += 2)
        for (var y = -1; y <= 1; y += 2)
        {
            if (LuaMOverHull(hull, grid, centre + new Vector2(x, y) * LuaMCrushHalfExtent))
                return true;
        }

        return false;
    }

    private bool LuaMOverHull(EntityUid hull, MapGridComponent grid, Vector2 world)
    {
        return _map.TryGetTileRef(hull, grid, _map.WorldToTile(hull, grid, world), out var tile) && !tile.Tile.IsEmpty;
    }

    /// <summary>
    /// Leaves what a crushed obstacle drops (a tree's logs) on the ground beside the hull, never on a deck: the hull's
    /// own, which may not have arrived over it yet, or another grid's.
    /// </summary>
    private void LuaMDropCrushed(EntityUid hull, EntityUid obstacle)
    {
        if (!TryComp<VehicleCrushableComponent>(obstacle, out var crushable) || crushable.Drop is not { } drop
            || !TryComp<MapGridComponent>(hull, out var hullGrid))
            return;

        var at = _transform.GetMapCoordinates(obstacle);
        var away = at.Position - _transform.GetWorldMatrix(hull).TransformBox(hullGrid.LocalAABB).Center;
        away = away.LengthSquared() > 0.0001f ? Vector2.Normalize(away) * 0.5f : new Vector2(0.5f, 0f);

        var steps = 0;
        while (OnDeck(at) && steps++ < LuaMDropSearchSteps)
        {
            at = at.Offset(away);
        }

        if (OnDeck(at))
            return;

        Spawn(drop, at.Offset(away));

        bool OnDeck(MapCoordinates point)
        {
            return LuaMOverHull(hull, hullGrid, point.Position) || LuaMOnDeck(point);
        }
    }

    /// <summary>Whether a point lies on some grid standing over the map's own ground: a hull's deck.</summary>
    private bool LuaMOnDeck(MapCoordinates at)
    {
        var map = _map.GetMapOrInvalid(at.MapId);
        return _map.TryFindGridAt(map, at.Position, out var grid, out _) && grid != map;
    }
    // LuaM-end
}
