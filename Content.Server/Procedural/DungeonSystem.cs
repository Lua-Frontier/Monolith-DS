using System.Threading;
using System.Threading.Tasks;
using Content.Server._Mono.Cleanup; // SCM
using Content.Server.Construction;
using Robust.Shared.CPUJob.JobQueues.Queues;
using Content.Server.Decals;
using Content.Server.GameTicking.Events;
using Content.Shared.CCVar;
using Content.Shared.Construction.EntitySystems;
using Content.Shared.GameTicking;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Procedural;
using Content.Shared.Tag;
using Robust.Server.GameObjects;
using Robust.Shared.Collections;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server.Procedural;

public sealed partial class DungeonSystem : SharedDungeonSystem
{
    [Dependency] private IConfigurationManager _configManager = default!;
    [Dependency] private IConsoleHost _console = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private ITileDefinitionManager _tileDefManager = default!;
    [Dependency] private AnchorableSystem _anchorable = default!;
    [Dependency] private DecalSystem _decals = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private TileSystem _tile = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private readonly List<(Vector2i, Tile)> _tiles = new();

    private EntityQuery<MetaDataComponent> _metaQuery;
    private EntityQuery<TransformComponent> _xformQuery;

    private const double DungeonJobTime = 0.002;

    public const int CollisionMask = (int) CollisionGroup.Impassable;
    public const int CollisionLayer = (int) CollisionGroup.Impassable;

    private readonly JobQueue _dungeonJobQueue = new(DungeonJobTime);
    private CancellationTokenSource _roundCancellation = new(); // SCM
    internal CancellationToken RoundCancellation => _roundCancellation.Token; // SCM

    public static readonly ProtoId<ContentTileDefinition> FallbackTileId = "FloorSteel";

    public override void Initialize()
    {
        base.Initialize();

        _metaQuery = GetEntityQuery<MetaDataComponent>();
        _xformQuery = GetEntityQuery<TransformComponent>();
        _console.RegisterCommand("dungen", Loc.GetString("cmd-dungen-desc"), Loc.GetString("cmd-dungen-help"), GenerateDungeon, CompletionCallback);
        _console.RegisterCommand("dungen_preset_vis", Loc.GetString("cmd-dungen_preset_vis-desc"), Loc.GetString("cmd-dungen_preset_vis-help"), DungeonPresetVis, PresetCallback);
        _console.RegisterCommand("dungen_pack_vis", Loc.GetString("cmd-dungen_pack_vis-desc"), Loc.GetString("cmd-dungen_pack_vis-help"), DungeonPackVis, PackCallback);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(PrototypeReload);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
        SubscribeLocalEvent<RoundStartingEvent>(OnRoundStart);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        _dungeonJobQueue.Process();
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent ev)
    {
        // SCM-start
        using var previous = _roundCancellation;
        _roundCancellation = new CancellationTokenSource();
        previous.Cancel();
        // SCM-end
    }

    private void OnRoundStart(RoundStartingEvent ev)
    {
        // SCM: keep paused templates warmed by planet POIs in the lobby. Round cleanup flushes them.
        if (!_configManager.GetCVar(CCVars.ProcgenPreload))
            return;

        // Force all templates to be setup.
        foreach (var room in _prototype.EnumeratePrototypes<DungeonRoomPrototype>())
        {
            GetOrCreateTemplate(room);
        }
    }

    public override void Shutdown()
    {
        base.Shutdown();
        // SCM-start
        _roundCancellation.Cancel();
        _roundCancellation.Dispose();
        // SCM-end
    }

    private void PrototypeReload(PrototypesReloadedEventArgs obj)
    {
        if (!obj.ByType.TryGetValue(typeof(DungeonRoomPrototype), out var rooms))
        {
            return;
        }

        // SCM-start
        var changed = new HashSet<ResPath>();
        foreach (DungeonRoomPrototype room in rooms.Modified.Values)
            changed.Add(room.AtlasPath);

        var query = AllEntityQuery<DungeonAtlasTemplateComponent>();
        while (query.MoveNext(out var uid, out var template))
        {
            if (changed.Contains(template.Path))
                QueueDel(uid);
        }

        if (!_configManager.GetCVar(CCVars.ProcgenPreload))
            return;

        foreach (DungeonRoomPrototype room in rooms.Modified.Values)
            GetOrCreateTemplate(room);
    }

    internal bool TryGetTemplate(ResPath path, out MapId id)
    {
        var query = AllEntityQuery<DungeonAtlasTemplateComponent>();
        while (query.MoveNext(out var uid, out var template))
        {
            if (!template.Path.Equals(path) || TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;

            id = Transform(uid).MapID;
            return true;
        }

        id = MapId.Nullspace;
        return false;
    }

    public MapId GetOrCreateTemplate(DungeonRoomPrototype proto)
    {
        if (TryGetTemplate(proto.AtlasPath, out var id))
            return id;
        // SCM-end

        var opts = new MapLoadOptions
        {
            DeserializationOptions = DeserializationOptions.Default with {PauseMaps = true},
            ExpectedCategory = FileCategory.Map
        };

        if (!_loader.TryLoadGeneric(proto.AtlasPath, out var res, opts) || !res.Maps.TryFirstOrNull(out var map))
            throw new Exception($"Failed to load dungeon template.");

        // SCM-start
        EnsureComp<CleanupImmuneComponent>(map.Value.Owner);
        AddComp<DungeonAtlasTemplateComponent>(map.Value.Owner).Path = proto.AtlasPath;
        // SCM-end
        return map.Value.Comp.MapId;
    }

    /// <summary>
    /// Generates a dungeon in the background with the specified config.
    /// </summary>
    /// <param name="coordinates">Coordinates to move the dungeon to afterwards. Will delete the original map</param>
    public void GenerateDungeon(DungeonConfig gen,
        string genID, // Frontier
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i position,
        int seed,
        EntityCoordinates? coordinates = null)
    {
        EnqueueDungeon(gen, genID, gridUid, grid, position, seed, coordinates, _roundCancellation.Token, false); // SCM
    }

    public async Task<List<Dungeon>> GenerateDungeonAsync(
        DungeonConfig gen,
        string genID, // Frontier
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i position,
        // SCM-start
        int seed,
        CancellationToken cancellation = default,
        bool expedition = false,
        int? expeditionDepth = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (expeditionDepth != null && (!expedition || expeditionDepth is not (0 or -1)))
            throw new ArgumentOutOfRangeException(nameof(expeditionDepth));

        using var linked = cancellation.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_roundCancellation.Token, cancellation)
            : null;
        var job = EnqueueDungeon(gen, genID, gridUid, grid, position, seed, null,
            linked?.Token ?? _roundCancellation.Token, expedition, expeditionDepth);
        return (await job.AsTask)!;
    }

    private DungeonJob.DungeonJob EnqueueDungeon(
        DungeonConfig gen,
        string genID,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i position,
        int seed,
        EntityCoordinates? coordinates,
        CancellationToken cancellation,
        bool expedition,
        int? expeditionDepth = null)
    {
        // SCM-end
        var job = new DungeonJob.DungeonJob(
            Log,
            DungeonJobTime,
            EntityManager,
            _prototype,
            _tileDefManager,
            _anchorable,
            _decals,
            this,
            _lookup,
            _tile,
            _turf,
            _transform,
            gen,
            grid,
            gridUid,
            seed,
            position,
            genID, // Frontier
            // SCM-start
            coordinates,
            cancellation,
            expedition,
            expeditionDepth);

        _dungeonJobQueue.EnqueueJob(job);
        return job;
        // SCM-end
    }

    public Angle GetDungeonRotation(int seed)
    {
        // Mask 0 | 1 for rotation seed
        var dungeonRotationSeed = 3 & seed;
        return Math.PI / 2 * dungeonRotationSeed;
    }
}
