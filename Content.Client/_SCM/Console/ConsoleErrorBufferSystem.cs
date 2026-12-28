using System.Linq;
using Robust.Client.Console;
using Robust.Client.GameStates; // SCM
using Robust.Shared.Timing; // SCM
using Robust.Shared.Log;

namespace Content.Client._SCM.Console;

public sealed partial class ConsoleErrorBufferSystem : EntitySystem
{
    [Dependency] private IClientConsoleHost _consoleHost = default!;

    private const int Capacity = 50;

    private static readonly string[] ErrorPrefixes =
    {
        $"[{LogMessage.LogNameError}]",
        $"[{LogMessage.LogNameFatal}]",
    };

    // SCM-start
    [Dependency] private IClientGameStateManager _states = default!;
    private readonly Queue<(long Number, DateTime Utc, int FullStates, GameTick LastFullTick, string Text)> _entries = new();
    private long _number;
    private int _fullStates;
    private GameTick _lastFullTick;

    [Dependency] private IGameTiming _timing = default!;
    private const string MergeError = "[ERRO] state: Encountered deleted entity while merging implicit data! NetEntity: ";
    private readonly Queue<Deletion> _deletions = new(Capacity);
    private GameTick _deletionTick;
    private GameTick _fromTick;
    private GameTick _toTick;
    private IReadOnlyCollection<NetEntity>? _serverDeletes;
    private TimeSpan _nextTrace;
    private NetEntity _traceRoot;
    private string? _trace;

    private readonly record struct Deletion(NetEntity Id, EntityUid Uid, string? Prototype,
        NetEntity Parent, NetEntity Root, string? RootPrototype);
    // SCM-end

    public override void Initialize()
    {
        base.Initialize();
        _consoleHost.AddFormatted += OnAddFormatted;
        // SCM-start
        _states.GameStateApplied += OnStateApplied;
        SubscribeLocalEvent<EntityTerminatingEvent>(OnTerminating);
        // SCM-end
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _consoleHost.AddFormatted -= OnAddFormatted;
        _states.GameStateApplied -= OnStateApplied; // SCM
    }

    // SCM-start
    private void OnStateApplied(GameStateAppliedArgs args)
    {
        // This callback runs after applying entities and before MergeImplicitData.
        lock (_entries)
        {
            _fromTick = args.AppliedState.FromSequence;
            _toTick = args.AppliedState.ToSequence;
            _serverDeletes = args.AppliedState.EntityDeletions.Value;
            if (_fromTick == GameTick.Zero)
            {
                _fullStates++;
                _lastFullTick = _toTick;
            }
        }
    }

    private void OnTerminating(ref EntityTerminatingEvent args)
    {
        // Only entities updated and deleted within the same snapshot can fail this merge.
        var (uid, meta) = args.Entity;
        if (!_timing.ApplyingState || meta.NetEntity.IsClientSide() ||
            meta.LastStateApplied == GameTick.Zero || meta.LastStateApplied != _timing.CurTick)
            return;

        // Terminating is raised parent-first, while transforms are still attached.
        var parent = NetEntity.Invalid;
        var root = meta;
        var current = uid;
        for (var depth = 0; depth < 32 && TryComp(current, out TransformComponent? xform) &&
             TryComp(xform.ParentUid, out MetaDataComponent? ancestor); depth++)
        {
            if (depth == 0)
                parent = ancestor.NetEntity;
            if (ancestor.EntityLifeStage != EntityLifeStage.Terminating)
                break;

            root = ancestor;
            current = xform.ParentUid;
        }

        lock (_entries)
        {
            if (_deletionTick != meta.LastStateApplied)
            {
                _deletions.Clear();
                _deletionTick = meta.LastStateApplied;
                _trace = null;
            }

            if (_deletions.Count == Capacity)
                _deletions.Dequeue();
            _deletions.Enqueue(new Deletion(meta.NetEntity, uid, meta.EntityPrototype?.ID,
                parent, root.NetEntity, root.EntityPrototype?.ID));

            // Sample one deletion path per burst, never one stack per child.
            if (_timing.RealTime >= _nextTrace)
            {
                _nextTrace = _timing.RealTime + TimeSpan.FromSeconds(5);
                _traceRoot = root.NetEntity;
                var trace = Environment.StackTrace;
                _trace = trace.Length > 8192 ? trace[..8192] : trace;
            }
        }
    }

    private string DescribeMergeFailure(NetEntity id)
    {
        var state = $"\n[sync] from={_fromTick.Value} to={_toTick.Value} serverDelete={_serverDeletes?.Contains(id)}";
        if (_deletionTick == _toTick)
        {
            foreach (var deleted in _deletions)
            {
                if (deleted.Id != id)
                    continue;

                var details = $"{state} uid={deleted.Uid} proto={deleted.Prototype ?? "-"} parent={deleted.Parent}" +
                              $" root={deleted.Root} rootProto={deleted.RootPrototype ?? "-"}" +
                              $" rootServerDelete={_serverDeletes?.Contains(deleted.Root)}";
                if (_trace == null || _traceRoot != deleted.Root)
                    return details;

                var trace = _trace;
                _trace = null;
                return $"{details}\n{trace}";
            }
        }

        return $"{state} termination=unknown";
    }
    // SCM-end

    private void OnAddFormatted(object? sender, AddFormattedMessageArgs args)
    {
        var text = args.Message.ToString();
        if (!ErrorPrefixes.Any(prefix => text.StartsWith(prefix, StringComparison.Ordinal)))
            return;

        lock (_entries)
        {
            // SCM-start
            if (text.StartsWith(MergeError, StringComparison.Ordinal) &&
                NetEntity.TryParse(text.AsSpan(MergeError.Length), out var id))
                text += DescribeMergeFailure(id);

            _entries.Enqueue((++_number, DateTime.UtcNow, _fullStates, _lastFullTick, text));
            // SCM-end
            while (_entries.Count > Capacity)
                _entries.Dequeue();
        }
    }

    public List<string> GetLast(int count)
    {
        lock (_entries)
        {
            // SCM-start
            return _entries.Skip(Math.Max(0, _entries.Count - count))
                .Select(e => $"[{e.Utc:O} #{e.Number} fullStates={e.FullStates} lastFullTick={e.LastFullTick.Value}]\n{e.Text}")
                .ToList();
            // SCM-end
        }
    }
}
