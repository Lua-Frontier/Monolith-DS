using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Shared._SCM.Performance;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;

namespace Content.Server.Worldgen.Systems;

public sealed partial class WorldControllerSystem
{
    [Dependency] private IConfigurationManager _perfCfg = default!;

    private readonly Dictionary<EntityUid, TimeSpan> _unneededSince = new();
    private TimeSpan _unloadGrace;
    private TimeSpan _pruneAfter;
    private TimeSpan _nextChunkPrune;
    private readonly List<EntityUid> _prunedChunks = new();

    private static readonly TimeSpan ChunkPruneInterval = TimeSpan.FromSeconds(30);
    private const int MaxChunksPrunedPerPass = 5000;

    private void InitializeUnloadGrace()
    {
        _perfCfg.OnValueChanged(PerformanceCVars.ChunkUnloadGrace, s => _unloadGrace = TimeSpan.FromSeconds(s), true);
        _perfCfg.OnValueChanged(PerformanceCVars.ChunkPruneAfter, s => _pruneAfter = TimeSpan.FromSeconds(s), true);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _unneededSince.Clear();
            _pendingLoads.Clear(); // SCM
            _chunksToLoad.Clear(); // SCM
            _nextChunkPrune = TimeSpan.Zero;
        });
    }

    private bool ShouldUnload(EntityUid chunk, bool needed)
    {
        if (needed)
        {
            _unneededSince.Remove(chunk);
            return false;
        }

        var now = _gameTiming.CurTime;
        if (!_unneededSince.TryGetValue(chunk, out var since))
        {
            _unneededSince[chunk] = since = now;
        }

        if (now - since < _unloadGrace)
            return false;

        _unneededSince.Remove(chunk);
        return true;
    }

    private void PruneIdleChunks()
    {
        var now = _gameTiming.CurTime;
        if (_pruneAfter <= TimeSpan.Zero || now < _nextChunkPrune)
            return;

        _nextChunkPrune = now + ChunkPruneInterval;
        _prunedChunks.Clear();

        var total = 0;
        var loaded = GetEntityQuery<LoadedChunkComponent>();
        var placers = GetEntityQuery<DebrisFeaturePlacerControllerComponent>();
        var query = EntityQueryEnumerator<WorldChunkComponent>();
        while (query.MoveNext(out var uid, out var chunk))
        {
            total++;
            if (_prunedChunks.Count >= MaxChunksPrunedPerPass || loaded.HasComp(uid))
                continue;

            if (!TerminatingOrDeleted(chunk.Map))
            {
                if (now - chunk.UnloadedAt < _pruneAfter
                    || _chunksToLoad.TryGetValue(chunk.Map, out var demand) && demand.ContainsKey(chunk.Coordinates)
                    || placers.TryComp(uid, out var placer) && HasLiveDebris(placer))
                    continue;
            }

            _prunedChunks.Add(uid);
        }

        foreach (var uid in _prunedChunks)
        {
            Del(uid);
        }

        if (_prunedChunks.Count > 0)
            _sawmill.Debug($"Pruned {_prunedChunks.Count} idle chunks, {total - _prunedChunks.Count} chunks left.");
    }

    private bool HasLiveDebris(DebrisFeaturePlacerControllerComponent placer)
    {
        foreach (var debris in placer.OwnedDebris.Values)
        {
            if (debris is { } ent && !TerminatingOrDeleted(ent))
                return true;
        }

        return false;
    }
}
