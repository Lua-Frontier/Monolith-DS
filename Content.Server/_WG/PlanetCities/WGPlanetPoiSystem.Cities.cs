using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._CE.ZLevels.Core.Components;
using Content.Server._WG.Caverns;
using Content.Server._WG.PlanetCities;
using Content.Server._WG.PlanetMap; // SCM
using Content.Server._WG.Planets;
using Content.Server.Station.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.PlanetMap; // SCM
using Content.Shared.Maps;
using Content.Shared.Mining.Components; // SCM
using Content.Shared._WG.PlanetPois;
using Content.Shared.Damage.Components;
using Content.Shared.Light.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Station;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Utility;

namespace Content.Server._WG.PlanetPois;

/// <summary>Stamps fixed multi-level cities onto a world ahead of its other sites, and makes their stations.</summary>
public sealed partial class WGPlanetPoiSystem
{
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;

    /// <summary>What a level's map entity keeps when it is loaded as a plain grid; the rest is the map's own.</summary>
    private static readonly HashSet<string> CityGridComponents = new() { "MetaData", "Transform", "MapGrid", "Broadphase", "DecalGrid", "Roof" };

    /// <summary>One level of a city, loaded on its own staging map.</summary>
    /// <param name="Deferred">The bare entities left out of the load, spawned straight onto the world once the rest is merged.</param>
    /// <param name="Paved">Tiles of an entrance road, where nothing solid of <paramref name="Deferred"/> may stand.</param>
    private sealed record CityLevel(int Depth, ResPath Path, EntityUid Staging, Entity<MapGridComponent> Grid, List<DeferredSpawn> Deferred, HashSet<Vector2i> Paved);

    // SCM-start
    /// <summary>A city with its spot on the world held: its station, its entry for placement and roads, and its footprint.</summary>
    private sealed record CityPlan(WGFixedCityPrototype City, StationConfig Config, WGPlanetPoiEntry Entry, Box2i Footprint,
        Vector2i Origin, Box2i Reservation, List<Vector2i> Approaches, List<WGFixedCityEntrance> Entrances);
    // SCM-end

    /// <summary>Resumes on a later tick, so a city is built a level at a time rather than in one long tick.</summary>
    private Task NextTick() => _preload.NextTick();

    /// <summary>
    /// Places every fixed city of this world. Each one's spot is held at once, before the preload's other claims such
    /// as cavern mouths, by pinning its whole footprint; the levels are then built a tick at a time and the footprint
    /// tiles the city doesn't use are let go. A city that finds no room is left out.
    /// </summary>
    private async Task PlaceCitiesAsync(
        EntityUid ground,
        MapGridComponent grid,
        BiomeComponent biome,
        WGPlanetNetworkComponent network,
        EntityUid orbit,
        Vector2 centre,
        float radius,
        WGPlanetPoiTablePrototype table,
        WGPlanetPoiComponent record,
        List<Box2i> reserved,
        List<Box2i> approaches,
        HashSet<Vector2i> initialPins,
        HashSet<EntityUid> created,
        List<uint> createdDecals,
        HashSet<Vector2i> changed,
        Task claimed)
    {
        if (!_cfg.GetCVar(PlanetCVars.FixedCities))
            return;

        var plans = new List<CityPlan>();
        foreach (var city in _proto.EnumeratePrototypes<WGFixedCityPrototype>().OrderBy(city => city.ID))
        {
            if (city.Surface == network.Surface && ReserveCity(city, ground, biome, centre, radius, table, reserved, approaches) is { } plan)
                plans.Add(plan);
        }

        // The footprints are held; what a city leaves of its footprint is let go only once the claims round it are in.
        await claimed;
        foreach (var plan in plans)
        {
            var levels = new List<CityLevel>();
            var built = new HashSet<Vector2i>();
            try
            {
                if (await StageCityAsync(plan, network, levels) && !TerminatingOrDeleted(ground))
                {
                    built = await BuildCityAsync(plan, levels, ground, grid, network, orbit, centre, radius,
                        table, record, initialPins, created, createdDecals, changed);
                    // SCM-start: a target layer vanished after the merge started.
                    if (built.Count == 0 && !TerminatingOrDeleted(ground))
                        throw new InvalidOperationException($"Failed to finish the floors of {plan.City.ID}.");
                    // SCM-end
                }
            }
            finally
            {
                foreach (var level in levels)
                {
                    if (!TerminatingOrDeleted(level.Staging))
                        QueueDel(level.Staging);
                }

                // The biome grows its own terrain on the footprint tiles the city left empty.
                if (!TerminatingOrDeleted(ground))
                    _biome.WgUnpinTiles((ground, biome), Tiles(plan.Reservation).Concat(plan.Approaches).Where(tile => !built.Contains(tile) && !initialPins.Contains(tile)));
            }

            if (built.Count == 0)
                reserved.Remove(PlacementBounds(plan.Reservation, plan.Entry, table.Roads));
            else if (table.Roads is { } roads && plan.Entry.Connection != WGPlanetPoiConnection.Isolated)
            {
                // The approach pins are let go above, so the sites placed after the city must keep off its entrances.
                foreach (var socket in plan.Entry.Sockets)
                    approaches.Add(ApproachBounds(plan.Origin + socket.Offset, socket.Direction, roads));
            }
        }
    }

    /// <summary>Finds the city a spot and pins its whole footprint, so nothing else claims it while it loads.</summary>
    private CityPlan? ReserveCity(
        WGFixedCityPrototype city,
        EntityUid ground,
        BiomeComponent biome,
        Vector2 centre,
        float radius,
        WGPlanetPoiTablePrototype table,
        List<Box2i> reserved,
        List<Box2i> entranceBoxes)
    {
        var gameMap = _proto.Index<GameMapPrototype>(city.GameMap);
        if (!gameMap.Stations.TryGetValue(city.Station, out var config))
        {
            Log.Error($"{city.ID}: game map {city.GameMap} has no station {city.Station}.");
            return null;
        }

        var footprint = city.Footprint;
        var sockets = new List<WGPlanetPoiSocket>();
        var entrances = new List<WGFixedCityEntrance>(); // SCM
        foreach (var entrance in city.Entrances)
        {
            if (!Contains(footprint, entrance.Start))
            {
                Log.Error($"{city.ID}: the entrance at {entrance.Start} is outside the city's footprint.");
                continue;
            }

            var direction = Direction(entrance.Direction);
            var edge = entrance.Start;
            while (Contains(footprint, edge + direction))
            {
                edge += direction;
            }

            sockets.Add(new WGPlanetPoiSocket { Offset = edge, Direction = entrance.Direction });
            entrances.Add(entrance); // SCM
        }

        var entry = new WGPlanetPoiEntry
        {
            MapPath = gameMap.MapPath.ToString(),
            Footprint = footprint,
            Name = city.Name,
            Expeditions = false,
            Sockets = sockets,
            Connection = sockets.Count switch
            {
                0 => WGPlanetPoiConnection.Isolated,
                1 => WGPlanetPoiConnection.Roadside,
                _ => WGPlanetPoiConnection.Through,
            },
        };

        // SCM-start: keep the full road clearance around the city even when only one approach fits.
        var placed = TryOrigin((ground, biome), centre, radius, table, entry, footprint, reserved, entranceBoxes, out var origin);
        if (!placed && table.Roads != null && sockets.Count > 1)
        {
            for (var i = 0; i < sockets.Count; i++)
            {
                entry.Sockets = new List<WGPlanetPoiSocket> { sockets[i] };
                if (!TryOrigin((ground, biome), centre, radius, table, entry, footprint, reserved, entranceBoxes, out origin))
                    continue;

                entrances = new List<WGFixedCityEntrance> { entrances[i] };
                placed = true;
                Log.Warning($"{city.ID} fits only with a single approach at {sockets[i].Offset}.");
                break;
            }
        }

        if (!placed)
        {
            Log.Warning($"No room for {city.ID} on {ToPrettyString(ground)}; the city is left out.");
            return null;
        }
        // SCM-end

        var reservation = Translate(footprint, origin);
        reserved.Add(PlacementBounds(reservation, entry, table.Roads));
        // The road out of each entrance is held too, so a cavern mouth can't open across it before the roads are laid.
        var approaches = new List<Vector2i>();
        if (table.Roads is { } roads)
        {
            var clearance = roads.Width / 2 + roads.ShoulderWidth + 1;
            foreach (var socket in entry.Sockets) // SCM
            {
                var direction = Direction(socket.Direction);
                for (var step = 1; step <= clearance * 2 + 1; step++)
                for (var side = -clearance; side <= clearance; side++)
                {
                    var tile = origin + socket.Offset + direction * step + new Vector2i(-direction.Y, direction.X) * side;
                    if (!Contains(reservation, tile))
                        approaches.Add(tile);
                }
            }
        }

        _biome.WgPinTiles((ground, biome), Tiles(reservation).Concat(approaches).ToList());
        return new CityPlan(city, config, entry, footprint, origin, reservation, approaches, entrances); // SCM
    }

    /// <summary>Loads every level the world has a layer for, swaps and clears what the city asks and cuts its entrances.</summary>
    private async Task<bool> StageCityAsync(CityPlan plan, WGPlanetNetworkComponent network, List<CityLevel> levels)
    {
        var city = plan.City;
        var gameMap = _proto.Index<GameMapPrototype>(city.GameMap);
        var paths = new List<(int Depth, ResPath Path)>();
        plan.Config.StationComponentOverrides.TryGetComponent<CEStationZLevelsComponent>(_factory, out var zLevels);
        var below = zLevels?.MapsBelow ?? new List<ResPath>();
        for (var i = 0; i < below.Count; i++)
        {
            paths.Add((i - below.Count, below[i]));
        }

        paths.Add((0, gameMap.MapPath));
        var above = zLevels?.MapsAbove ?? new List<ResPath>();
        for (var i = 0; i < above.Count; i++)
        {
            paths.Add((i + 1, above[i]));
        }

        var airLayers = _proto.Index(network.Surface).AirLayers;
        foreach (var (depth, path) in paths)
        {
            if (depth > airLayers || -depth > network.LowerLayers.Count)
            {
                Log.Warning($"{city.ID}: {ToPrettyString(network.GroundMap)} has no layer at depth {depth}, so {path} is left out.");
                continue;
            }

            // Under the street, a layer with terrain of its own grows the rock itself.
            var strip = depth < 0 && HasComp<BiomeComponent>(network.LowerLayers[-depth - 1]) ? city.Terrain : null;
            if (await LoadCityLevelAsync(depth, path, strip) is not { } level)
            {
                throw new InvalidOperationException($"{city.ID}: cannot load {path} at depth {depth}."); // SCM
            }

            levels.Add(level);
            await NextTick();
            await PrepareCityLevelAsync(city, level, plan.Footprint);
            await NextTick();
            if (TerminatingOrDeleted(network.GroundMap))
                return false;
        }

        if (levels.FirstOrDefault(level => level.Depth == 0) is not { } groundLevel)
            return false;

        foreach (var entrance in plan.Entrances) // SCM
        {
            CutEntrance(groundLevel.Grid, plan.Footprint, entrance, groundLevel.Paved);
        }

        return true;
    }

    private static IEnumerable<Vector2i> Tiles(Box2i box)
    {
        for (var x = box.Left; x < box.Right; x++)
        for (var y = box.Bottom; y < box.Top; y++)
        {
            yield return new Vector2i(x, y);
        }
    }

    /// <summary>
    /// Loads a level's map file onto a staging map as an ordinary grid, without map-initialising it. Entities of the
    /// <paramref name="strip"/> prototypes are left out, and so are the tiles they stood on.
    /// </summary>
    private async Task<CityLevel?> LoadCityLevelAsync(int depth, ResPath path, HashSet<EntProtoId>? strip)
    {
        if (await ReadMapAsync(path) is not { } data)
            return null;

        var stripped = new List<Vector2i>();
        if (strip is { Count: > 0 } && data.TryGet<SequenceDataNode>("entities", out var groups))
        {
            for (var i = groups.Count - 1; i >= 0; i--)
            {
                var group = (MappingDataNode) groups[i];
                if (!group.TryGet<ValueDataNode>("proto", out var proto) || !strip.Contains(proto.Value))
                    continue;

                foreach (var entity in group.Get<SequenceDataNode>("entities"))
                {
                    foreach (var component in ((MappingDataNode) entity).Get<SequenceDataNode>("components"))
                    {
                        var node = (MappingDataNode) component;
                        if (node.Get<ValueDataNode>("type").Value == "Transform" && node.TryGet<ValueDataNode>("pos", out var pos))
                        {
                            var xy = pos.Value.Split(',');
                            stripped.Add(new Vector2(Parse.Float(xy[0]), Parse.Float(xy[1])).Floored());
                        }
                    }
                }

                groups.RemoveAt(i);
            }
        }

        // A level is saved as a planet map whose map entity is the grid; the loader can't merge that onto another map.
        if (data.TryGet<MappingDataNode>("meta", out var meta) && data.TryGet<SequenceDataNode>("maps", out var maps) && maps.Count > 0)
        {
            var mapUid = ((ValueDataNode) maps[0]).Value;
            meta.Remove("category");
            meta.Add("category", new ValueDataNode(nameof(FileCategory.Grid)));
            data.Remove("maps");
            data.Add("maps", new SequenceDataNode());
            data.Remove("orphans");
            data.Add("orphans", new SequenceDataNode(mapUid));
            foreach (var group in data.Get<SequenceDataNode>("entities"))
            {
                foreach (var entity in ((MappingDataNode) group).Get<SequenceDataNode>("entities"))
                {
                    var node = (MappingDataNode) entity;
                    if (node.Get<ValueDataNode>("uid").Value != mapUid || !node.TryGet<SequenceDataNode>("components", out var components))
                        continue;

                    var kept = new SequenceDataNode();
                    foreach (var component in components)
                    {
                        if (CityGridComponents.Contains(((MappingDataNode) component).Get<ValueDataNode>("type").Value))
                            kept.Add(component);
                    }

                    node.Remove("components");
                    node.Add("components", kept);
                }
            }
        }

        // A level's buildings stand apart from each other; loaded as a grid that may split, all but one would be lost.
        KeepWhole(data);
        // The bare walls, rock, cables and water are spawned after the load, within the budget, not in one tick with it.
        var deferred = (data.TryGet<SequenceDataNode>("orphans", out var roots) && roots.Count == 1
                || data.TryGet("grids", out roots) && roots.Count == 1)
            ? await Task.Run(() => TakePlainEntities(data, ((ValueDataNode) roots[0]).Value))
            : new List<DeferredSpawn>();
        var staging = _maps.CreateMap(out var stagingId, runMapInit: false);
        // SCM-start: the caller only owns the staging map after this level has been returned.
        try
        {
            var options = new MapLoadOptions { MergeMap = stagingId, ExpectedCategory = FileCategory.Grid };
            LoadResult? result;
            using (_preload.Time($"loading city level {path}, {deferred.Count} spawned after"))
            {
                if (!_loader.TryLoadGeneric(data, path.ToString(), out result, options) || result.Grids.Count != 1)
                    throw new InvalidOperationException($"Expected one grid in city level {path} at depth {depth}.");
            }

            var grid = result.Grids.Single();
            if (stripped.Count > 0)
                _maps.SetTiles(grid.Owner, grid.Comp, stripped.Select(tile => (tile, Tile.Empty)).ToList());

            return new CityLevel(depth, path, staging, grid, deferred, new HashSet<Vector2i>());
        }
        catch
        {
            QueueDel(staging);
            throw;
        }
        // SCM-end
    }

    // SCM-start: a swapped-in ground tile takes a variant from its position, or a whole lawn repeats one picture
    private byte SCMSwapVariant(int tileId, Vector2i indices)
    {
        var variants = _tiles[tileId] is ContentTileDefinition def ? def.Variants : (byte) 1;
        if (variants <= 1)
            return 0;

        var hash = unchecked((uint) (indices.X * 73856093 ^ indices.Y * 19349663));
        return (byte) (hash % variants);
    }
    // SCM-end

    /// <summary>Swaps or removes the prototypes the city lists, drops anything standing off the tiles and strips godmode.</summary>
    private async Task PrepareCityLevelAsync(WGFixedCityPrototype city, CityLevel level, Box2i footprint)
    {
        var grid = level.Grid;
        if (city.ReplaceTiles.Count > 0)
        {
            var swaps = city.ReplaceTiles.ToDictionary(pair => (int) _tiles[pair.Key].TileId, pair => (int) _tiles[pair.Value].TileId);
            var swapped = new List<(Vector2i, Tile)>();
            var all = _maps.GetAllTiles(grid.Owner, grid.Comp);
            while (all.MoveNext(out var tileRef))
            {
                if (swaps.TryGetValue(tileRef.Value.Tile.TypeId, out var swap))
                    swapped.Add((tileRef.Value.GridIndices, new Tile(swap, variant: SCMSwapVariant(swap, tileRef.Value.GridIndices)))); // SCM
            }

            _maps.SetTiles(grid.Owner, grid.Comp, swapped);
        }

        var outside = LevelTiles(grid).Where(tile => !Contains(footprint, tile)).ToList();
        if (outside.Count > 0)
        {
            Log.Warning($"{city.ID}: {level.Path} has {outside.Count} tiles outside the city's footprint; they are left out.");
            _maps.SetTiles(grid.Owner, grid.Comp, outside.Select(tile => (tile, Tile.Empty)).ToList());
        }

        for (var i = level.Deferred.Count - 1; i >= 0; i--)
        {
            var spawn = level.Deferred[i];
            var tile = spawn.Position.Floored();
            if (!Contains(footprint, tile) || _maps.GetTileRef(grid.Owner, grid.Comp, tile).Tile.IsEmpty)
            {
                level.Deferred.RemoveAt(i);
                continue;
            }

            if (city.Replace.TryGetValue(spawn.Proto, out var swap))
            {
                if (swap is { } replacement)
                    level.Deferred[i] = spawn with { Proto = replacement };
                else
                    level.Deferred.RemoveAt(i);
            }
        }

        var children = new List<EntityUid>();
        var enumerator = Transform(grid).ChildEnumerator;
        while (enumerator.MoveNext(out var child))
        {
            children.Add(child);
        }

        foreach (var child in children)
        {
            // The level is paused on its staging map, so it can wait a tick between pieces.
            await _preload.Breathe();
            if (TerminatingOrDeleted(child))
                continue;
            var xform = Transform(child);
            if (_maps.GetTileRef(grid.Owner, grid.Comp, xform.Coordinates).Tile.IsEmpty)
            {
                Del(child);
                continue;
            }

            if (MetaData(child).EntityPrototype?.ID is { } id && city.Replace.TryGetValue(id, out var replacement))
            {
                if (replacement is { } swap)
                {
                    var spawned = Spawn(swap, xform.Coordinates);
                    _transform.SetLocalRotation(spawned, xform.LocalRotation);
                }
                Del(child);
                continue;
            }

            if (city.StripGodmode)
                RemComp<GodmodeComponent>(child);
        }
    }

    /// <summary>Paves a straight road from the start tile to the footprint's edge, clearing what blocks it.</summary>
    internal void CutEntrance(Entity<MapGridComponent> grid, Box2i footprint, WGFixedCityEntrance entrance, HashSet<Vector2i> paved) // SCM
    {
        if (!Contains(footprint, entrance.Start) || entrance.Width < 1 || entrance.Width % 2 == 0)
        {
            Log.Error($"Entrance at {entrance.Start} is outside its city or has an even width.");
            return;
        }

        var direction = Direction(entrance.Direction);
        var side = new Vector2i(-direction.Y, direction.X);
        var tile = new Tile(_tiles[entrance.Tile].TileId);
        var cells = new List<(Vector2i, Tile)>();
        var blockers = new List<EntityUid>();
        var position = entrance.Start;
        for (; Contains(footprint, position); position += direction)
        {
            for (var offset = -entrance.Width / 2; offset <= entrance.Width / 2; offset++)
            {
                var cell = position + side * offset;
                cells.Add((cell, tile));
                paved.Add(cell);
            }
        }

        // SCM-start: trees and rocks can be static without anchors. On the staging grid, check their origins directly.
        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (paved.Contains(Transform(child).LocalPosition.Floored()) && BlocksVehicle(child))
                blockers.Add(child);
        }
        // SCM-end

        foreach (var blocker in blockers)
        {
            Del(blocker);
        }

        _maps.SetTiles(grid.Owner, grid.Comp, cells);
    }

    /// <summary>Stacks the staged levels onto the world's layers, registers the site and makes the station.</summary>
    private async Task<HashSet<Vector2i>> BuildCityAsync(
        CityPlan plan,
        List<CityLevel> levels,
        EntityUid ground,
        MapGridComponent grid,
        WGPlanetNetworkComponent network,
        EntityUid orbit,
        Vector2 centre,
        float radius,
        WGPlanetPoiTablePrototype table,
        WGPlanetPoiComponent record,
        HashSet<Vector2i> initialPins,
        HashSet<EntityUid> created,
        List<uint> createdDecals,
        HashSet<Vector2i> changed)
    {
        var (city, config, entry, footprint, origin, reservation, _, _) = plan; // SCM
        var siteTiles = new HashSet<Vector2i>();
        // SCM-start
        var streetTypes = city.Entrances.Select(entrance => (int) _tiles[entrance.Tile].TileId).ToHashSet();
        if (table.Roads is { } roads)
            streetTypes.Add(_tiles[roads.Tile].TileId);
        var streets = new List<Vector2i>();
        // SCM-end
        // A floor is under cover wherever any level above it has a tile: the separate grids of the upper levels don't
        // roof what is below them the way a planet's own layers do.
        var tilesByDepth = levels.ToDictionary(level => level.Depth, level => SCMOpaqueLevelTiles(level.Grid)); // SCM
        var floors = new List<CityFloor>();
        foreach (var level in levels.OrderBy(level => level.Depth))
        {
            if (TerminatingOrDeleted(ground))
                return new HashSet<Vector2i>();

            // SCM-start: collect the street surface during the existing scan, after tile swaps and entrance cuts.
            var tiles = new HashSet<Vector2i>();
            foreach (var tile in _maps.GetAllTiles(level.Grid.Owner, level.Grid.Comp))
            {
                var position = tile.GridIndices + origin;
                tiles.Add(position);
                if (level.Depth == 0 && streetTypes.Contains(tile.Tile.TypeId))
                    streets.Add(position);
            }
            // SCM-end
            var roofs = LevelRoofs(level.Grid);
            foreach (var (depth, higher) in tilesByDepth)
            {
                if (depth > level.Depth)
                    roofs.UnionWith(higher);
            }

            roofs = roofs.Select(tile => tile + origin).ToHashSet();
            EntityUid target;
            if (level.Depth == 0)
            {
                target = ground;
                siteTiles = tiles;
                changed.UnionWith(tiles);
            }
            else
            {
                var layer = level.Depth > 0 ? network.Layers[level.Depth] : network.LowerLayers[-level.Depth - 1];
                target = HasComp<MapGridComponent>(layer) ? layer : SCMMakeFloorLayer(city, layer); // SCM
            }

            var targetGrid = Comp<MapGridComponent>(target);
            if (target == ground || TryComp<BiomeComponent>(target, out _))
            {
                using (_preload.Time($"clearing {tiles.Count} tiles of {ToPrettyString(target)} for {city.ID}"))
                    ClearForCity(target, targetGrid, tiles);
            }

            await _preload.Breathe();
            await MergeSiteAsync(target, targetGrid, level.Grid, origin, footprint, created, createdDecals);
            if (TerminatingOrDeleted(ground) || TerminatingOrDeleted(target))
                return new HashSet<Vector2i>();
            await SpawnCityDeferredAsync(city, level, target, origin, created);
            if (TerminatingOrDeleted(ground) || TerminatingOrDeleted(target))
                return new HashSet<Vector2i>();
            EnsureComp<RoofComponent>(target);
            await SetRoofsAsync((target, targetGrid, null), tiles, roofs);
            if (HasComp<WGPlanetCityGridComponent>(target)) // SCM: the floor's tiles are built, its rooms take the layer's air
                _terrainAtmos.SCMAddToFloorLayer(target);

            floors.Add(new CityFloor(level.Depth, (target, targetGrid), tiles, tiles.Where(roofs.Contains).ToHashSet(),
                level.Paved.Select(tile => tile + origin).ToHashSet()));
            if (TryComp<BiomeComponent>(target, out var targetBiome))
            {
                using (_preload.Time($"pinning {tiles.Count} tiles of {ToPrettyString(target)}"))
                    _biome.WgPinTiles((target, targetBiome), tiles);
            }

            await NextTick();
        }

        if (TerminatingOrDeleted(ground))
            return new HashSet<Vector2i>();

        var stairwells = OpenStairwells(ground, grid, floors, out var scmOpenings); // SCM
        // SCM-start: include authored single-storey roofs before the lighting pass replaces them.
        List<WGPlanetMapBuildingBlock> buildings;
        using (_preload.Time($"mapping {city.ID}'s buildings"))
            buildings = ScannerBuildings(floors, streetTypes, streets);
        // SCM-end
        _scmCityRoofs.RecalculateCity(floors.Select(floor => (floor.Depth, floor.Grid.Owner, floor.Tiles, floor.Indoor))); // SCM
        var site = new WGPlanetPoiSite
        {
            MapPath = entry.MapPath,
            Name = city.Name,
            Origin = origin,
            Bounds = reservation,
            TileCount = siteTiles.Count,
            StreetBlocks = WGPlanetMapGeometry.StreetBlocks(streets), // SCM
            Buildings = buildings, // SCM
            Connection = entry.Connection,
            Expeditions = false,
            Difficulty = table.Difficulty,
            Shafts = stairwells,
            City = true,
            Priority = true,
        };

        if (table.Roads != null && entry.Connection != WGPlanetPoiConnection.Isolated)
            ResolveSiteRoads(ground, grid, entry, site, siteTiles, table.Roads, initialPins, centre, radius - 1, table.CentreClear); // SCM

        var middle = new Vector2i((reservation.Left + reservation.Right) / 2, (reservation.Bottom + reservation.Top) / 2);
        site.Signal = SpawnSignal(ground, orbit, middle, entry, table);
        created.Add(site.Signal);
        record.Sites.Add(site);

        // The game map's station, without the z-level loader: its levels are already on the world's layers.
        var overrides = new ComponentRegistry();
        var zLevels = _factory.GetComponentName<CEStationZLevelsComponent>();
        var scmJobs = _factory.GetComponentName<Content.Server.Station.Components.StationJobsComponent>(); // SCM
        foreach (var (name, component) in config.StationComponentOverrides)
        {
            if (name != zLevels && name != scmJobs) // SCM: no spawn jobs on planets yet, the lobby hides a station without them
                overrides.Add(name, component);
        }

        var stationConfig = new StationConfig
        {
            StationPrototype = config.StationPrototype,
            StationComponentOverrides = overrides,
            gridComponents = config.gridComponents,
        };
        // SCM-start: only the authored tiles of each floor belong to the city.
        using (_preload.Time($"making {city.ID}'s station"))
        {
            var station = _station.InitializeNewStation(stationConfig, null);
            created.Add(station);
            EnsureComp<WGPlanetCitiesComponent>(ground).Stations.Add(station);
            foreach (var floor in floors)
            {
                if (floor.Tiles.Count != 0)
                    _station.AddCityFloor(station, floor.Grid.Owner, BoundsOf(floor.Tiles), floor.Tiles);
            }
        }
        // SCM-end
        await NextTick();
        if (TerminatingOrDeleted(ground))
            return new HashSet<Vector2i>();
        await SpawnCityResidentsAsync(city, floors, created);
        await NextTick();
        if (TerminatingOrDeleted(ground))
            return new HashSet<Vector2i>();
        await RollCityFateAsync(city, floors, created);
        Log.Info($"Built {city.ID} on {ToPrettyString(ground)} at {origin}, {levels.Count} levels.");
        return siteTiles.Union(stairwells).Union(scmOpenings).ToHashSet(); // SCM
    }

    // SCM-start
    private List<WGPlanetMapBuildingBlock> ScannerBuildings(List<CityFloor> floors, HashSet<int> streetTypes, List<Vector2i> streets)
    {
        // Work downwards. A plateau hides passages below it but does not add height to a house on top.
        var buried = new HashSet<Vector2i>();
        var heights = new Dictionary<Vector2i, int>();
        foreach (var floor in floors.OrderByDescending(floor => floor.Depth))
        {
            if (floor.Depth < 0)
                break;

            var walls = new HashSet<Vector2i>();
            var rooms = new HashSet<Vector2i>();
            foreach (var index in floor.Tiles)
            {
                if (buried.Contains(index) || !_maps.TryGetTile(floor.Grid.Comp, index, out var tile))
                    continue;

                if (streetTypes.Contains(tile.TypeId))
                {
                    buried.Add(index);
                    continue;
                }

                foreach (var entity in _maps.GetAnchoredEntities(floor.Grid.Owner, floor.Grid.Comp, index))
                {
                    if (!_scmCityRoofs.IsSupport(entity))
                        continue;

                    // Mineable rock has the Wall tag too, even where it stands on concrete.
                    if (HasComp<MiningScannerViewableComponent>(entity))
                        buried.Add(index);
                    else
                        walls.Add(index);
                    break;
                }

                // A window can stand on grass. Keep the facade but mask whatever is under the soil.
                if (_tiles[tile.TypeId] is ContentTileDefinition { IsSubFloor: true, Indestructible: true })
                    buried.Add(index);
                else if (floor.Indoor.Contains(index) && !walls.Contains(index) && !buried.Contains(index))
                    rooms.Add(index);
            }

            WGPlanetMapGeometry.AddStorey(heights, rooms, walls);
        }

        // Keep the road continuous under glazed walkways without cutting rooms before enclosure checks.
        foreach (var street in streets)
            heights.Remove(street);
        return WGPlanetMapGeometry.BuildingBlocks(heights);
    }
    // SCM-end

    /// <summary>
    /// Keeps open the street's holes over stairs on the level below: pinned empty, or the biome would grow its ground
    /// over them once their chunk loads and close the way down. A cavern under them fits them out as stairwells.
    /// </summary>
    // SCM: openings are the street's enclosed holes over the level below's floor, such as the pits in front of the metro's
    // stairs (SCMEnclosedStreetHoles); only those over stairs are stairwells, the rest stay open without the cavern
    // fitting them out.
    private HashSet<Vector2i> OpenStairwells(EntityUid ground, MapGridComponent grid, List<CityFloor> floors, out HashSet<Vector2i> openings)
    {
        var stairwells = new HashSet<Vector2i>();
        openings = new HashSet<Vector2i>(); // SCM
        if (floors.FirstOrDefault(floor => floor.Depth == 0) is not { } street
            || floors.FirstOrDefault(floor => floor.Depth == -1) is not { } under)
            return stairwells;

        openings.UnionWith(SCMEnclosedStreetHoles(street.Tiles, under.Tiles)); // SCM

        foreach (var tile in under.Tiles)
        {
            if (street.Tiles.Contains(tile))
                continue;

            var anchored = _maps.GetAnchoredEntities(under.Grid.Owner, under.Grid.Comp, tile);
            while (anchored.MoveNext(out var uid))
            {
                if (!HasComp<CEZLevelHighGroundComponent>(uid))
                    continue;

                stairwells.Add(tile);
                break;
            }
        }

        openings.UnionWith(stairwells); // SCM
        if (openings.Count == 0) // SCM
            return stairwells;

        // SCM-start
        ClearForCity(ground, grid, openings);
        _maps.SetTiles(ground, grid, openings.Select(tile => (tile, Tile.Empty)).ToList());
        if (TryComp<BiomeComponent>(ground, out var biome))
            _biome.WgPinTiles((ground, biome), openings);
        // SCM-end

        // Holes that were never ground raise no tile change, so the cavern hears of them here.
        if (TryComp<WGCavernGroundComponent>(ground, out var cavern))
            cavern.Opened.UnionWith(stairwells);

        return stairwells;
    }

    [Dependency] private Content.Server._SCM.Planets.SCMCityRoofSystem _scmCityRoofs = default!; // SCM

    // SCM-start
    /// <summary>Largest street hole, in tiles, still taken for a pit; anything bigger is open ground beside the street.</summary>
    private const int SCMMaxStreetHole = 256;

    private static readonly Vector2i[] SCMSides = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

    /// <summary>
    /// The level below's tiles under holes in the street: gaps ringed by street tiles on every side, such as the pits in
    /// front of the metro's stairs. Ground beside the city, or a bay cut into its edge, reaches past the street and is
    /// no hole.
    /// </summary>
    private static HashSet<Vector2i> SCMEnclosedStreetHoles(HashSet<Vector2i> street, HashSet<Vector2i> under)
    {
        var holes = new HashSet<Vector2i>();
        if (street.Count == 0)
            return holes;

        var min = new Vector2i(int.MaxValue, int.MaxValue);
        var max = new Vector2i(int.MinValue, int.MinValue);
        foreach (var tile in street)
        {
            min = Vector2i.ComponentMin(min, tile);
            max = Vector2i.ComponentMax(max, tile);
        }

        var seen = new HashSet<Vector2i>();
        var group = new List<Vector2i>();
        var queue = new Queue<Vector2i>();
        foreach (var start in under)
        {
            if (street.Contains(start) || !seen.Add(start))
                continue;

            group.Clear();
            queue.Clear();
            queue.Enqueue(start);
            var enclosed = true;
            while (queue.TryDequeue(out var cell))
            {
                if (cell.X <= min.X || cell.Y <= min.Y || cell.X >= max.X || cell.Y >= max.Y
                    || group.Count >= SCMMaxStreetHole)
                {
                    enclosed = false;
                    break;
                }

                group.Add(cell);
                foreach (var side in SCMSides)
                {
                    var next = cell + side;
                    if (!street.Contains(next) && seen.Add(next))
                        queue.Enqueue(next);
                }
            }

            if (!enclosed)
                continue;

            foreach (var cell in group)
            {
                if (under.Contains(cell))
                    holes.Add(cell);
            }
        }

        return holes;
    }
    // SCM-end

    // SCM-start
    /// <summary>
    /// Makes a layer with no ground of its own the floor's ground: the layer's map becomes its grid, as the street is the
    /// ground layer's. A hull settles on it, hits its walls and carries its crew the way it does on the ground; a separate
    /// grid laid over the layer overlapped every hull resting on it instead.
    /// </summary>
    private EntityUid SCMMakeFloorLayer(WGFixedCityPrototype city, EntityUid layer)
    {
        var grid = EnsureComp<MapGridComponent>(layer);
        grid.CanSplit = false;
        var marker = EnsureComp<WGPlanetCityGridComponent>(layer);
        if (string.IsNullOrEmpty(marker.City.Id))
            marker.City = city.ID;
        return layer;
    }
    // SCM-end

    /// <summary>
    /// Spawns a level's bare walls, rock, cables and water where the merged level now stands, within the generation
    /// budget: a few hundred a tick instead of all twenty thousand in the load. Nothing solid goes on an entrance road.
    /// </summary>
    private async Task SpawnCityDeferredAsync(WGFixedCityPrototype city, CityLevel level, EntityUid target, Vector2i origin, HashSet<EntityUid> created)
    {
        foreach (var (proto, position, rotation) in level.Deferred)
        {
            await _preload.Breathe();
            if (TerminatingOrDeleted(target))
                return;

            var spawned = Spawn(proto, new EntityCoordinates(target, position + origin));
            if (rotation != Angle.Zero)
                _transform.SetLocalRotation(spawned, rotation);
            if (level.Paved.Contains(position.Floored()) && BlocksVehicle(spawned)) // SCM
            {
                Del(spawned);
                continue;
            }

            if (city.StripGodmode)
                RemComp<GodmodeComponent>(spawned);
            created.Add(spawned);
        }

        level.Deferred.Clear();
    }

    /// <summary>Clears anything already standing where a level's tiles go on a layer with terrain of its own.</summary>
    private void ClearForCity(EntityUid target, MapGridComponent grid, HashSet<Vector2i> tiles)
    {
        var doomed = new List<EntityUid>();
        foreach (var tile in tiles)
        {
            var anchored = _maps.GetAnchoredEntities(target, grid, tile);
            while (anchored.MoveNext(out var uid))
            {
                doomed.Add(uid.Value);
            }
        }

        foreach (var uid in doomed)
        {
            QueueDel(uid);
        }
    }

    private HashSet<Vector2i> LevelTiles(Entity<MapGridComponent> grid)
    {
        var tiles = new HashSet<Vector2i>();
        var enumerator = _maps.GetAllTiles(grid.Owner, grid.Comp);
        while (enumerator.MoveNext(out var tile))
        {
            tiles.Add(tile.Value.GridIndices);
        }

        return tiles;
    }

    private HashSet<Vector2i> LevelRoofs(Entity<MapGridComponent> grid)
    {
        var roofs = new HashSet<Vector2i>();
        if (!TryComp<RoofComponent>(grid.Owner, out var roof))
            return roofs;

        foreach (var tile in LevelTiles(grid))
        {
            if (_roof.IsRooved((grid.Owner, grid.Comp, roof), tile))
                roofs.Add(tile);
        }

        return roofs;
    }

    // SCM-start
    private HashSet<Vector2i> SCMOpaqueLevelTiles(Entity<MapGridComponent> grid)
    {
        var result = new HashSet<Vector2i>();
        foreach (var tile in _maps.GetAllTiles(grid.Owner, grid.Comp))
        {
            if (_tiles[tile.Tile.TypeId] is ContentTileDefinition { Transparent: false, MapAtmosphere: false })
                result.Add(tile.GridIndices);
        }

        return result;
    }
    // SCM-end
}
