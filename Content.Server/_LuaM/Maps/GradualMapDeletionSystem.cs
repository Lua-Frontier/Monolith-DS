using Content.Shared._LuaM.Performance;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Content.Server._LuaM.Maps;

/// <summary>
/// Deletes a map over several ticks within <see cref="PerformanceCVars.MapDeletionBudgetMs"/>.
/// Grids on the map are taken apart too: their children first, then the grid itself.
/// </summary>
public sealed partial class GradualMapDeletionSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private SharedMapSystem _map = default!;

    private readonly Dictionary<EntityUid, Stack<EntityUid>> _pending = new();
    private readonly HashSet<EntityUid> _expandedGrids = new();
    private readonly List<EntityUid> _maps = new();
    private EntityQuery<MapGridComponent> _gridQuery;
    private TimeSpan _budget;

    public override void Initialize()
    {
        base.Initialize();
        _gridQuery = GetEntityQuery<MapGridComponent>();
        Subs.CVar(_cfg, PerformanceCVars.MapDeletionBudgetMs, v => _budget = TimeSpan.FromMilliseconds(v), true);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _pending.Clear();
            _expandedGrids.Clear();
        });
    }

    public bool IsDeleting(EntityUid map)
    {
        return _pending.ContainsKey(map);
    }

    public void QueueDelete(EntityUid map)
    {
        if (TerminatingOrDeleted(map) || _pending.ContainsKey(map))
            return;

        if (_budget <= TimeSpan.Zero)
        {
            QueueDel(map);
            return;
        }

        _map.SetPaused(map, true);

        var children = new Stack<EntityUid>();
        PushChildren(map, children);

        // -- Тела игроков удаляются первыми: иначе игрок ждёт своей очереди на карте на паузе
        var actors = AllEntityQuery<ActorComponent, TransformComponent>();
        while (actors.MoveNext(out var actor, out _, out var xform))
        {
            if (xform.MapUid == map && actor != map)
                children.Push(actor);
        }

        _pending.Add(map, children);
    }

    private void PushChildren(EntityUid uid, Stack<EntityUid> stack)
    {
        var enumerator = Transform(uid).ChildEnumerator;
        while (enumerator.MoveNext(out var child))
        {
            stack.Push(child);
        }
    }

    public override void Update(float frameTime)
    {
        if (_pending.Count == 0)
            return;

        var started = Stopwatch.GetTimestamp();
        _maps.Clear();
        _maps.AddRange(_pending.Keys);

        foreach (var map in _maps)
        {
            if (!_pending.TryGetValue(map, out var children))
                continue;

            if (TerminatingOrDeleted(map))
            {
                _pending.Remove(map);
                continue;
            }

            while (children.TryPop(out var child))
            {
                if (TerminatingOrDeleted(child))
                {
                    _expandedGrids.Remove(child);
                    continue;
                }

                // -- Грид разбирается по частям: сначала его дети, потом он сам
                if (_gridQuery.HasComp(child) && _expandedGrids.Add(child))
                {
                    children.Push(child);
                    PushChildren(child, children);
                    continue;
                }

                _expandedGrids.Remove(child);
                Del(child);

                if (Stopwatch.GetElapsedTime(started) >= _budget)
                    break;
            }

            if (children.Count == 0)
            {
                Del(map);
                _pending.Remove(map);
            }

            if (Stopwatch.GetElapsedTime(started) >= _budget)
                break;
        }
    }
}
