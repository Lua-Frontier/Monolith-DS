using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
// LuaM-start
using Content.Server._WG.Planets;
using Content.Server.Ame.Components;
using Content.Server.Ame.EntitySystems;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Power.Generator;
using Content.Server.Shuttles.Systems;
using Content.Shared._WG.Planets;
using Content.Shared._WG.Planets.Flight;
using Content.Shared.Power.Components;
using Content.Shared.Power.Generator;
// LuaM-end
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Station.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.PlanetPois;
using Content.Shared.EntityTable;
using Content.Shared.Gravity;
using Content.Shared.Light.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Content.Shared.Physics;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;

namespace Content.Server._WG.PlanetPois;

/// <summary>
/// Crashed ships: a shipyard hull, torn open where it hit, lying at whatever angle it came to rest off the roads, with
/// the world creeping over its deck and its wildlife living inside.
/// </summary>
public sealed partial class WGPlanetPoiSystem
{
    [Dependency] private EntityTableSystem _entityTables = default!;

    // LuaM-start
    [Dependency] private AmeControllerSystem _wreckAme = default!;
    [Dependency] private GeneratorSystem _wreckGenerators = default!;
    [Dependency] private BatterySystem _wreckBatteries = default!;
    [Dependency] private ThrusterSystem _wreckThrusters = default!;
    [Dependency] private WGOrbitEntrySystem _wreckEntry = default!;

    private List<VesselPrototype> WreckPool(WGPlanetWrecks wrecks)
    {
        return _proto.EnumeratePrototypes<VesselPrototype>()
            .Where(vessel => !vessel.Abstract && vessel.Purchasable && wrecks.Sizes.Contains(vessel.Category) && vessel.ShuttlePath != default)
            .OrderBy(vessel => vessel.ID)
            .ToList();
    }
    // LuaM-end

    private const string WreckName = "wg-poi-wreck";
    private const int WreckAttempts = 64;

    /// <summary>Tiles kept between a wreck and anything pinned: sites, roads, cavern mouths.</summary>
    private const float WreckClearance = 3f;

    /// <summary>Tiles between the spots tried when random tries find nowhere for a wreck or camp.</summary>
    private const int WreckSweepStep = 6;

    private async Task PlaceWrecksAsync(EntityUid ground, MapGridComponent grid, BiomeComponent biome, EntityUid orbit, Vector2 centre, float radius,
        WGPlanetPoiTablePrototype table, WGPlanetPoiComponent record, HashSet<EntityUid> created)
    {
        if (table.Wrecks is not { } wrecks)
            return;
        if (!_proto.TryIndex(wrecks.Theme, out var theme))
        {
            Log.Error($"Unknown wreck theme {wrecks.Theme} in {table.ID}.");
            return;
        }

        var pool = WreckPool(wrecks); // LuaM
        if (pool.Count == 0)
            return;

        record.WreckTable = table.ID; // LuaM
        var count = _random.Next(wrecks.MinCount, wrecks.MaxCount + 1);
        // LuaM-start: a large hull may find no dry site. Retry with other designs without relaxing clearance.
        var placed = 0;
        var attempts = count * Math.Max(1, wrecks.HullAttempts);
        for (var i = 0; i < attempts && placed < count && pool.Count > 0; i++)
        {
            await _preload.Breathe();
            if (TerminatingOrDeleted(ground))
                return;
            var vessel = _random.Pick(pool);
            if (await TryPlaceWreckAsync(ground, grid, biome, orbit, centre, radius, table, record, wrecks, theme, vessel, created))
                placed++;
            else
                pool.Remove(vessel);
        }

        if (placed < count && !TerminatingOrDeleted(ground))
            Log.Warning($"Only {placed}/{count} wrecks fit on {ToPrettyString(ground)}.");
        // LuaM-end
    }

    private async Task<bool> TryPlaceWreckAsync(EntityUid ground, MapGridComponent grid, BiomeComponent biome, EntityUid orbit, Vector2 centre, float radius,
        WGPlanetPoiTablePrototype table, WGPlanetPoiComponent record, WGPlanetWrecks wrecks, WGWreckThemePrototype theme, VesselPrototype vessel,
        HashSet<EntityUid> created)
    {
        var stagingMap = _maps.CreateMap(out var stagingId, runMapInit: false);
        try
        {
            if (await LoadGridAsync(stagingId, vessel.ShuttlePath) is not { } ship || TerminatingOrDeleted(ground))
                return false;
            var hull = ship.Comp.LocalAABB;
            var reach = hull.Size.Length() / 2f;
            // LuaM-start
            if (!TryWreckSpot((ground, biome), grid, centre, radius, table, reach, out var spot, wrecks.EdgeMargin,
                    sweepRing: wrecks.HullAttempts <= 1, sites: record)
                || !WreckHull(ship, theme, wrecks.Breach))
                return false;
            // LuaM-end

            // The hull comes to rest at any angle, its middle on the spot.
            var angle = _random.NextAngle();
            var targetMap = Transform(ground).MapUid ?? ground;
            var world = _transform.ToMapCoordinates(new EntityCoordinates(ground, spot)).Position - angle.RotateVec(hull.Center);
            _transform.SetCoordinates(ship.Owner, new EntityCoordinates(targetMap, world));
            _transform.SetLocalRotation(ship.Owner, angle);
            created.Add(ship.Owner);
            await InitializeTransferredAsync(ship.Owner, _maps.IsInitialized(targetMap), _maps.IsPaused(targetMap));
            if (TerminatingOrDeleted(ground) || TerminatingOrDeleted(ship))
                return false;
            DisableWreckPower(ship.Owner); // LuaM: portable generators can start in MapInit.
            SettleWreck(ship);

            // Clear and pin the ground under it, so nothing the biome grows comes up through the deck.
            var under = new HashSet<Vector2i>();
            var anchored = new List<EntityUid>();
            for (var x = (int) MathF.Floor(spot.X - reach); x <= (int) MathF.Ceiling(spot.X + reach); x++)
            for (var y = (int) MathF.Floor(spot.Y - reach); y <= (int) MathF.Ceiling(spot.Y + reach); y++)
            {
                var tile = new Vector2i(x, y);
                if (Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), spot) > reach)
                    continue;
                under.Add(tile);
                anchored.Clear();
                var enumerator = _maps.GetAnchoredEntities(ground, grid, tile);
                while (enumerator.MoveNext(out var uid))
                    anchored.Add(uid.Value);
                foreach (var uid in anchored)
                    QueueDel(uid);
            }

            // Ground the biome hasn't laid yet would stay empty once pinned: lay it now.
            var fill = new List<(Vector2i, Tile)>();
            foreach (var tile in under)
            {
                if (_maps.GetTileRef(ground, grid, tile).Tile.IsEmpty && _biome.TryGetBiomeTile(ground, grid, tile, out var natural))
                    fill.Add((tile, natural.Value));
            }
            if (fill.Count > 0)
                _maps.SetTiles(ground, grid, fill);
            _biome.WgPinTiles((ground, biome), under);

            await _preload.Breathe();
            if (TerminatingOrDeleted(ground) || TerminatingOrDeleted(ship))
                return false;
            await SpawnWreckFaunaAsync(ship, theme);
            if (TerminatingOrDeleted(ground) || TerminatingOrDeleted(ship))
                return false;

            var origin = spot.Floored();
            var bounds = new Box2i((int) MathF.Floor(spot.X - reach), (int) MathF.Floor(spot.Y - reach),
                (int) MathF.Ceiling(spot.X + reach) + 1, (int) MathF.Ceiling(spot.Y + reach) + 1);
            var site = new WGPlanetPoiSite
            {
                Name = WreckName,
                Origin = origin,
                Bounds = bounds,
                TileCount = under.Count,
                Connection = WGPlanetPoiConnection.Isolated,
                Expeditions = false,
                Difficulty = table.Difficulty,
            };
            site.Signal = SpawnSignal(ground, orbit, origin, new WGPlanetPoiEntry { Name = WreckName }, table);
            created.Add(site.Signal);
            record.Sites.Add(site);
            ClearFurnitureInside(record, bounds);
            return true;
        }
        finally
        {
            if (!TerminatingOrDeleted(stagingMap))
                QueueDel(stagingMap);
        }
    }

    /// <summary>
    /// Somewhere off the roads, clear of the sites and the landing zone, with nothing pinned under the hull; between the
    /// landing zone and <paramref name="edgeMargin"/> (the table's when null) of the edge.
    /// </summary>
    private bool TryWreckSpot(Entity<BiomeComponent> ground, MapGridComponent grid, Vector2 centre, float radius, WGPlanetPoiTablePrototype table,
        float reach, out Vector2 spot, int? edgeMargin = null, bool sweepRing = true,
        WGPlanetPoiComponent? sites = null, WGPlanetNetworkComponent? falling = null) // LuaM
    {
        spot = default;
        var inner = table.CentreClear + reach + WreckClearance;
        var outer = radius - (edgeMargin ?? table.EdgeMargin) - reach;
        if (outer <= inner)
            return false;

        var clear = reach + WreckClearance;
        bool Free(Vector2 candidate)
        {
            // LuaM-start
            if (sites != null && table.Wrecks is { } settings
                && !ClearOfSites(candidate, reach, sites, settings, falling != null))
                return false;
            if (falling != null && (_maps.GetTileRef(ground.Owner, grid, candidate.Floored()).Tile.IsEmpty
                                     || !ClearDescent(falling, candidate, clear)))
                return false;
            // LuaM-end

            for (var x = (int) MathF.Floor(candidate.X - clear); x <= (int) MathF.Ceiling(candidate.X + clear); x++)
            for (var y = (int) MathF.Floor(candidate.Y - clear); y <= (int) MathF.Ceiling(candidate.Y + clear); y++)
            {
                if (Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), candidate) <= clear
                    && (_biome.WgIsPinned(ground, new Vector2i(x, y)) || _biome.WgIsWater(ground, new Vector2i(x, y))))
                    return false;
            }

            return true;
        }

        for (var attempt = 0; attempt < WreckAttempts; attempt++)
        {
            spot = centre + _random.NextAngle().ToVec() * MathF.Sqrt(_random.NextFloat(inner * inner, outer * outer));
            if (Free(spot))
                return true;
        }

        if (!sweepRing)
            return false;

        // Lakes and roads can leave only a few gaps big enough, which random tries miss: sweep the whole ring.
        var sweep = new List<Vector2>();
        for (var x = -outer; x <= outer; x += WreckSweepStep)
        for (var y = -outer; y <= outer; y += WreckSweepStep)
        {
            var offset = new Vector2(x, y);
            if (offset.LengthSquared() is var distance && distance >= inner * inner && distance <= outer * outer)
                sweep.Add(centre + offset);
        }

        _random.Shuffle(sweep);
        foreach (var candidate in sweep)
        {
            if (!Free(candidate))
                continue;
            spot = candidate;
            return true;
        }

        return false;
    }

    // LuaM-start
    internal static bool ClearOfSites(Vector2 centre, float reach, WGPlanetPoiComponent sites, WGPlanetWrecks settings,
        bool falling = false)
    {
        foreach (var site in sites.Sites)
        {
            // A custom POI table may omit margins. Still exclude the entire site during live play.
            var margin = Math.Max(falling ? WreckClearance : 0f, site.City ? settings.CityClearance : settings.SiteClearance);
            if (margin <= 0)
                continue;
            var bounds = site.Bounds;
            var closest = Vector2.Clamp(centre, new Vector2(bounds.Left, bounds.Bottom), new Vector2(bounds.Right, bounds.Top));
            var distance = reach + margin;
            if (Vector2.DistanceSquared(closest, centre) < distance * distance)
                return false;
        }

        if (settings.RoadClearance <= 0)
            return true;

        var radius = reach + settings.RoadClearance + MathF.Sqrt(0.5f); // Include half a tile diagonal.
        return Clear(sites.RoadTiles) && Clear(sites.ShoulderTiles);

        bool Clear(HashSet<Vector2i> tiles)
        {
            foreach (var tile in tiles)
            {
                if (Vector2.DistanceSquared(centre, (Vector2) tile + new Vector2(0.5f)) <= radius * radius)
                    return false;
            }

            return true;
        }
    }

    private bool ClearDescent(WGPlanetNetworkComponent world, Vector2 centre, float reach)
    {
        var box = Box2.CenteredAround(centre, new Vector2(2f * reach));
        var found = new List<Entity<MapGridComponent>>();
        foreach (var layer in world.Layers)
        {
            _maps.FindGridsIntersecting(Transform(layer).MapID, box, ref found, includeMap: false);
            if (found.Count != 0)
                return false;
        }

        var transits = EntityQueryEnumerator<CEZTransitMapComponent>();
        while (transits.MoveNext(out var uid, out var transit))
        {
            if (transit.LowerMap is not { } lower || !world.Layers.Contains(lower))
                continue;
            _maps.FindGridsIntersecting(Transform(uid).MapID, box, ref found, includeMap: false);
            if (found.Count != 0)
                return false;
        }

        return true;
    }

    /// <summary>Cut the ship's supply once. Leave handheld cells and cargo alone.</summary>
    internal void DisableWreckPower(EntityUid grid)
    {
        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (TryComp<AmeControllerComponent>(child, out var ame))
            {
                _wreckAme.SetInjecting(child, false, controller: ame);
                // The controller restores MaxSupply at the next manual start.
                if (TryComp<PowerSupplierComponent>(child, out var outlet))
                    outlet.MaxSupply = 0f;
            }
            else if (TryComp<PowerSupplierComponent>(child, out var supplier))
            {
                if (TryComp<FuelGeneratorComponent>(child, out var generator))
                {
                    _wreckGenerators.SetFuelGeneratorOn(child, false, generator);
                    Dirty(child, generator);
                }
                else
                    supplier.Enabled = false;
            }

            var networked = TryComp<PowerNetworkBatteryComponent>(child, out var storage);
            if (storage != null)
                storage.NetworkBattery.CurrentStorage = 0f;

            if ((networked || HasComp<ApcPowerReceiverBatteryComponent>(child))
                && TryComp<BatteryComponent>(child, out var battery))
                _wreckBatteries.SetCharge(child, 0f, battery);

            if (TryComp<ThrusterComponent>(child, out var thruster) && thruster.IsOn)
                _wreckThrusters.DisableThruster(child, thruster);
        }
    }

    /// <summary>Begin a real atmospheric fall with an intact ship. Only the normal impact code damages this hull.</summary>
    internal async Task<Vector2i?> TryDropWreckAsync(Entity<WGPlanetNetworkComponent> network, Func<bool> active)
    {
        var world = network.Comp;
        var ground = world.GroundMap;
        bool Ready() => active() && !TerminatingOrDeleted(network.Owner) && !TerminatingOrDeleted(ground)
                        && !TerminatingOrDeleted(world.OrbitMap) && world.GenerationState == WGPlanetGenerationState.Ready;

        if (!Ready() || !TryComp<WGPlanetPoiComponent>(ground, out var sites) || !sites.NetworkReady
            || sites.WreckTable is not { } id || !_proto.TryIndex(id, out var table) || table.Wrecks is not { } settings
            || !TryComp<WGPlanetBoundsComponent>(ground, out var bounds))
            return null;

        var pool = WreckPool(settings);
        if (pool.Count == 0)
            return null;

        var vessel = _random.Pick(pool);
        var staging = _maps.CreateMap(out var stagingId, runMapInit: false);
        EntityUid? transferred = null;
        try
        {
            if (await LoadGridAsync(stagingId, vessel.ShuttlePath) is not { } ship || !Ready())
                return null;

            // Complete any map-start generators away from the destination before exposing the grid to players.
            await InitializeTransferredAsync(ship.Owner, initialized: true, paused: false);
            if (!Ready() || TerminatingOrDeleted(ship) || !TryComp<MapGridComponent>(ground, out var grid)
                || !TryComp<BiomeComponent>(ground, out var biome))
                return null;

            var hull = ship.Comp.LocalAABB;
            if (hull.IsEmpty() || !TryWreckSpot((ground, biome), grid, bounds.Centre, bounds.Radius, table,
                    hull.Size.Length() / 2f, out var spot, settings.EdgeMargin, sweepRing: false, sites: sites, falling: world))
                return null;

            transferred = ship.Owner;
            if (!LaunchWreck(ship, world.OrbitMap, spot))
                return null;

            transferred = null;
            Log.Info($"Unpowered {vessel.ID} descending on {ToPrettyString(ground)} at {spot.Floored()}.");
            return spot.Floored();
        }
        finally
        {
            if (transferred is { } rejected && !TerminatingOrDeleted(rejected))
                QueueDel(rejected);
            if (!TerminatingOrDeleted(staging))
                QueueDel(staging);
        }
    }

    internal bool LaunchWreck(Entity<MapGridComponent> ship, EntityUid orbit, Vector2 spot)
    {
        DisableWreckPower(ship.Owner);
        RemComp<ShuttleDeedComponent>(ship);
        RemComp<BecomesStationComponent>(ship);
        RemComp<CEZMappingAnchorGridComponent>(ship);
        ship.Comp.CanSplit = true;
        var angle = _random.NextAngle();
        var position = spot - angle.RotateVec(ship.Comp.LocalAABB.Center);
        _transform.SetCoordinates(ship.Owner, new EntityCoordinates(orbit, position));
        _transform.SetLocalRotation(ship.Owner, angle);
        _physics.SetBodyType(ship.Owner, BodyType.Dynamic);
        _physics.SetAngularVelocity(ship.Owner, 0f);

        if (!_wreckEntry.TryDropFromOrbit(ship.Owner, out _))
            return false;

        // Lift-lost normally starts a sideways glide. Keep this unpiloted hull above its cleared landing site.
        _physics.SetLinearVelocity(ship.Owner, Vector2.Zero);
        if (TryComp<WGLiftLostComponent>(ship, out var lost))
            lost.Glide = Vector2.Zero;
        return true;
    }
    // LuaM-end

    /// <summary>Tears the hull open where it hit, lets the world creep over the deck and grow on it.</summary>
    private bool WreckHull(Entity<MapGridComponent> ship, WGWreckThemePrototype theme, float breach) // LuaM
    {
        ship.Comp.CanSplit = false;
        var tiles = _maps.GetAllTiles(ship.Owner, ship.Comp).Select(t => t.GridIndices).ToHashSet();
        if (tiles.Count == 0)
            return false; // LuaM

        // The breach: a ragged bite out of the hull's edge.
        var edge = tiles.Where(t => !tiles.Contains(t + Vector2i.Up) || !tiles.Contains(t + Vector2i.Down)
                                     || !tiles.Contains(t + Vector2i.Left) || !tiles.Contains(t + Vector2i.Right)).ToList();
        var hull = ship.Comp.LocalAABB;
        var bite = MathF.Max(2f, breach * MathF.Min(hull.Width, hull.Height));
        var impact = (Vector2) _random.Pick(edge) + new Vector2(0.5f);
        var torn = tiles.Where(t =>
        {
            var distance = Vector2.Distance((Vector2) t + new Vector2(0.5f), impact);
            return distance <= bite || distance <= bite + 1.5f && _random.Prob(0.5f);
        }).ToHashSet();

        if (torn.Count == tiles.Count) // LuaM
            return false;

        var children = new List<EntityUid>();
        var enumerator = Transform(ship.Owner).ChildEnumerator;
        while (enumerator.MoveNext(out var child))
            children.Add(child);
        foreach (var child in children)
        {
            if (torn.Contains(Transform(child).LocalPosition.Floored()) || HasComp<ShuttleConsoleComponent>(child))
                Del(child);
        }
        _maps.SetTiles(ship.Owner, ship.Comp, torn.Select(t => (t, Tile.Empty)).ToList());
        tiles.ExceptWith(torn);

        var occupied = SolidTiles(ship);

        if (theme.FloorTile is { } floorId && _tiles.TryGetDefinition(floorId, out var floor))
        {
            var open = tiles.Where(t => !occupied.Contains(t)).ToList();
            var creep = open.Where(_ => _random.Prob(theme.FloorChance)).Select(t => (t, new Tile(floor.TileId))).ToList();
            // However the rolls fall, the world has got in somewhere.
            if (creep.Count == 0 && (open.Count > 0 ? open : tiles.ToList()) is { Count: > 0 } any)
                creep.Add((_random.Pick(any), new Tile(floor.TileId)));
            _maps.SetTiles(ship.Owner, ship.Comp, creep);
        }

        if (theme.Overgrowth.Count > 0)
        {
            foreach (var tile in tiles)
            {
                if (occupied.Contains(tile) || !_random.Prob(theme.OvergrowthChance))
                    continue;
                Spawn(_random.Pick(theme.Overgrowth), new EntityCoordinates(ship.Owner, (Vector2) tile + new Vector2(0.5f)));
            }
        }

        return true; // LuaM
    }

    /// <summary>A wreck is ground now: it doesn't fly, fall, belong to anyone or count as a vessel, and it has gravity and a roof.</summary>
    private void SettleWreck(Entity<MapGridComponent> ship)
    {
        RemComp<ShuttleComponent>(ship);
        RemComp<ShuttleDeedComponent>(ship);
        RemComp<BecomesStationComponent>(ship);
        EnsureComp<CEZMappingAnchorGridComponent>(ship);
        EnsureComp<WGPlanetCityGridComponent>(ship);
        _physics.SetBodyType(ship, BodyType.Static);

        var gravity = EnsureComp<GravityComponent>(ship);
        gravity.Enabled = true;
        gravity.Inherent = true;
        Dirty(ship, gravity);

        EnsureComp<RoofComponent>(ship);
        foreach (var tile in _maps.GetAllTiles(ship.Owner, ship.Comp))
            _roof.SetRoof((ship.Owner, ship.Comp, null), tile.GridIndices, true);
    }

    /// <summary>
    /// Deck under walls and solid machines, every tile a big one such as a ship gun covers; cables and pipes under the
    /// deck don't count.
    /// </summary>
    internal HashSet<Vector2i> SolidTiles(Entity<MapGridComponent> ship)
    {
        // Slightly inside a fixture's edge, so a wall's box doesn't claim the tiles beside it.
        const float inset = 0.05f;
        var solid = new HashSet<Vector2i>();
        var enumerator = Transform(ship.Owner).ChildEnumerator;
        while (enumerator.MoveNext(out var child))
        {
            var xform = Transform(child);
            if (!xform.Anchored || !TryComp(child, out FixturesComponent? fixtures))
                continue;

            var pose = new Robust.Shared.Physics.Transform(xform.LocalPosition, xform.LocalRotation);
            foreach (var fixture in fixtures.Fixtures.Values)
            {
                if (!fixture.Hard || (fixture.CollisionLayer & (int) CollisionGroup.MidImpassable) == 0)
                    continue;

                solid.Add(xform.LocalPosition.Floored());
                var box = fixture.Shape.ComputeAABB(pose, 0);
                for (var x = (int) MathF.Floor(box.Left + inset); x <= (int) MathF.Floor(box.Right - inset); x++)
                for (var y = (int) MathF.Floor(box.Bottom + inset); y <= (int) MathF.Floor(box.Top - inset); y++)
                    solid.Add(new Vector2i(x, y));
            }
        }
        return solid;
    }

    /// <summary>The wildlife that moved in, what's left in the hold and what's left of the crew.</summary>
    internal async Task SpawnWreckFaunaAsync(Entity<MapGridComponent> ship, WGWreckThemePrototype theme)
    {
        if (theme.Fauna == null && theme.Loot == null && theme.Crew == null) // LuaM
            return;
        var solid = SolidTiles(ship);
        var open = _maps.GetAllTiles(ship.Owner, ship.Comp).Select(t => t.GridIndices).Where(t => !solid.Contains(t)).ToList();
        if (open.Count == 0)
            return;

        // LuaM-start: a wreck can have cargo or crew even when the world has no fauna table.
        if (theme.Fauna is { } fauna)
        {
            var count = _random.Next(theme.MinFauna, theme.MaxFauna + 1);
            for (var i = 0; i < count; i++)
            {
                foreach (var id in _entityTables.GetSpawns(fauna)) // LuaM: IRobustRandom overload
                {
                    await _preload.Breathe();
                    if (TerminatingOrDeleted(ship))
                        return;
                    Spawn(id, new EntityCoordinates(ship.Owner, (Vector2) _random.Pick(open) + new Vector2(0.5f)));
                }
            }
        }
        // LuaM-end

        if (theme.Loot is { } loot && _random.Prob(theme.LootChance))
        {
            foreach (var id in _entityTables.GetSpawns(loot)) // LuaM: IRobustRandom overload
                Spawn(id, new EntityCoordinates(ship.Owner, (Vector2) _random.Pick(open) + new Vector2(0.5f)));
        }

        if (theme.Crew is not { } crew)
            return;
        var survivors = _random.Next(theme.MinCrew, theme.MaxCrew + 1);
        for (var i = 0; i < survivors; i++)
        {
            foreach (var id in _entityTables.GetSpawns(crew)) // LuaM: IRobustRandom overload
            {
                await _preload.Breathe();
                if (TerminatingOrDeleted(ship))
                    return;
                Spawn(id, new EntityCoordinates(ship.Owner, (Vector2) _random.Pick(open) + new Vector2(0.5f)));
            }
        }
    }
}
