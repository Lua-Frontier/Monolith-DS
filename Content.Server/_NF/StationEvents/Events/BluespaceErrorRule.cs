using System.Numerics;
using Content.Server.Cargo.Systems;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.StationEvents.Components;
using Content.Shared.GameTicking.Components;
using Robust.Shared.Random;
using Content.Server._NF.Salvage;
using Content.Server._NF.Bank;
using Content.Shared._NF.Bank.BUI;
using Content.Server.GameTicking;
using Content.Server.Procedural;
using Robust.Shared.Prototypes;
using Content.Shared.Salvage;
using Content.Server.Maps.NameGenerators;
using Content.Server.StationEvents.Events;
using Content.Server._NF.Station.Systems;
using Content.Server._NF.StationEvents.Components;
using Robust.Shared.EntitySerialization.Systems;
using Content.Server._Mono.StationEvents;
using Content.Server._Mono.GridClaimer;
using Content.Server._Mono.Store.Components;
using Content.Server._Mono.Store;
using Newtonsoft.Json;
using Robust.Server.Physics; // LuaM
// LuaM-start
using Content.Server._LuaM.Maps;
using Content.Server._LuaM.Shuttles;
using Content.Shared._LuaM.Shuttles;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.Shared.GameTicking;
using Robust.Shared.ContentPack;
using Robust.Shared.Map.Components;
using Robust.Shared.Profiling;
using Robust.Shared.Physics.Components;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Utility;
// LuaM-end

namespace Content.Server._NF.StationEvents.Events;

public sealed partial class BluespaceErrorRule : StationEventSystem<BluespaceErrorRuleComponent>
{
    NanotrasenNameGenerator _nameGenerator = new();
    [Dependency] private MapSystem _map = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private IPrototypeManager _protoManager = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private DungeonSystem _dungeon = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private MetaDataSystem _metadata = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private PricingSystem _pricing = default!;
    [Dependency] private LinkedLifecycleGridSystem _linkedLifecycleGrid = default!;
    [Dependency] private StationRenameWarpsSystems _renameWarps = default!;
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private SharedSalvageSystem _salvage = default!;
    [Dependency] private AutoExtendRuleSystem _autoExtend = default!;
    [Dependency] private CurrencyInjectionSystem _currencyInjection = default!;
    // LuaM-start
    [Dependency] private NoFlyZoneSystem _noFlyZones = default!;
    [Dependency] private ProfManager _prof = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private GradualMapDeletionSystem _gradualMapDeletion = default!;
    [Dependency] private StagedMapInitSystem _stagedMapInit = default!; // LuaM

    // -- Конец события растянут по тикам: оценка грида, его удаление, затем удаление карт
    private sealed class EndWork(EntityUid rule, BluespaceErrorRuleComponent component)
    {
        public readonly EntityUid Rule = rule;
        public readonly BluespaceErrorRuleComponent Component = component;
        public readonly Queue<EntityUid> Grids = new();
        public readonly HashSet<MapId> ClaimedMaps = new();
        public double? GridValue;
    }

    private readonly Queue<EndWork> _endWork = new();
    // LuaM-end

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GridSplitEvent>(OnGridSplit); // LuaM
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _endWork.Clear()); // LuaM
    }

    // LuaM-start: pieces broken off an event grid belong to the event, so they're deleted with it
    private void OnGridSplit(ref GridSplitEvent args)
    {
        var query = EntityQueryEnumerator<BluespaceErrorRuleComponent, GameRuleComponent>();
        while (query.MoveNext(out var uid, out var comp, out var rule))
        {
            if (!GameTicker.IsGameRuleActive(uid, rule) || !comp.GridsUid.Contains(args.Grid))
                continue;

            comp.GridsUid.AddRange(args.NewGrids);

            // the pieces of a claimable grid can be claimed too, or they'd be deleted with the event
            if (HasComp<ClaimableGridComponent>(args.Grid))
            {
                foreach (var grid in args.NewGrids)
                    EnsureComp<ClaimableGridComponent>(grid);
            }

            break; // a grid belongs to one event only
        }
    }
    // LuaM-end

    // LuaM: the grid value is also needed by the currency injection, not only by the reward accounts
    private bool NeedsAppraisal(EntityUid uid, BluespaceErrorRuleComponent component)
    {
        return component.RewardAccounts.Count > 0 || HasComp<CurrencyInjectionOnBluespaceErrorComponent>(uid);
    }

    protected override void Started(EntityUid uid, BluespaceErrorRuleComponent component, GameRuleComponent gameRule, GameRuleStartedEvent args)
    {
        base.Started(uid, component, gameRule, args);

        if (!_map.TryGetMap(GameTicker.DefaultMap, out var mapUid))
            return;

        // LuaM-start: one grid per tick in ActiveTick, the map file is parsed in the background
        component.SpawnCoords = new EntityCoordinates(mapUid.Value, Vector2.Zero);

        // Spawn on a dummy map and try to FTL if possible, otherwise dump it.
        _map.CreateMap(out var mapId);
        component.SpawnMap = mapId;
        component.PendingSpawns.Clear();

        foreach (var group in component.Groups.Values)
        {
            var count = _random.Next(group.MinCount, group.MaxCount + 1);

            for (var i = 0; i < count; i++)
            {
                var pending = new PendingBluespaceSpawn(group, i);
                if (group is BluespaceGridSpawnGroup gridGroup)
                {
                    if (PickGridPath(gridGroup, i) is not { } path)
                        continue;

                    pending.Path = path;
                    StartParsing(pending, path);
                }

                component.PendingSpawns.Enqueue(pending);
            }
        }

        if (component.PendingSpawns.Count == 0)
            FinishSpawning(component);
        // LuaM-end
    }

    // LuaM-start
    protected override void ActiveTick(EntityUid uid, BluespaceErrorRuleComponent component, GameRuleComponent gameRule, float frameTime)
    {
        base.ActiveTick(uid, component, gameRule, frameTime);

        if (!component.PendingSpawns.TryPeek(out var pending))
            return;

        if (pending.PreInitMap is { } preInitMap)
        {
            // -- MapInit большого грида разносится по тикам, прыжок к сектору — когда он закончен
            if (!pending.MapInitQueued && pending.Spawned is { } toInit && !TerminatingOrDeleted(toInit) && !TerminatingOrDeleted(preInitMap))
            {
                pending.MapInitQueued = true;
                _stagedMapInit.Queue(preInitMap);
            }

            if (_stagedMapInit.IsPending(preInitMap))
                return;

            FinishGridSpawn(pending, preInitMap);
            if (pending.Spawned is not { } warped || TerminatingOrDeleted(warped)
                || !NeedsAppraisal(uid, component) && !component.ExtendIfPopulated)
                component.PendingSpawns.Dequeue();
        }
        else if (pending.Spawned is { } loaded)
        {
            component.PendingSpawns.Dequeue();
            if (!TerminatingOrDeleted(loaded))
            {
                AppraiseStart(uid, component, loaded);
                if (component.ExtendIfPopulated)
                    _autoExtend.AutoExtend(uid, loaded);
            }
        }
        else
        {
            if (pending.Parsing)
                return;

            // LuaM-start
            // Publish on the main thread after the volatile read. Worker time is outside the tick budget.
            if (pending.ParseMicroseconds > 0)
            {
                _prof.WriteValue("Bluespace parse us", pending.ParseMicroseconds);
                pending.ParseMicroseconds = 0;
            }
            // LuaM-end

            if (component.SpawnMap is not { } mapId || !_mapSystem.MapExists(mapId))
            {
                FinishSpawning(component);
                return;
            }

            // LuaM-start
            // Prepare YAML on a separate tick. No ECS entities exist yet if the rule ends here.
            if (pending.Parsed is { } data && pending.Path is { } path)
            {
                pending.Parsed = null;
                using (_prof.Group("Bluespace prepare grid"))
                {
                    if (_loader.TryPrepareGrid(data, path.ToString(), out pending.Prepared))
                        return;
                }

                Log.Error($"Failed to prepare bluespace grid {path}");
                component.PendingSpawns.Dequeue();
                if (component.PendingSpawns.Count == 0)
                    FinishSpawning(component);
                return;
            }
            // LuaM-end

            if (SpawnFromGroup(uid, component, pending, out var spawned)
                && (pending.PreInitMap != null || NeedsAppraisal(uid, component) || component.ExtendIfPopulated))
                pending.Spawned = spawned;
            else
                component.PendingSpawns.Dequeue();
        }

        if (component.PendingSpawns.Count == 0)
            FinishSpawning(component);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_endWork.TryPeek(out var work))
            return;

        if (work.Grids.TryPeek(out var grid))
        {
            if (work.GridValue == null && NeedsAppraisal(work.Rule, work.Component))
            {
                work.GridValue = AppraiseForEnd(grid);
                return;
            }

            work.Grids.Dequeue();
            EndGrid(work.Rule, work.Component, grid, work.GridValue ?? 0);
            work.GridValue = null;
            return;
        }

        _endWork.Dequeue();
        DeleteMaps(work);
    }

    private void FinishGridSpawn(PendingBluespaceSpawn pending, EntityUid preInitMap)
    {
        pending.PreInitMap = null;

        if (pending.Spawned is { } grid && !TerminatingOrDeleted(grid) && !TerminatingOrDeleted(preInitMap))
        {
            using (_prof.Group("Bluespace init grid"))
            {
                if (!_mapSystem.IsInitialized(preInitMap))
                    _mapSystem.InitializeMap(preInitMap);
            }

            // LuaM-start: announce the actual arrival coordinates, never the temporary loading map.
            if (HasComp<ShuttleComponent>(grid) && TryPlaceEventGrid(grid, pending) &&
                TryComp<NoFlyZoneComponent>(grid, out var zone))
                _noFlyZones.ActivateVaultZone((grid, zone));
            // LuaM-end
        }

        // -- Если прыжок не удался, грид остаётся на этой карте и удаляется вместе с ней, как раньше со SpawnMap
        _gradualMapDeletion.QueueDelete(preInitMap);
    }

    // LuaM-start
    private const float OutpostClearance = 2500f;

    private List<Vector2> GetOutpostCenters(EntityUid map)
    {
        var centers = new List<Vector2>();
        var query = EntityQueryEnumerator<SectorLandmarkComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.MapUid != map)
                continue;

            // Match the center shown by the shuttle radar, including mobile outposts.
            var local = TryComp<PhysicsComponent>(uid, out var body) ? body.LocalCenter : Vector2.Zero;
            centers.Add(Vector2.Transform(local, _transform.GetWorldMatrix(xform)));
        }

        return centers;
    }

    private static bool IsClearOfOutposts(List<Vector2> centers, Vector2 position)
    {
        foreach (var center in centers)
        {
            if (Vector2.DistanceSquared(center, position) < OutpostClearance * OutpostClearance)
                return false;
        }

        return true;
    }

    private bool TryPickEventPosition(IBluespaceSpawnGroup group, List<Vector2> centers, ref EntityCoordinates target)
    {
        var min = group.MinimumDistance;
        var max = group.MaximumDistance;
        // Some salvage events normally spawn entirely within 2 km of the sector station.
        // Exhaust the configured annulus first, then search two wider rings.
        for (var ring = 0; ring < 3; ring++)
        {
            for (var i = 0; max > min && i < 32; i++)
            {
                var point = _random.NextVector2(min, max);
                if (!IsClearOfOutposts(centers, point))
                    continue;

                target = target.WithPosition(point);
                return true;
            }

            min = MathF.Max(max, OutpostClearance);
            max = min + OutpostClearance;
        }

        return false;
    }

    private bool TryPlaceEventGrid(EntityUid grid, PendingBluespaceSpawn pending)
    {
        var target = pending.SpawnCoords;
        // Map initialization can span multiple ticks. Recheck moving stations and the
        // actual destination after FTL collision avoidance, before publishing the grid.
        var centers = GetOutpostCenters(target.EntityId);
        var local = TryComp<PhysicsComponent>(grid, out var body) ? body.LocalCenter : Vector2.Zero;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (attempt > 0 && !TryPickEventPosition(pending.Group, centers, ref target))
                break;

            if (!_shuttle.TryGetFTLProximity(grid, target, out var coords, out var angle))
                return false;

            if (!IsClearOfOutposts(centers, coords.Position + angle.RotateVec(local)))
                continue;

            _transform.SetCoordinates(grid, Transform(grid), coords, rotation: angle);
            return true;
        }

        Log.Warning($"No arrival point clear of outposts for {ToPrettyString(grid)}");
        return false;
    }
    // LuaM-end

    private void FinishSpawning(BluespaceErrorRuleComponent component)
    {
        foreach (var pending in component.PendingSpawns)
        {
            if (pending.PreInitMap is { } preInitMap)
                _gradualMapDeletion.QueueDelete(preInitMap);
        }

        component.PendingSpawns.Clear();
        if (component.SpawnMap is { } mapId && _mapSystem.MapExists(mapId))
            _map.DeleteMap(mapId);

        component.SpawnMap = null;
    }

    // -- Файл читается в основном потоке: менеджер ресурсов не потокобезопасен, в фоне только разбор YAML
    private void StartParsing(PendingBluespaceSpawn pending, ResPath path)
    {
        using var profile = _prof.Group("Bluespace read file"); // LuaM
        if (!_resources.TryContentFileRead(path.ToRootedPath(), out var stream))
            return;

        string text;
        using (var reader = new StreamReader(stream))
            text = reader.ReadToEnd();

        pending.Parsing = true;
        Task.Run(() =>
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp(); // LuaM
            try
            {
                var documents = DataNodeParser.ParseYamlStream(new StringReader(text)).ToArray();
                pending.Parsed = documents.Length == 1 ? documents[0].Root as MappingDataNode : null;
            }
            catch (Exception e)
            {
                Log.Error($"Failed to parse bluespace grid {path}: {e}");
            }
            finally
            {
                pending.ParseMicroseconds = (long) System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMicroseconds; // LuaM
                pending.Parsing = false;
            }
        });
    }

    private void AppraiseStart(EntityUid uid, BluespaceErrorRuleComponent component, EntityUid spawned)
    {
        if (!NeedsAppraisal(uid, component))
            return;

        using (_prof.Group("Bluespace appraise"))
            component.StartingValue += _pricing.AppraiseGrid(spawned);
    }

    private bool SpawnFromGroup(EntityUid uid, BluespaceErrorRuleComponent component, PendingBluespaceSpawn pending, out EntityUid spawned)
    {
        var group = pending.Group;
        var i = pending.Index;
        var spawnCoords = component.SpawnCoords;

        // LuaM-start
        var centers = GetOutpostCenters(spawnCoords.EntityId);
        if (group.MinimumDistance > 0f || !IsClearOfOutposts(centers, spawnCoords.Position))
        {
            if (!TryPickEventPosition(group, centers, ref spawnCoords))
            {
                Log.Warning($"No event location clear of outposts for {ToPrettyString(uid)}");
                spawned = EntityUid.Invalid;
                return false;
            }

            component.SpawnCoords = spawnCoords;
        }
        // LuaM-end

        switch (group)
        {
            case BluespaceDungeonSpawnGroup dungeon:
                if (!TryDungeonSpawn(spawnCoords, component, ref dungeon, i, out spawned))
                    return false;

                break;
            case BluespaceGridSpawnGroup grid:
                if (pending.Path is not { } path || !TryGridSpawn(spawnCoords, uid, pending, path, grid, out spawned))
                {
                    spawned = EntityUid.Invalid;
                    return false;
                }

                break;
            default:
                throw new NotImplementedException();
        }

        if (group.NameLoc != null && group.NameLoc.Count > 0)
        {
            _metadata.SetEntityName(spawned, Loc.GetString(_random.Pick(group.NameLoc)));
        }
        else if (_protoManager.TryIndex(group.NameDataset, out var dataset))
        {
            string gridName;
            switch (group.NameDatasetType)
            {
                case BluespaceDatasetNameType.FTL:
                    gridName = _salvage.GetFTLName(dataset, _random.Next());
                    break;
                case BluespaceDatasetNameType.Nanotrasen:
                    gridName = _nameGenerator.FormatName(Loc.GetString(_random.Pick(dataset.Values)) + " {1}"); // We need the prefix.
                    break;
                case BluespaceDatasetNameType.Verbatim:
                default:
                    gridName = Loc.GetString(_random.Pick(dataset.Values));
                    break;
            }

            _metadata.SetEntityName(spawned, gridName);
        }

        if (group.NameWarp)
        {
            bool? adminOnly = group.HideWarp ? true : null;
            _renameWarps.SyncWarpPointsToGrid(spawned, forceAdminOnly: adminOnly);
        }

        EntityManager.AddComponents(spawned, group.AddComponents);

        component.GridsUid.Add(spawned);
        return true;
    }

    private ResPath? PickGridPath(BluespaceGridSpawnGroup group, int i)
    {
        if (group.Paths.Count == 0)
        {
            Log.Error($"Found no paths for GridSpawn");
            return null;
        }

        // Enforce randomness with some round-robin-ish behaviour
        int maxIndex = group.Paths.Count - (i % group.Paths.Count);
        int index = _random.Next(maxIndex);
        var path = group.Paths[index];
        // Move selected item to the end of the list
        group.Paths.RemoveAt(index);
        group.Paths.Add(path);
        return path;
    }
    // LuaM-end

    private bool TryDungeonSpawn(EntityCoordinates spawnCoords, BluespaceErrorRuleComponent component, ref BluespaceDungeonSpawnGroup group, int i, out EntityUid spawned)
    {
        spawned = EntityUid.Invalid;

        // handle empty prototype list, _random.Pick throws
        if (group.Protos.Count <= 0)
            return false;

        // Enforce randomness with some round-robin-ish behaviour
        int maxIndex = group.Protos.Count - (i % group.Protos.Count);
        int index = _random.Next(maxIndex);
        var dungeonProtoId = group.Protos[index];
        // Move selected item to the end of the list
        group.Protos.RemoveAt(index);
        group.Protos.Add(dungeonProtoId);

        if (!_protoManager.TryIndex(dungeonProtoId, out var dungeonProto))
        {
            return false;
        }

        _mapSystem.CreateMap(out var mapId);

        var spawnedGrid = _mapSystem.CreateGridEntity(mapId);

        _transform.SetMapCoordinates(spawnedGrid, new MapCoordinates(Vector2.Zero, mapId));
        _dungeon.GenerateDungeon(dungeonProto, dungeonProto.ID, spawnedGrid.Owner, spawnedGrid.Comp, Vector2i.Zero, _random.Next(), spawnCoords); // Frontier: add dungeonProto.ID

        spawned = spawnedGrid.Owner;
        component.MapsUid.Add(mapId);
        return true;
    }

    // LuaM-start: the path is picked in Started, the file may already be parsed in the background
    // -- Грид грузится на карту без map init, а инициализация и прыжок к сектору идут следующим тиком (FinishGridSpawn)
    private bool TryGridSpawn(EntityCoordinates spawnCoords, EntityUid stationUid, PendingBluespaceSpawn pending, ResPath path, BluespaceGridSpawnGroup group, out EntityUid spawned)
    {
        spawned = EntityUid.Invalid;

        var preInitMap = _mapSystem.CreateMap(out var mapId, runMapInit: false);
        Entity<MapGridComponent>? ent = null;
        using (_prof.Group("Bluespace load grid"))
        {
            if (pending.Prepared is { } prepared)
            {
                pending.Prepared = null;
                _loader.TryFinishGrid(prepared, mapId, out ent);
            }
            else
            {
                _loader.TryLoadGrid(mapId, path, out ent);
            }
        }

        if (ent == null)
        {
            Log.Error($"Error loading gridspawn for {ToPrettyString(stationUid)} / {path}");
            Del(preInitMap);
            return false;
        }

        pending.PreInitMap = preInitMap;
        pending.SpawnCoords = spawnCoords;

        if (group.NameGrid)
            _metadata.SetEntityName(ent.Value, path.FilenameWithoutExtension);

        spawned = ent.Value;
        return true;
    }
    // LuaM-end

    protected override void Ended(EntityUid uid, BluespaceErrorRuleComponent component, GameRuleComponent gameRule, GameRuleEndedEvent args)
    {
        base.Ended(uid, component, gameRule, args);

        // LuaM-start: grids still waiting for their starting appraisal are appraised now, otherwise the integrity check divides by an incomplete value
        foreach (var pending in component.PendingSpawns)
        {
            // -- Грид, не успевший прыгнуть к сектору, удаляется вместе со своей картой в FinishSpawning
            if (pending.PreInitMap != null)
            {
                if (pending.Spawned is { } notWarped)
                    component.GridsUid.Remove(notWarped);

                continue;
            }

            if (pending.Spawned is { } spawned && !TerminatingOrDeleted(spawned))
                AppraiseStart(uid, component, spawned);
        }

        FinishSpawning(component);
        // LuaM-end

        if (component.GridsUid == null)
            return;

        var work = new EndWork(uid, component); // LuaM

        foreach (var componentGridUid in component.GridsUid)
        {
            if (TerminatingOrDeleted(componentGridUid)) // LuaM: a piece of the event grid can be destroyed before the event ends
                continue;

            if (!TryComp(componentGridUid, out TransformComponent? gridTransform))
            {
                Log.Error("bluespace error objective was missing transform component");
                continue; // LuaM: return > continue
            }

            if (gridTransform.GridUid is not EntityUid gridUid)
            {
                Log.Error("bluespace error has no associated grid?");
                continue; // LuaM: return > continue
            }

            // don't delete it if claimed
            if (TryComp<ClaimableGridComponent>(componentGridUid, out var claimable) && claimable.Claimed)
            {
                work.ClaimedMaps.Add(gridTransform.MapID); // LuaM
                continue; // LuaM: return > continue
            }

            if (component.DeleteGridsOnEnd)
                work.Grids.Enqueue(gridUid); // LuaM: appraised and deleted one step per tick in Update
        }

        _endWork.Enqueue(work); // LuaM: the maps are deleted after the grids
    }

    // LuaM-start
    private bool IsClaimed(EntityUid gridUid)
    {
        return TryComp<ClaimableGridComponent>(gridUid, out var claimable) && claimable.Claimed;
    }

    private double AppraiseForEnd(EntityUid gridUid)
    {
        if (TerminatingOrDeleted(gridUid) || IsClaimed(gridUid))
            return 0;

        // -- Игроков на борту перед удалением снимают с грида, поэтому они и их вещи не входят в оценку
        var aboard = _linkedLifecycleGrid.GetEntitiesToReparent(gridUid).Select(mob => mob.Entity.Owner).ToHashSet();
        using var appraise = _prof.Group("Bluespace end appraise");
        return _pricing.AppraiseGrid(gridUid, child => !aboard.Contains(child));
    }

    private void EndGrid(EntityUid uid, BluespaceErrorRuleComponent component, EntityUid gridUid, double gridValue)
    {
        // -- Грид могли захватить, пока он ждал своей очереди на удаление
        if (TerminatingOrDeleted(gridUid) || IsClaimed(gridUid) || !TryComp(gridUid, out TransformComponent? gridTransform))
            return;

        // Handle mobrestrictions getting deleted
        var query = AllEntityQuery<NFSalvageMobRestrictionsComponent>();
        while (query.MoveNext(out var salvUid, out var salvMob))
        {
            if (!salvMob.DespawnIfOffLinkedGrid)
            {
                var transform = Transform(salvUid);
                if (transform.GridUid != salvMob.LinkedGridEntity)
                {
                    RemComp<NFSalvageMobRestrictionsComponent>(salvUid);
                    continue;
                }
            }

            if (gridTransform.GridUid == salvMob.LinkedGridEntity)
                QueueDel(salvUid);
        }

        var playerMobs = _linkedLifecycleGrid.GetEntitiesToReparent(gridUid);
        foreach (var mob in playerMobs)
        {
            _transform.DetachEntity(mob.Entity.Owner, mob.Entity.Comp);
        }

        // Mono: currency injections
        if (TryComp<CurrencyInjectionOnBluespaceErrorComponent>(uid, out var comp))
        {
            var childQuery = Transform(gridUid).ChildEnumerator;
            var requiredEntitiesFound = true;
            foreach (var entProtoId in comp.RequiredEntities)
            {
                requiredEntitiesFound = false;
                while (childQuery.MoveNext(out var entity))
                {
                    var metaData = MetaData(entity);
                    if (metaData.EntityPrototype != null && entProtoId.Equals(metaData.EntityPrototype.ID))
                    {
                        requiredEntitiesFound = true;
                        break;
                    }
                }

                if (!requiredEntitiesFound)
                    break;
            }

            if (component.StartingValue > 0 && gridValue / component.StartingValue > comp.IntegrityRequirement && requiredEntitiesFound) // good job!
                _currencyInjection.InjectCurrency(comp.Company, comp.Amount);
        }

        // Deletion has to happen before grid traversal re-parents players.
        // -- Грид уходит на карту на паузе, как при FTL, и разбирается там по частям за несколько тиков
        using (_prof.Group("Bluespace end delete"))
        {
            _docking.UndockDocks(gridUid);
            var deletionMap = _mapSystem.CreateMap();
            _mapSystem.SetPaused(deletionMap, true);
            _transform.SetCoordinates(gridUid, new EntityCoordinates(deletionMap, Vector2.Zero));
            _gradualMapDeletion.QueueDelete(deletionMap);
        }

        foreach (var mob in playerMobs)
        {
            _transform.SetCoordinates(mob.Entity.Owner, new EntityCoordinates(mob.MapUid, mob.MapPosition));
        }

        foreach (var (account, rewardCoeff) in component.RewardAccounts)
        {
            var reward = (int)(gridValue * rewardCoeff);
            _bank.TrySectorDeposit(account, reward, LedgerEntryType.BluespaceReward);
        }
    }

    private void DeleteMaps(EndWork work)
    {
        foreach (var gridUid in work.Component.GridsUid)
        {
            if (!TerminatingOrDeleted(gridUid) && IsClaimed(gridUid))
                work.ClaimedMaps.Add(Transform(gridUid).MapID);
        }

        foreach (var mapId in work.Component.MapsUid)
        {
            if (!work.ClaimedMaps.Contains(mapId) && _map.MapExists(mapId))
                _map.DeleteMap(mapId);
        }
    }
    // LuaM-end
}
