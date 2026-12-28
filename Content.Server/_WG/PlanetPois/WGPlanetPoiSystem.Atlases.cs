using System.Linq;
using System.Threading; // SCM
using System.Threading.Tasks;
using Content.Server._Mono.Cleanup; // SCM
using Content.Server.Procedural;
using Content.Shared.Procedural;
using Content.Shared.Procedural.DungeonGenerators;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Timing; // SCM
using Robust.Shared.Utility;

namespace Content.Server._WG.PlanetPois;

/// <summary>
/// Loads the room atlases a site's dungeon draws its rooms from before the dungeon job asks for them. The job loads an
/// atlas, a map of a couple of thousand entities, in one go the first time a room needs it; here it is parsed off the
/// main thread and its bare entities spawned within the generation budget.
/// </summary>
public sealed partial class WGPlanetPoiSystem
{
    // SCM-start
    private sealed class AtlasLoad(CancellationToken round)
    {
        public readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(round);
        public Task? Loading;
        public int Waiters;
    }

    private readonly Dictionary<ResPath, AtlasLoad> _atlasLoads = new();
    private GameTick? _lastAtlasLoad;

    /// <summary>Share an atlas load between sites and expeditions until the last caller leaves.</summary>
    public async Task WarmAtlasesAsync(DungeonConfigPrototype config, CancellationToken cancellation = default)
    {
        var round = _dungeon.RoundCancellation;
        foreach (var path in AtlasesOf(config))
        {
            cancellation.ThrowIfCancellationRequested();
            round.ThrowIfCancellationRequested();
            if (AtlasLoaded(path))
                continue;

            if (!_atlasLoads.TryGetValue(path, out var load) || load.Cancellation.IsCancellationRequested)
                _atlasLoads[path] = load = new AtlasLoad(round);

            load.Waiters++;
            try
            {
                load.Loading ??= LoadAtlasAsync(path, load.Cancellation.Token);
                await load.Loading.WaitAsync(cancellation);
            }
            finally
            {
                if (--load.Waiters == 0)
                {
                    if (_atlasLoads.TryGetValue(path, out var current) && current == load)
                        _atlasLoads.Remove(path);
                    load.Cancellation.Cancel();
                    load.Cancellation.Dispose();
                }
            }
        }
    }

    private async Task LoadAtlasAsync(ResPath path, CancellationToken cancellation)
    {
        var data = await ReadMapAsync(path);
        cancellation.ThrowIfCancellationRequested();
        if (data == null || MapRoot(data) is not { } root || AtlasLoaded(path))
            return;

        var deferred = await Task.Run(() => TakePlainEntities(data, root, atlas: true), cancellation);
        cancellation.ThrowIfCancellationRequested();
        await _preload.Breathe();
        // Several readers can resume together. Only the loader's synchronous part needs its own tick.
        while (_lastAtlasLoad == _timing.CurTick)
        {
            cancellation.ThrowIfCancellationRequested();
            await _preload.NextTick();
            await _preload.Breathe();
        }

        cancellation.ThrowIfCancellationRequested();
        if (AtlasLoaded(path))
            return;

        var options = new MapLoadOptions
        {
            DeserializationOptions = DeserializationOptions.Default with { PauseMaps = true },
            ExpectedCategory = FileCategory.Map,
        };

        _lastAtlasLoad = _timing.CurTick;
        LoadResult? result;
        using (_preload.Time($"loading room atlas {path}, {deferred.Count} spawned after"))
        {
            if (!_loader.TryLoadGeneric(data, path.ToString(), out result, options))
                return;
        }

        var retained = false;
        try
        {
            if (result.Maps.Count != 1)
                return;

            var map = result.Maps.Single().Owner;
            EnsureComp<CleanupImmuneComponent>(map);
            await SpawnDeferredAsync(map, deferred, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (TerminatingOrDeleted(map) || EntityManager.IsQueuedForDeletion(map) || AtlasLoaded(path))
                return;

            EnsureComp<DungeonAtlasTemplateComponent>(map).Path = path;
            retained = true;
        }
        finally
        {
            if (!retained)
                _loader.Delete(result);
        }
    }
    // SCM-end

    /// <summary>The uid of a map file's map entity: listed under <c>maps</c>, or in older files the one with a Map component.</summary>
    private static string? MapRoot(MappingDataNode data)
    {
        if (data.TryGet<SequenceDataNode>("maps", out var maps))
            return maps.Count == 1 ? ((ValueDataNode) maps[0]).Value : null;

        if (!data.TryGet<SequenceDataNode>("entities", out var groups))
            return null;

        foreach (var group in groups)
        {
            foreach (var entity in ((MappingDataNode) group).Get<SequenceDataNode>("entities"))
            {
                var node = (MappingDataNode) entity;
                if (node.TryGet<SequenceDataNode>("components", out var components)
                    && components.Any(c => ((MappingDataNode) c).Get<ValueDataNode>("type").Value == "Map"))
                    return node.Get<ValueDataNode>("uid").Value;
            }
        }

        return null;
    }

    private bool AtlasLoaded(ResPath path) => _dungeon.TryGetTemplate(path, out _); // SCM

    /// <summary>The atlases of the rooms a dungeon config and the configs it nests can pick, by their room tags.</summary>
    private HashSet<ResPath> AtlasesOf(DungeonConfigPrototype config)
    {
        var tags = new HashSet<string>();
        var seen = new HashSet<string>();
        var pending = new Stack<DungeonConfigPrototype>();
        pending.Push(config);
        while (pending.TryPop(out var next))
        {
            if (!seen.Add(next.ID))
                continue;

            foreach (var whitelist in next.Data.Whitelists.Values)
            {
                foreach (var tag in whitelist.Tags ?? new())
                {
                    tags.Add(tag.Id);
                }
            }

            foreach (var layer in next.Layers)
            {
                if (layer is PrototypeDunGen nested && _proto.TryIndex(nested.Proto, out var inner))
                    pending.Push(inner);
            }
        }

        var atlases = new HashSet<ResPath>();
        foreach (var room in _proto.EnumeratePrototypes<DungeonRoomPrototype>())
        {
            if (room.Tags.Any(tag => tags.Contains(tag.Id)))
                atlases.Add(room.AtlasPath);
        }

        return atlases;
    }
}
