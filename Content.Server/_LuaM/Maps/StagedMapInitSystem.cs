using Content.Shared._LuaM.Performance;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server._LuaM.Maps;

/// <summary>
/// Map-initializes a map that was created without map init over several ticks within
/// <see cref="PerformanceCVars.MapInitBudgetMs"/>, in the same parent-first order as <see cref="SharedMapSystem.InitializeMap(Robust.Shared.Map.MapId, bool)"/>.
/// The map stays paused until every entity on it is initialized.
/// </summary>
public sealed partial class StagedMapInitSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private Robust.Shared.Profiling.ProfManager _prof = default!; // LuaM
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private GradualMapDeletionSystem _deletion = default!;

    private readonly Dictionary<EntityUid, PendingMap> _pending = new();
    private readonly List<EntityUid> _maps = new();
    private TimeSpan _budget;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, PerformanceCVars.MapInitBudgetMs, v => _budget = TimeSpan.FromMilliseconds(v), true);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _pending.Clear());
    }

    public bool IsPending(EntityUid map)
    {
        return _pending.ContainsKey(map);
    }

    public void Queue(EntityUid map)
    {
        if (TerminatingOrDeleted(map) || _pending.ContainsKey(map) || _map.IsInitialized(map))
            return;

        if (_budget <= TimeSpan.Zero)
        {
            using (_prof.Group("Map load: immediate MapInit")) // LuaM
                _map.InitializeMap(map);
            return;
        }

        var pending = new PendingMap();
        pending.Queue.Enqueue(map);
        _pending.Add(map, pending);
    }

    public override void Update(float frameTime)
    {
        if (_pending.Count == 0)
            return;

        using var profile = _prof.Group("Map load: staged MapInit"); // LuaM
        var started = Stopwatch.GetTimestamp();
        _maps.Clear();
        _maps.AddRange(_pending.Keys);

        foreach (var map in _maps)
        {
            var pending = _pending[map];
            if (TerminatingOrDeleted(map) || _deletion.IsDeleting(map))
            {
                _pending.Remove(map);
                continue;
            }

            while (pending.Queue.TryDequeue(out var uid))
            {
                InitOne(uid, pending.Queue);

                // -- Сущности, заспавненные чужим MapInit уже после обхода их родителя, добираем вторым проходом
                if (pending.Queue.Count == 0 && !pending.Sweep)
                {
                    pending.Sweep = true;
                    pending.Queue.Enqueue(map);
                }

                if (Stopwatch.GetElapsedTime(started) >= _budget)
                    break;
            }

            if (pending.Queue.Count == 0)
            {
                _pending.Remove(map);
                if (!TerminatingOrDeleted(map))
                    _map.SetPaused(map, false);
            }

            if (Stopwatch.GetElapsedTime(started) >= _budget)
                break;
        }
    }

    private void InitOne(EntityUid uid, Queue<EntityUid> queue)
    {
        if (!TryComp(uid, out MetaDataComponent? meta) || meta.EntityLifeStage >= EntityLifeStage.Terminating)
            return;

        var enumerator = Transform(uid).ChildEnumerator;
        while (enumerator.MoveNext(out var child))
        {
            queue.Enqueue(child);
        }

        if (meta.EntityLifeStage < EntityLifeStage.MapInitialized)
            EntityManager.RunMapInit(uid, meta);
    }

    private sealed class PendingMap
    {
        public readonly Queue<EntityUid> Queue = new();
        public bool Sweep;
    }
}
