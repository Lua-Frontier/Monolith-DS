using System.Linq;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server.GameTicking;
using Content.Server.Parallax;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.Planets;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Planets.Bounds;

/// <summary>
/// Generates a bounded world's whole ground when its network is built, nearest the centre first and a slice a tick,
/// then walls its outermost ring. One world at a time; the others wait their turn.
/// </summary>
public sealed partial class WGPlanetPreloadSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private BiomeSystem _biome = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private WGPlanetBoundsSystem _bounds = default!;
    [Dependency] private WGPlanetNetworkSystem _networks = default!; // SCM

    /// <summary>Worlds waiting for or in the middle of their preload, first come first served.</summary>
    private readonly List<Preload> _queue = new();
    private readonly Stopwatch _watch = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<WGPlanetNetworkBuiltEvent>(OnNetworkBuilt);
    }

    /// <summary>Whether a ground is queued or in the middle of its preload.</summary>
    public bool IsPreloading(EntityUid ground)
    {
        foreach (var preload in _queue)
        {
            if (preload.Ground == ground)
                return true;
        }

        return false;
    }

    // SCM-start
    private void OnNetworkBuilt(ref WGPlanetNetworkBuiltEvent args)
    {
        if (!_cfg.GetCVar(PlanetCVars.Preload) || !args.Surface.Preload || _bounds.RadiusFor(args.Surface) <= 0)
            return;

        Comp<WGPlanetNetworkComponent>(args.Network).GenerationState = WGPlanetGenerationState.Forming;
        _queue.Add(new Preload(args.Network, args.Ground, args.Surface.BoundaryWall));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        ResumeWaiting();

        while (_queue.Count > 0)
        {
            var preload = _queue[0];
            if (TerminatingOrDeleted(preload.Network) || EntityManager.IsQueuedForDeletion(preload.Network)
                || !TryComp<WGPlanetNetworkComponent>(preload.Network, out var network)
                || network.GenerationState != WGPlanetGenerationState.Forming)
            {
                _queue.RemoveAt(0);
                continue;
            }

            try
            {
                if (!Advance(preload))
                    return;

                if (network.Layers.Any(layer => TerminatingOrDeleted(layer)) || network.LowerLayers.Any(layer => TerminatingOrDeleted(layer)))
                    throw new InvalidOperationException("A planet layer disappeared during preload.");

                EnsureComp<WGPlanetPreloadedComponent>(preload.Ground);
                network.GenerationState = WGPlanetGenerationState.Ready;
                if (network.Planet is { } body && TryComp<WGSectorPlanetComponent>(body, out var sector)
                    && sector.Network == GetNetEntity(preload.Network))
                {
                    sector.OrbitMap = GetNetEntity(network.OrbitMap);
                    Dirty(body, sector);
                }
            }
            catch (Exception error)
            {
                // Tiles, roofs, pins and decals can already span several grids. Discard the unpublished stack together.
                network.GenerationState = WGPlanetGenerationState.Failed;
                Log.Error($"Preload of {ToPrettyString(preload.Network)} failed during {preload.Phase}. Discarding the network. {error}");
                _networks.DeleteNetwork(preload.Network);
            }

            _queue.RemoveAt(0);
        }
    }

    private bool Advance(Preload preload)
    {
        if (TerminatingOrDeleted(preload.Ground)
            || !TryComp<BiomeComponent>(preload.Ground, out var biome)
            || !TryComp<MapGridComponent>(preload.Ground, out var grid)
            || !TryComp<WGPlanetBoundsComponent>(preload.Ground, out var bounds)
            || bounds.Radius <= 0f)
            throw new InvalidOperationException("Bounded world lost its ground, biome, grid or bounds.");

        if (preload.Holds == null)
        {
            preload.Phase = PreloadPhase.Holds;
            preload.Started = Stopwatch.GetTimestamp();
            var holds = new List<Task>();
            var starting = new WGPlanetPreloadStartingEvent(preload.Ground, bounds.Centre, bounds.Radius, holds);
            GenerationSpent();
            RaiseLocalEvent(ref starting);
            preload.Holds = Task.WhenAll(holds);
        }

        // Wait for every writer to stop before unwinding a failed or cancelled generation.
        if (!preload.Holds.IsCompleted)
            return false;

        if (preload.Phase == PreloadPhase.Holds)
        {
            preload.Holds.GetAwaiter().GetResult();
            preload.TerrainStart = Stopwatch.GetTimestamp(); // SCM
            preload.Phase = PreloadPhase.Terrain;
            preload.Chunks = _biome.WgChunksInBounds(bounds);
        }

        Load(preload, (preload.Ground, biome, grid));
        if (preload.Next < preload.Chunks!.Count)
            return false;

        preload.Finishing ??= FinishAsync(preload, (preload.Ground, biome, grid), bounds);
        if (!preload.Finishing.IsCompleted)
            return false;

        preload.Finishing.GetAwaiter().GetResult();
        return true;
    }
    // SCM-end

    /// <summary>Loads chunks until the tick's budget is spent, the lobby's while the round hasn't started; one always goes.</summary>
    private void Load(Preload preload, Entity<BiomeComponent, MapGridComponent> ground)
    {
        var budget = PhaseBudget(PlanetCVars.PreloadBudget, PlanetCVars.PreloadBudgetLobby, PlanetCVars.PreloadBudgetHold);
        // Generation already done this tick counts against it, and what is loaded here against generation's.
        var spent = TickWork();
        _watch.Restart();

        while (preload.Next < preload.Chunks!.Count)
        {
            // Not held: once formed, what nobody is near is stashed (BiomeSystem.WGStash).
            var chunk = preload.Chunks[preload.Next++];
            _biome.WgLoadChunk(ground, chunk, hold: false);

            // A 16-tile grid chunk is finished before stopping, so it goes to the lobby once, not once per part.
            if (spent + _watch.Elapsed.TotalMilliseconds >= budget
                && (preload.Next >= preload.Chunks.Count || BlockOf(preload.Chunks[preload.Next]) != BlockOf(chunk)))
                break;
        }
    }

    private static Vector2i BlockOf(Vector2i chunk)
    {
        return SharedMapSystem.GetChunkIndices(chunk, BiomeSystem.WgLoadBlock);
    }

    /// <summary>
    /// Lays the boundary ring on the ground and the layers below it, tells the other modules and waits for what they
    /// start, then marks the ground preloaded.
    /// </summary>
    private async Task FinishAsync(Preload preload, Entity<BiomeComponent, MapGridComponent> ground, WGPlanetBoundsComponent bounds)
    {
        var boundaryStart = Stopwatch.GetTimestamp(); // SCM
        preload.Phase = PreloadPhase.Boundary;
        var lowers = TryComp<WGPlanetLayerComponent>(ground, out var layer)
                     && TryGetEntity(layer.Network, out var network)
                     && TryComp<WGPlanetNetworkComponent>(network, out var comp)
            ? comp.LowerLayers.ToList()
            : new List<EntityUid>();
        preload.Rings = 1 + lowers.Count;

        var walls = await LayRingAsync(ground, bounds, preload);

        // A cavern stays streamed, so its ring is laid onto bare ground and pinned: the loader fills in round it.
        foreach (var lower in lowers)
        {
            preload.RingsLaid++;
            if (TryComp<BiomeComponent>(lower, out var lowerBiome)
                && TryComp<MapGridComponent>(lower, out var lowerGrid)
                && TryComp<WGPlanetBoundsComponent>(lower, out var lowerBounds))
                walls += await LayRingAsync((lower, lowerBiome, lowerGrid), lowerBounds, preload);
        }

        var wildlifeStart = Stopwatch.GetTimestamp(); // SCM
        preload.Phase = PreloadPhase.Wildlife;

        if (TerminatingOrDeleted(ground))
            return;

        var work = new List<Task>();
        // SCM-start
        var sites = new WGPlanetPreloadSitesEvent(preload.Network, ground, work);
        RaiseLocalEvent(ref sites);
        if (work.Count > 0)
        {
            await Task.WhenAll(work);
            if (TerminatingOrDeleted(ground) || EntityManager.IsQueuedForDeletion(preload.Network))
                return;
            work.Clear();
        }
        // SCM-end
        var ev = new WGPlanetPreloadedEvent(ground, work);
        RaiseLocalEvent(ref ev);
        preload.Work = work.Count;
        // SCM-start: late work is part of the same preload.
        await Task.WhenAll(work);
        preload.WorkDone = work.Count;
        // SCM-end

        if (TerminatingOrDeleted(ground))
            return;

        var stashStart = Stopwatch.GetTimestamp(); // SCM
        var stashed = await StashAsync(preload, ground);
        if (TerminatingOrDeleted(ground))
            return;

        // SCM-start: wall time includes waiting for the next tick under the active lobby or round budget.
        var end = Stopwatch.GetTimestamp();
        static double Seconds(long from, long to) => Stopwatch.GetElapsedTime(from, to).TotalSeconds;
        Log.Info($"Preloaded {preload.Chunks!.Count} chunks of {ToPrettyString(ground)} in {Seconds(preload.Started, end):F1} s, with {walls} boundary walls; {stashed} chunks stashed. " +
                 $"Wall seconds: generation={Seconds(preload.Started, preload.TerrainStart):F2} terrain={Seconds(preload.TerrainStart, boundaryStart):F2} " +
                 $"boundary={Seconds(boundaryStart, wildlifeStart):F2} postload={Seconds(wildlifeStart, stashStart):F2} stash={Seconds(stashStart, end):F2}.");
        // SCM-end
    }

    /// <summary>
    /// Puts away the biome entities of every chunk nobody is near, once whatever needed them in place has been
    /// placed; they come back as someone does.
    /// </summary>
    private async Task<int> StashAsync(Preload preload, Entity<BiomeComponent, MapGridComponent> ground)
    {
        if (!_biome.WgStashEnabled)
            return 0;

        var stashed = 0;
        foreach (var chunk in preload.Chunks!)
        {
            await Breathe();
            if (TerminatingOrDeleted(ground))
                return stashed;

            if (_biome.WgStashIfIdle(ground, chunk))
                stashed++;
        }

        return stashed;
    }

    /// <summary>
    /// Walls every tile inside the circle with a neighbour outside it: whatever the biome grew there goes, a tile not
    /// loaded yet is laid from the recipe, and the tile is pinned so nothing grows back or is ever unloaded.
    /// </summary>
    private async Task<int> LayRingAsync(Entity<BiomeComponent, MapGridComponent> ground, WGPlanetBoundsComponent bounds, Preload preload)
    {
        if (preload.Wall is not { } wall)
            return 0;

        var ring = new List<Vector2i>();
        var radius = (int) MathF.Ceiling(bounds.Radius) + 1;
        var centre = new Vector2i((int) MathF.Floor(bounds.Centre.X), (int) MathF.Floor(bounds.Centre.Y));

        for (var x = centre.X - radius; x <= centre.X + radius; x++)
        for (var y = centre.Y - radius; y <= centre.Y + radius; y++)
        {
            var tile = new Vector2i(x, y);

            if (!bounds.ContainsTile(tile))
                continue;

            if (bounds.ContainsTile(tile + Vector2i.Right) && bounds.ContainsTile(tile + Vector2i.Left)
                && bounds.ContainsTile(tile + Vector2i.Up) && bounds.ContainsTile(tile + Vector2i.Down))
                continue;

            ring.Add(tile);
        }

        // Pinned first, so nothing grows back on a stretch still waiting for its wall.
        _biome.WgPinTiles((ground.Owner, ground.Comp1), ring);

        var laid = 0;
        var anchored = new List<EntityUid>();
        preload.RingTiles = ring.Count;
        preload.RingTile = 0;

        foreach (var tile in ring)
        {
            preload.RingTile++;
            await Breathe();
            if (TerminatingOrDeleted(ground))
                return laid;

            // A ring tile the biome left empty, such as under water, is filled so the wall has something to stand on.
            if (!_map.TryGetTileRef(ground, ground.Comp2, tile, out var existing) || existing.Tile.IsEmpty)
            {
                if (!_biome.TryGetBiomeTile(tile, ground.Comp1.Layers, ground.Comp1.Seed, (ground.Owner, ground.Comp2), out var natural))
                    continue;

                _map.SetTile(ground, ground.Comp2, tile, natural.Value);
            }

            anchored.Clear();
            var enumerator = _map.GetAnchoredEntities(ground, ground.Comp2, tile);

            while (enumerator.MoveNext(out var uid))
            {
                anchored.Add(uid.Value);
            }

            foreach (var uid in anchored)
            {
                QueueDel(uid);
            }

            Spawn(wall, _map.GridTileToLocal(ground, ground.Comp2, tile));
            laid++;
        }

        return laid;
    }

    /// <summary>One world's preload: its chunks nearest first, and how far it has got.</summary>
    private sealed class Preload
    {
        public readonly EntityUid Network; // SCM
        public readonly EntityUid Ground;
        public readonly EntProtoId? Wall;
        public Task? Holds; // SCM
        public List<Vector2i>? Chunks;
        public int Next;
        public Task? Finishing;
        public long Started;
        public long TerrainStart; // SCM
        public PreloadPhase Phase;

        /// <summary>The latest stage and fraction each hold reported, by who reported it.</summary>
        public readonly Dictionary<string, (WGWorldFormingStage Stage, float Fraction)> Reports = new();

        public int Rings = 1;
        public int RingsLaid;
        public int RingTiles;
        public int RingTile;
        public int Work;
        public int WorkDone;

        /// <summary>The furthest progress shown so far, so the bar never steps back.</summary>
        public float Shown;

        public Preload(EntityUid network, EntityUid ground, EntProtoId? wall) // SCM
        {
            Network = network; // SCM
            Ground = ground;
            Wall = wall;
        }
    }
}
