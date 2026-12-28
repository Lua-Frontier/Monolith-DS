using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Content.Server._NF.Salvage; // Frontier: job complete event
using Content.Server.Atmos;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Robust.Shared.CPUJob.JobQueues;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Parallax;
using Content.Server.Procedural;
using Content.Server.Salvage.Expeditions;
using Content.Server.Salvage.Expeditions.Structure;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Systems;
using Content.Shared.Atmos;
using Content.Shared.Construction.EntitySystems;
using Content.Shared.Dataset;
using Content.Shared.Gravity;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Physics;
using Content.Shared.Procedural;
using Content.Shared.Procedural.Loot;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Salvage.Expeditions.Modifiers;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Content.Shared.Storage;
using Content.Server.Weather;
using Content.Shared.Weather;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Robust.Shared.GameObjects;
using Content.Shared._Crescent.SpaceBiomes;
using Content.Server._SCM.Salvage; // SCM
using Content.Shared._SCM.Rng; // SCM
using Content.Server._CE.ZLevels.Core; // SCM
using Content.Server._Mono.Cleanup; // SCM
using Content.Shared.Doors.Components; // SCM
using Content.Shared.Procedural.PostGeneration; // SCM
// SCM-start
using Content.Server._WG.PlanetPois;
using Content.Shared._SCM.Salvage;
using Content.Shared._WG.Planets;
// SCM-end

namespace Content.Server.Salvage;

public sealed class SpawnSalvageMissionJob : Job<bool>
{
    private static readonly ProtoId<LocalizedDatasetPrototype> NamesBorerId = "NamesBorer";

    private readonly IEntityManager _entManager;
    private readonly IGameTiming _timing;
    private readonly IPrototypeManager _prototypeManager;
    private readonly AnchorableSystem _anchorable;
    private readonly BiomeSystem _biome;
    private readonly WeatherSystem _weather;
    private readonly DungeonSystem _dungeon;
    private readonly MetaDataSystem _metaData;
    private readonly ShuttleSystem _shuttle;
    private readonly StationSystem _stationSystem;
    private readonly SalvageSystem _salvage;
    private readonly SharedMapSystem _map;
    private readonly EntityUid _shuttleUid; // SCM
    private readonly SalvageMission _mission; // SCM
    private readonly bool _twoLevels; // SCM

    public readonly EntityUid Station;
    public readonly EntityUid? CoordinatesDisk;
    private readonly SalvageMissionParams _missionParams;

    // Frontier: Used for saving state between async job
#pragma warning disable IDE1006 // suppressing _ prefix complaints to reduce merge conflict area
    private EntityUid mapUid = EntityUid.Invalid;
#pragma warning restore IDE1006
    // End Frontier

    // Mono
    private const float MassConstant = 50f; // Arbitrary, at this value massMultiplier = 0.65
    private const float MassMultiplierMin = 0.5f;
    private const float MassMultiplierMax = 5f;
    private const float StartupTime = 5.5f;
    private const float HyperSpaceTime = 50f;

    // SCM-start
    public SpawnSalvageMissionJob(
        double maxTime,
        IEntityManager entManager,
        IGameTiming timing,
        SharedMapSystem mapManager,
        IPrototypeManager protoManager,
        AnchorableSystem anchorable,
        BiomeSystem biome,
        WeatherSystem weather,
        DungeonSystem dungeon,
        ShuttleSystem shuttle,
        StationSystem stationSystem,
        MetaDataSystem metaData,
        SalvageSystem salvage,
        EntityUid station,
        EntityUid shuttleUid,
        EntityUid? coordinatesDisk,
        SalvageMissionParams missionParams,
        SalvageMission mission,
        bool zLevels,
        CancellationToken cancellation = default) : base(maxTime, cancellation)
    {
        _entManager = entManager;
        _timing = timing;
        _map = mapManager;
        _prototypeManager = protoManager;
        _anchorable = anchorable;
        _biome = biome;
        _weather = weather;
        _dungeon = dungeon;
        _shuttle = shuttle;
        _stationSystem = stationSystem;
        _metaData = metaData;
        _salvage = salvage;
        _shuttleUid = shuttleUid;
        _mission = mission;
        _twoLevels = zLevels && mission.Mission != SalvageMissionType.Mining;
        Station = station;
        CoordinatesDisk = coordinatesDisk;
        _missionParams = missionParams;
    }

    protected override async Task<bool> Process()
    {
        var success = false;
        try
        {
            success = await InternalProcess();
        }
        catch (OperationCanceledException)
        {
            // The station or the round ended during generation.
        }
        catch (Exception e)
        {
            Logger.GetSawmill("salvage").Error($"Expedition {_missionParams.Seed} failed: {e}");
        }
        finally
        {
            if (!success && _entManager.EntityExists(mapUid))
                _salvage.DiscardExpedition(mapUid);

            if (!Cancellation.IsCancellationRequested && _entManager.EntityExists(Station))
                _entManager.EventBus.RaiseLocalEvent(Station, new ExpeditionSpawnCompleteEvent(Station, success, _missionParams.Index));
        }

        return success;
    }

    private bool CanDepart()
    {
        return !Cancellation.IsCancellationRequested &&
               _entManager.TryGetComponent<SalvageExpeditionDataComponent>(Station, out var data) &&
               data.ActiveMission == _missionParams.Index &&
               _entManager.TryGetComponent<StationDataComponent>(Station, out var station) &&
               _stationSystem.GetLargestGrid((Station, station)) == _shuttleUid &&
               _entManager.HasComponent<ShuttleComponent>(_shuttleUid) &&
               !_entManager.IsQueuedForDeletion(_shuttleUid) &&
               !_entManager.HasComponent<FTLComponent>(_shuttleUid) &&
               !_shuttle.WgRefusesFtlDeparture(_shuttleUid);
    }

    private async Task<bool> InternalProcess()
    {
        if (!CanDepart())
            return false;

        var mission = _mission;
        var config = _missionParams.MissionType;
        // SCM-end
        mapUid = _map.CreateMap(out var mapId, runMapInit: false); // Frontier: remove "var"
        var grid = _entManager.EnsureComponent<MapGridComponent>(mapUid);
        var random = new Random(_missionParams.Seed);
        var destComp = _entManager.AddComponent<FTLDestinationComponent>(mapUid);
        destComp.BeaconsOnly = true;
        destComp.RequireCoordinateDisk = true;
        destComp.Enabled = true;
        // SCM-start
        var name = _salvage.GetFTLName(_prototypeManager.Index<LocalizedDatasetPrototype>(NamesBorerId), _missionParams.Seed);
        _metaData.SetEntityName(mapUid, name);
        // SCM-end
        _entManager.AddComponent<FTLBeaconComponent>(mapUid);

        // Saving the mission mapUid to a CD is made optional, in case one is somehow made in a process without a CD entity
        if (CoordinatesDisk.HasValue)
        {
            var cd = _entManager.EnsureComponent<ShuttleDestinationCoordinatesComponent>(CoordinatesDisk.Value);
            cd.Destination = mapUid;
            _entManager.Dirty(CoordinatesDisk.Value, cd);
        }

        // SCM-start
        var missionBiome = _prototypeManager.Index<SalvageBiomeModPrototype>(mission.Biome);
        if (missionBiome.BiomePrototype != null)
        {
            var biome = _entManager.AddComponent<BiomeComponent>(mapUid);
            _biome.SetTemplate(mapUid, biome, _prototypeManager.Index<BiomeTemplatePrototype>(missionBiome.BiomePrototype));
            _biome.SetSeed(mapUid, biome, mission.Seed);
            _entManager.Dirty(mapUid, biome);
        }

        // Register each map with its owner before any initialization or asynchronous generation.
        var expedition = _entManager.AddComponent<SalvageExpeditionComponent>(mapUid);
        expedition.Shuttle = _shuttleUid;
        expedition.Generating = _twoLevels;
        expedition.MissionParams = _missionParams;
        expedition.Difficulty = _missionParams.Difficulty;
        expedition.Rewards = mission.Rewards.ConvertAll(r => new EntProtoId(r));

        var air = _prototypeManager.Index<SalvageAirMod>(mission.Air);
        SetEnvironment(mapUid, air);
        if (!air.Space && missionBiome.BiomePrototype != null)
        {
            var weather = _entManager.EnsureComponent<WeatherComponent>(mapUid);
            var mod = _prototypeManager.Index<SalvageWeatherMod>(mission.Weather);
            _weather.SetWeather(mapId, _prototypeManager.Index<WeatherPrototype>(mod.WeatherPrototype), null);
            _entManager.Dirty(mapUid, weather);
        }

        if (_twoLevels)
        {
            await SuspendIfOutOfTime();
            if (!Ready(expedition, false))
                return false;

            var lower = _map.CreateMap(out _, runMapInit: false);
            expedition.Basement = lower;
            _entManager.AddComponent<SalvageExpeditionBasementComponent>(lower).Surface = mapUid;
            _metaData.SetEntityName(lower, $"{name} (-1)");
            _entManager.EnsureComponent<MapGridComponent>(lower).CanSplit = false;
            grid.CanSplit = false;
            SetEnvironment(lower, air);

            var sky = _map.CreateMap(out _, runMapInit: false);
            expedition.Airspace = sky;
            _entManager.AddComponent<SalvageExpeditionAirspaceComponent>(sky).Surface = mapUid;
            _metaData.SetEntityName(sky, $"{name} (+1)");
            SetEnvironment(sky, air);

            var levels = _entManager.System<CEZLevelsSystem>();
            var network = levels.CreateMapNetwork();
            expedition.Network = network.Owner;
            if (!levels.TryAddMapsIntoNetwork(network, new() { [mapUid] = 0, [lower] = -1, [sky] = 1 }))
                return false;

            levels.InitializeZNetwork(network);
            _map.SetPaused(lower, true);
            _map.SetPaused(sky, true);
        }
        else
        {
            _map.InitializeMap(mapId);
        }

        _map.SetPaused(mapId, true);
        expedition.EndTime = _timing.CurTime + mission.Duration;

        var rotation = _dungeon.GetDungeonRotation(_missionParams.Seed);
        var offset = Vector2.Zero;
        var dungeonBox = new Box2();
        if (config == SalvageMissionType.Mining)
        {
            SetupMining(mission, mapUid);
        }
        else
        {
            offset = rotation.RotateVec(new Vector2(0f, 8f + 12f * SeededRandom.NextFloat(random)));
            var dungeonMod = _prototypeManager.Index<SalvageDungeonModPrototype>(mission.Dungeon);
            var dungeonConfig = _prototypeManager.Index(dungeonMod.Proto);
            if (_twoLevels)
            {
                await WaitAsyncTask(_entManager.System<WGPlanetPoiSystem>().WarmAtlasesAsync(dungeonConfig, Cancellation));
                if (!Ready(expedition))
                    return false;
            }

            var floors = new List<ExpeditionFloor>(_twoLevels ? 2 : 1);
            foreach (var uid in new EntityUid?[] { mapUid, expedition.Basement })
            {
                if (uid is not { } floorUid)
                    continue;

                var floorGrid = _entManager.GetComponent<MapGridComponent>(floorUid);
                int? depth = _twoLevels ? floorUid == mapUid ? 0 : -1 : null;
                var dungeons = await WaitAsyncTask(_dungeon.GenerateDungeonAsync(dungeonConfig, dungeonConfig.ID,
                    floorUid, floorGrid, (Vector2i) offset, _missionParams.Seed,
                    cancellation: Cancellation, expedition: true, expeditionDepth: depth));
                if (!Ready(expedition))
                    return false;

                if (dungeons.Count != 1 || dungeons[0].Rooms.Count != (_twoLevels ? 9 : 18) ||
                    depth == 0 && dungeons[0].ExternalEntrances.Count != 2)
                {
                    Logger.GetSawmill("salvage").Warning($"Incomplete layout for {mission.Dungeon} seed {mission.Seed} depth {depth}");
                    return false;
                }

                if (_twoLevels)
                    floorGrid.CanSplit = false;
                floors.Add(new ExpeditionFloor((floorUid, floorGrid), dungeons[0]));
            }

            var surface = floors[0].Dungeon;
            await SuspendIfOutOfTime();
            if (!Ready(expedition))
                return false;

            if (expedition.Basement is { } basement)
            {
                var landings = surface.StairLandings;
                if (landings.Count != 2 || !landings.SequenceEqual(floors[1].Dungeon.StairLandings) ||
                    !_entManager.System<ExpeditionStairsSystem>().Install(mapUid, basement, landings))
                {
                    Logger.GetSawmill("salvage").Warning($"Invalid stair landings for {mission.Dungeon} seed {mission.Seed}");
                    return false;
                }
            }

            expedition.DungeonLocation = offset;
            dungeonBox = new Box2(offset, offset);
            foreach (var tile in surface.AllTiles)
                dungeonBox = dungeonBox.ExtendToContain(tile);

            if (_twoLevels)
            {
                // Include the far edges of the last row and column, on both floors.
                foreach (var tile in floors[1].Dungeon.AllTiles)
                    dungeonBox = dungeonBox.ExtendToContain(tile);
                dungeonBox = new Box2(dungeonBox.BottomLeft, dungeonBox.TopRight + Vector2.One);
            }

            var mine = dungeonConfig.Layers.Any(layer => layer is WormCorridorDunGen);
            if (!await SetupObjectives(mission, floors, random, mine) || !Ready(expedition))
            {
                Logger.GetSawmill("salvage").Warning($"No accessible objectives for {mission.Dungeon} seed {mission.Seed}");
                return false;
            }
        }

        _entManager.System<ExpeditionHudSystem>().Setup(mapUid);
        foreach (var loot in _prototypeManager.EnumeratePrototypes<SalvageLootPrototype>())
        {
            if (loot.Guaranteed)
                SpawnDungeonLoot(missionBiome, loot, mapUid);
        }

        if (!Ready(expedition) || !_entManager.TryGetComponent<MapGridComponent>(_shuttleUid, out var shuttleGrid))
            return false;

        // Centre the shuttle outside the dungeon on the original approach vector.
        var shuttleBox = shuttleGrid.LocalAABB;
        var direction = rotation.RotateVec(Vector2.UnitY);
        var clearance = direction * (dungeonBox.Size + shuttleBox.Size) / 2f;
        var coords = (dungeonBox.Center - clearance - offset - shuttleBox.Center).Rounded();
        if (expedition.Airspace is { } airspace)
        {
            var reach = MathF.Max(ExpeditionFlightZoneComponent.Radius, shuttleBox.Size.Length() * 0.5f);
            var middle = dungeonBox.Center - direction * (dungeonBox.Size * 0.5f + new Vector2(reach + offset.Length()));
            coords = (middle - shuttleBox.Center).Rounded();
            var center = coords + shuttleBox.Center;
            SetFlightLayer(mapUid, center);
            SetFlightLayer(airspace, center);
        }

        var shuttle = _entManager.GetComponent<ShuttleComponent>(_shuttleUid);
        MassAdjustFTLExpedStartup(_shuttleUid, out var massStartupTime);
        expedition.Station = Station;
        expedition.Generating = false;
        return _shuttle.FTLToCoordinates(_shuttleUid, shuttle, new EntityCoordinates(mapUid, coords),
            0f, massStartupTime, HyperSpaceTime);
    }

    private bool Ready(SalvageExpeditionComponent expedition, bool requireNetwork = true)
    {
        return CanDepart() && !expedition.Closing && !expedition.Aborted && _entManager.EntityExists(mapUid) &&
               !_entManager.IsQueuedForDeletion(mapUid) && (!_twoLevels || !requireNetwork ||
               expedition.Airspace is { } sky && _entManager.EntityExists(sky) && !_entManager.IsQueuedForDeletion(sky) &&
               expedition.Basement is { } lower && _entManager.EntityExists(lower) &&
               !_entManager.IsQueuedForDeletion(lower) && expedition.Network is { } network &&
               _entManager.EntityExists(network) && !_entManager.IsQueuedForDeletion(network));
    }

    private void SetFlightLayer(EntityUid map, Vector2 center)
    {
        var layer = _entManager.EnsureComponent<WGPlanetLayerComponent>(map);
        _entManager.Dirty(map, layer);
        var zone = _entManager.EnsureComponent<ExpeditionFlightZoneComponent>(map);
        zone.Center = center;
        _entManager.Dirty(map, zone);
    }

    private void SetEnvironment(EntityUid map, SalvageAirMod air)
    {
        _entManager.EnsureComponent<CleanupImmuneComponent>(map);
        var gravity = _entManager.EnsureComponent<GravityComponent>(map);
        gravity.Enabled = true;
        if (_twoLevels)
            gravity.Inherent = true;
        _entManager.Dirty(map, gravity);

        var moles = new float[Atmospherics.AdjustedNumberOfGases];
        air.Gases.CopyTo(moles, 0);
        var atmosphere = _entManager.EnsureComponent<MapAtmosphereComponent>(map);
        var atmos = _entManager.System<AtmosphereSystem>();
        atmos.SetMapSpace(map, air.Space, atmosphere);
        atmos.SetMapGasMixture(map, new GasMixture(moles, _mission.Temperature), atmosphere);

        if (_mission.Color is { } color)
        {
            var lighting = _entManager.EnsureComponent<MapLightComponent>(map);
            lighting.AmbientLightColor = color;
            _entManager.Dirty(map, lighting);
        }
    }
    // SCM-end

    private void MassAdjustFTLExpedStartup(EntityUid? shuttleUid, out float massStartupTime)
    {
        var massMultiplier = 1f;
        if (_entManager.TryGetComponent(shuttleUid, out PhysicsComponent? shuttlePhysics))
        {
            var mass = shuttlePhysics.Mass;
            massMultiplier = float.Log(float.Sqrt(mass / MassConstant + float.E));
            massMultiplier = float.Clamp(massMultiplier, MassMultiplierMin, MassMultiplierMax);
        }
        massStartupTime = StartupTime * massMultiplier;
    }

    private void SpawnDungeonLoot(SalvageBiomeModPrototype biomeMod, SalvageLootPrototype loot, EntityUid gridUid) // SCM
    {
        for (var i = 0; i < loot.LootRules.Count; i++)
        {
            var rule = loot.LootRules[i];

            switch (rule)
            {
                case BiomeMarkerLoot biomeLoot:
                    {
                        if (_entManager.TryGetComponent<BiomeComponent>(gridUid, out var biome) &&
                            biomeLoot.Prototype.TryGetValue(biomeMod.ID, out var mod))
                        {
                            _biome.AddMarkerLayer(gridUid, biome, mod);
                        }
                    }
                    break;
                case BiomeTemplateLoot biomeLoot:
                    {
                        if (_entManager.TryGetComponent<BiomeComponent>(gridUid, out var biome))
                        {
                            _biome.AddTemplate(gridUid, biome, "Loot", _prototypeManager.Index<BiomeTemplatePrototype>(biomeLoot.Prototype), i);
                        }
                    }
                    break;
            }
        }
    }

    #region Mission Specific

    private void SetupMining( // SCM
        SalvageMission mission,
        EntityUid gridUid)
    {
        var faction = _prototypeManager.Index<SalvageFactionPrototype>(mission.Faction);

        if (_entManager.TryGetComponent<BiomeComponent>(gridUid, out var biome))
        {
            // TODO: Better
            for (var i = 0; i < _salvage.GetDifficulty(mission.Difficulty); i++)
            {
                _biome.AddMarkerLayer(gridUid, biome, faction.Configs["Mining"]);
            }
        }
    }

    // SCM-start
    private sealed class ExpeditionFloor(Entity<MapGridComponent> grid, Dungeon dungeon)
    {
        public readonly Entity<MapGridComponent> Grid = grid;
        public readonly Dungeon Dungeon = dungeon;
        public readonly HashSet<Vector2i> Reachable = new();
        public readonly HashSet<Vector2i> Paths = new();
        public readonly HashSet<Vector2i> Occupied = new();
    }

    private async Task<bool> SetupObjectives(SalvageMission mission, List<ExpeditionFloor> floors, Random random, bool mine)
    {
        var faction = _prototypeManager.Index<SalvageFactionPrototype>(mission.Faction);
        var elimination = mission.Mission == SalvageMissionType.Elimination;
        foreach (var floor in floors)
        {
            if (!await FindPaths(floor, mine, elimination))
                return false;
        }

        var candidates = new List<Vector2i>();
        if (!elimination)
            await SpawnMobsRandomRooms(mission, floors, faction, random);

        var count = elimination ? 1 : _salvage.GetStructureCount(mission.Difficulty);
        var firstFloor = _twoLevels ? random.Next(floors.Count) : 0;
        var rooms = floors[0].Dungeon.Rooms.Count;
        for (var i = 0; i < count; i++)
        {
            var first = random.Next(rooms);
            var placed = false;
            for (var attempt = 0; attempt < floors.Count * rooms && !placed; attempt++)
            {
                // Alternate floors. Try the other one if the preferred floor has no valid spawn.
                var floor = floors[(firstFloor + i + attempt / rooms) % floors.Count];
                var grid = floor.Grid;
                var room = floor.Dungeon.Rooms[(first + attempt) % rooms];
                candidates.Clear();
                candidates.AddRange(room.Tiles);
                if (candidates.Count == 0)
                    continue;

                if (!elimination)
                    SeededRandom.Shuffle(random, candidates);

                var start = elimination ? random.Next(candidates.Count) : candidates.Count - 1;
                for (var j = 0; j < candidates.Count; j++)
                {
                    var tile = candidates[(start + candidates.Count - j) % candidates.Count];
                    if (floor.Occupied.Contains(tile) || !floor.Reachable.Contains(tile) || floor.Paths.Contains(tile) ||
                        elimination && !HasClearance(tile, floor.Reachable) ||
                        !_anchorable.TileFree(grid, tile, (int) CollisionGroup.MachineLayer, (int) CollisionGroup.MachineMask))
                        continue;

                    var position = _map.GridTileToLocal(grid.Owner, grid.Comp, tile);
                    if (elimination)
                    {
                        var boss = SpawnNpc(faction.Configs["Megafauna"], position);
                        _entManager.EnsureComponent<SalvageEliminationExpeditionComponent>(mapUid).Megafauna.Add(boss);
                    }
                    else
                    {
                        var structure = _entManager.SpawnEntity(faction.Configs["DefenseStructure"], position);
                        _entManager.AddComponent<SalvageStructureComponent>(structure);
                        _entManager.EnsureComponent<SalvageStructureExpeditionComponent>(mapUid).Structures.Add(structure);
                    }

                    floor.Occupied.Add(tile);
                    placed = true;
                    break;
                }

                await SuspendIfOutOfTime();
            }

            if (!placed)
                return false;
        }

        if (elimination)
            await SpawnMobsRandomRooms(mission, floors, faction, random, 0.5f);

        return count > 0;
    }

    // Reserve room for large bosses and an approach from each side.
    private static bool HasClearance(Vector2i tile, HashSet<Vector2i> reachable)
    {
        for (var x = -1; x <= 1; x++)
        for (var y = -1; y <= 1; y++)
        {
            if (!reachable.Contains(tile + new Vector2i(x, y)))
                return false;
        }

        return true;
    }

    private async Task<bool> FindPaths(ExpeditionFloor floor, bool mine, bool elimination)
    {
        var dungeon = floor.Dungeon;
        var grid = floor.Grid;
        var capacity = dungeon.RoomTiles.Count + dungeon.CorridorTiles.Count +
                       dungeon.Entrances.Count + dungeon.ExternalEntrances.Count;
        var unvisited = new HashSet<Vector2i>(capacity);
        unvisited.UnionWith(dungeon.RoomTiles);
        unvisited.UnionWith(dungeon.CorridorTiles);
        unvisited.UnionWith(dungeon.Entrances);
        unvisited.UnionWith(dungeon.ExternalEntrances);
        unvisited.ExceptWith(dungeon.StairLandings);
        floor.Reachable.EnsureCapacity(unvisited.Count);
        if (!elimination)
            floor.Paths.EnsureCapacity(unvisited.Count);
        // A dead end in the search tree can still be the only tile inside a doorway.
        if (_twoLevels)
        {
            if (dungeon.ExpeditionFurniture != null)
                floor.Occupied.UnionWith(dungeon.ExpeditionFurniture);

            foreach (var door in dungeon.Entrances)
            {
                for (var i = 0; i < 4; i++)
                {
                    var inside = door + ((Direction) (2 * i)).ToIntVec();
                    if (dungeon.RoomTiles.Contains(inside))
                        floor.Paths.Add(inside);
                }
            }
        }

        var pending = new Queue<Vector2i>();
        var physics = _entManager.GetEntityQuery<PhysicsComponent>();
        var doors = _entManager.GetEntityQuery<DoorComponent>();

        bool Visit(Vector2i tile)
        {
            if (!unvisited.Remove(tile))
                return false;

            var entities = _map.GetAnchoredEntities(grid.Owner, grid.Comp, tile);
            while (entities.MoveNext(out var uid))
            {
                if (!physics.TryGetComponent(uid, out var body) || !body.Hard || !body.CanCollide ||
                    doors.TryGetComponent(uid, out var door) && door.State != DoorState.Welded)
                    continue;

                if ((body.CollisionLayer & (int) CollisionGroup.MobMask) != 0 ||
                    (body.CollisionMask & (int) CollisionGroup.MobLayer) != 0)
                    return false;
            }

            floor.Reachable.Add(tile);
            pending.Enqueue(tile);
            return true;
        }

        foreach (var entrance in dungeon.ExternalEntrances)
            Visit(entrance);

        // The ascent exits north of the opening. The foot of each flight is to its south.
        var surface = grid.Owner == mapUid;
        var step = new Vector2i(0, surface ? 1 : -1);
        if (_twoLevels && !surface)
            Visit(dungeon.StairLandings[0] + step);
        else if (!_twoLevels && mine && pending.Count == 0)
        {
            foreach (var tile in dungeon.CorridorTiles)
            {
                if (Visit(tile))
                    break;
            }
        }

        var processed = 0;
        while (pending.TryDequeue(out var current))
        {
            // Only build on leaves of the search tree. All paths to other targets stay open.
            for (var i = 0; i < 4; i++)
            {
                if (Visit(current + ((Direction) (i * 2)).ToIntVec()) && !elimination)
                    floor.Paths.Add(current);
            }

            if (++processed % 128 == 0)
                await SuspendIfOutOfTime();
        }

        foreach (var landing in dungeon.StairLandings)
        {
            if (!floor.Reachable.Contains(landing + step))
                return false;
        }

        return floor.Reachable.Overlaps(dungeon.RoomTiles);
    }

    private EntityUid SpawnNpc(string? prototype, EntityCoordinates position)
    {
        var uid = _entManager.CreateEntityUninitialized(prototype, position);
        _entManager.RemoveComponent<GhostTakeoverAvailableComponent>(uid);
        _entManager.RemoveComponent<GhostRoleComponent>(uid);
        _entManager.InitializeAndStartEntity(uid);
        return uid;
    }

    private async Task SpawnMobsRandomRooms(SalvageMission mission, List<ExpeditionFloor> floors,
        SalvageFactionPrototype faction, Random random, float scale = 1f)
    {
        if (faction.MobGroups.Count == 0)
            return;

        var groupSpawns = _salvage.GetSpawnCount(mission.Difficulty) * scale;
        var validSpawns = new List<Vector2i>();
        var firstFloor = _twoLevels ? random.Next(floors.Count) : 0;
        for (var i = 0; i < groupSpawns; i++)
        {
            // Keep the legacy random stream and uniform group selection.
            _ = SeededRandom.NextFloat(random);
            var group = faction.MobGroups[random.Next(faction.MobGroups.Count)];
            var startFloor = (firstFloor + i) % floors.Count;
            var rooms = floors[startFloor].Dungeon.Rooms;
            var startRoom = random.Next(rooms.Count);
            validSpawns.Clear();
            validSpawns.AddRange(rooms[startRoom].Tiles);
            SeededRandom.Shuffle(random, validSpawns);

            // Keep the original rolls. Only the overflow searches other rooms, on this floor first.
            var entries = EntitySpawnCollection.GetSpawns(group.Entries, random);
            var placed = 0;
            for (var attempt = 0; placed < entries.Count && attempt < floors.Count * rooms.Count; attempt++)
            {
                var floor = floors[(startFloor + attempt / rooms.Count) % floors.Count];
                var grid = floor.Grid;
                if (attempt > 0)
                {
                    await SuspendIfOutOfTime();
                    validSpawns.AddRange(floor.Dungeon.Rooms[(startRoom + attempt) % rooms.Count].Tiles);
                }

                while (placed < entries.Count && validSpawns.Count > 0)
                {
                    var tile = validSpawns[^1];
                    validSpawns.RemoveAt(validSpawns.Count - 1);
                    if (floor.Occupied.Contains(tile) || attempt > 0 && !floor.Reachable.Contains(tile) ||
                        !_anchorable.TileFree(grid, tile, (int) CollisionGroup.MachineLayer, (int) CollisionGroup.MachineLayer))
                        continue;

                    SpawnNpc(entries[placed++], _map.GridTileToLocal(grid.Owner, grid.Comp, tile));
                    floor.Occupied.Add(tile);
                }
            }

            if (placed < entries.Count)
                Logger.GetSawmill("salvage").Warning($"No room for {entries.Count - placed} NPCs in {mission.Dungeon} seed {mission.Seed}");

            await SuspendIfOutOfTime();
        }
    }
    // SCM-end

    #endregion
}
