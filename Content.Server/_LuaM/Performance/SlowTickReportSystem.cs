using Stopwatch = System.Diagnostics.Stopwatch;
using System.Runtime.InteropServices;
using System.Text;
using Content.Shared._LuaM.Performance;
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics.Joints;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Profiling;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Performance;

/// <summary>
/// Logs a breakdown of every server tick slower than <see cref="PerformanceCVars.SlowTickThresholdMs"/>:
/// where the time went (systems, game state, input), GC pauses and the slowest profiler entries of that tick.
/// Every <see cref="PerformanceCVars.SlowTickSummaryMinutes"/> it also logs the average tick load and the heaviest systems over that period.
/// </summary>
public sealed partial class SlowTickReportSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private ProfManager _prof = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;

    private const int MinBufferSize = 65536;

    private readonly Dictionary<int, Entry> _totals = new();
    private readonly List<KeyValuePair<int, Entry>> _sorted = new();
    private readonly StringBuilder _sb = new();
    private readonly Dictionary<EntityUid, int> _awakeByParent = new();
    private readonly List<KeyValuePair<EntityUid, int>> _awakeSorted = new();

    private double _thresholdSeconds;
    private int _top;
    private bool _profile;

    private bool _started;
    private long _tickStart;
    private long _tickEnd;
    private long _frameStart;
    private TimeSpan _tickInput;
    // LuaM-start
    private TimeSpan _lastFrame = TimeSpan.MinValue;
    private TimeSpan _pendingInput;
    private long? _logEnd;
    private Samples _summaryLone;
    private Samples _summaryParse;
    private static readonly string[] MapPhases =
    [
        "Bluespace read file", "Bluespace prepare grid", "Bluespace load grid", "Map load: read", "Map load: process",
        "Map load: create", "Map load: merge", "Map load: set id", "Map load: transform",
        "Map load: start", "Map load: merged MapInit", "Map load: staged MapInit", "Map load: immediate MapInit"
    ];
    // LuaM-end
    private long _logStart;
    private TimeSpan _pauseStart;
    private int _gen0;
    private int _gen1;
    private int _gen2;

    private readonly Dictionary<int, Entry> _summaryTotals = new();
    private TimeSpan _summaryPeriod;
    private TimeSpan _summaryStart;
    private int _summaryTicks;
    // LuaM-start
    private double _summaryInputMs;
    private double _summaryEngineMs;
    private int _summaryOverflows;
    private static readonly string[] EnginePhases =
    [
        "Server timers", "Server tasks", "Systems", "Events", "QueueDel", "ComponentCull", "Server state"
    ];
    private static readonly string[] PvsPhases =
    [
        "PVS sync", "PVS sessions", "PVS evict", "PVS prepare", "PVS visible", "PVS chunks",
        "PVS serialize", "PVS enqueue", "PVS send", "PVS finish", "PVS leave"
    ];
    private static readonly string[] PhysicsPhases =
    [
        "PhysicsSystem", "PreSolve", "MoverController", "Mover mobs", "Mover pilots", "Mover shuttles",
        "TileFrictionController", "Broadphase", "Collide", "Generate Manifolds", "Solve", "Build Islands",
        "Solve Islands", "PostSolve"
    ];
    // LuaM-end
    private double _summaryBusy;
    private double _summaryMaxBusy;
    private int _summaryOverBudget;
    private TimeSpan _summaryPauseStart;
    private int _summaryGen0;
    private int _summaryGen1;
    private int _summaryGen2;
    private long _summaryAllocStart;
    private long _loneBodies;
    private long _missingChunkProbes;
    private int _physicsSteps;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, PerformanceCVars.SlowTickThresholdMs, v =>
        {
            _thresholdSeconds = v / 1000.0;
            UpdateProfiler();
        }, true);
        Subs.CVar(_cfg, PerformanceCVars.SlowTickTop, v => _top = v, true);
        Subs.CVar(_cfg, PerformanceCVars.SlowTickSummaryMinutes, v =>
        {
            _summaryPeriod = TimeSpan.FromMinutes(Math.Max(0, v));
            ResetSummary();
        }, true);
        Subs.CVar(_cfg, PerformanceCVars.SlowTickProfile, v =>
        {
            _profile = v;
            UpdateProfiler();
        }, true);
    }

    private void UpdateProfiler()
    {
        if (!_profile || _thresholdSeconds <= 0)
            return;

        if (_cfg.GetCVar(CVars.ProfBufferSize) < MinBufferSize)
            _cfg.SetCVar(CVars.ProfBufferSize, MinBufferSize);

        if (!_prof.IsEnabled)
            _cfg.SetCVar(CVars.ProfEnabled, true);
    }

    public void PreEngine()
    {
        if (_thresholdSeconds <= 0)
        {
            _started = false;
            return;
        }

        // LuaM-start
        var now = Stopwatch.GetTimestamp();
        CaptureInput();
        if (_started)
        {
            var busy = _tickInput + Stopwatch.GetElapsedTime(_tickStart, _frameStart > _tickEnd ? _frameStart : now);
            if (_summaryPeriod > TimeSpan.Zero)
                AddToSummary(busy);
            if (busy.TotalSeconds >= _thresholdSeconds)
                Report(busy);
        }

        _tickInput = _pendingInput;
        _pendingInput = TimeSpan.Zero;
        _logEnd = null;
        // LuaM-end
        _started = true;
        _tickStart = _tickEnd = Stopwatch.GetTimestamp(); // LuaM
        _frameStart = 0;
        _logStart = _prof.Buffer.LogWriteOffset;
        _pauseStart = GC.GetTotalPauseDuration();
        _gen0 = GC.CollectionCount(0);
        _gen1 = GC.CollectionCount(1);
        _gen2 = GC.CollectionCount(2);
    }

    public void PostEngine()
    {
        if (_started)
            _tickEnd = Stopwatch.GetTimestamp();
    }

    // LuaM-start
    // Input runs once per frame, even when there are zero or multiple simulation ticks.
    private void CaptureInput()
    {
        var frame = _timing.FrameStartTime;
        if (_lastFrame == frame)
            return;

        _lastFrame = frame;
        if (_prof.IsEnabled && _prof.GetStringIdx("Input") is { } input)
        {
            var buffer = _prof.Buffer;
            var start = Math.Max(0, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
            var marker = _prof.GetStringIdx("Start Frame");
            for (var i = buffer.LogWriteOffset - 1; i >= start; i--)
            {
                ref var log = ref buffer.Log(i);
                if (log.Type == ProfLogType.Value && log.Value.StringId == marker)
                    break;
                if (log.Type != ProfLogType.GroupEnd || log.GroupEnd.StringId != input
                    || log.GroupEnd.Value.Type != ProfValueType.TimeAllocSample)
                    continue;

                _pendingInput += TimeSpan.FromSeconds(log.GroupEnd.Value.TimeAllocSample.Time);
                return;
            }
        }

        // Without profiling, estimate before formatting any reports.
        _pendingInput += _timing.RealTime - frame;
    }

    public void FramePreEngine()
    {
        if (_timing.Paused || _thresholdSeconds <= 0)
        {
            _started = false;
            _pendingInput = TimeSpan.Zero;
            return;
        }

        CaptureInput();
        if (_started && _frameStart == 0)
        {
            _frameStart = Stopwatch.GetTimestamp();
            _logEnd = _prof.Buffer.LogWriteOffset;
        }
    }
    // LuaM-end

    private void ResetSummary()
    {
        _summaryTotals.Clear();
        _summaryLone = _summaryParse = default; // LuaM
        _summaryStart = _timing.RealTime;
        _summaryTicks = 0;
        _summaryBusy = 0;
        _summaryInputMs = _summaryEngineMs = 0; // LuaM
        _summaryOverflows = 0; // LuaM
        _summaryMaxBusy = 0;
        _summaryOverBudget = 0;
        _summaryAllocStart = GC.GetTotalAllocatedBytes();
        _loneBodies = 0;
        _missingChunkProbes = 0;
        _physicsSteps = 0;
        _summaryPauseStart = GC.GetTotalPauseDuration();
        _summaryGen0 = GC.CollectionCount(0);
        _summaryGen1 = GC.CollectionCount(1);
        _summaryGen2 = GC.CollectionCount(2);
    }

    /// <summary>
    /// Busy time of the finished tick: the input processed before it, the tick itself and the game state sent after it,
    /// without the idle wait for the next tick.
    /// </summary>
    private void AddToSummary(TimeSpan busy) // LuaM
    {
        var ms = busy.TotalMilliseconds;

        _summaryTicks++;
        _summaryBusy += ms;
        _summaryInputMs += _tickInput.TotalMilliseconds; // LuaM
        _summaryEngineMs += Stopwatch.GetElapsedTime(_tickStart, _tickEnd).TotalMilliseconds; // LuaM
        _summaryMaxBusy = Math.Max(_summaryMaxBusy, ms);
        if (busy > _timing.TickPeriod)
            _summaryOverBudget++;

        if (_prof.IsEnabled)
        {
            var buffer = _prof.Buffer;
            // LuaM-start
            var start = Math.Max(_logStart, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
            if (start > _logStart)
                _summaryOverflows++;
            Accumulate(_summaryTotals, start, _logEnd ?? buffer.LogWriteOffset, ref _summaryLone, ref _summaryParse);
            // LuaM-end
        }

        if (_timing.RealTime - _summaryStart < _summaryPeriod)
            return;

        var ticks = Math.Max(1, _summaryTicks);
        var pause = GC.GetTotalPauseDuration() - _summaryPauseStart;
        _sb.Clear();
        _sb.Append($"Tick summary {(_timing.RealTime - _summaryStart).TotalMinutes:F0} min: {_summaryTicks} ticks, busy avg {_summaryBusy / ticks:F1} ms, max {_summaryMaxBusy:F0} ms, ");
        _sb.Append($"over the {_timing.TickPeriod.TotalMilliseconds:F0} ms budget {_summaryOverBudget} ({100.0 * _summaryOverBudget / ticks:F0}%), ");
        _sb.Append($"load {100.0 * _summaryBusy / (_timing.RealTime - _summaryStart).TotalMilliseconds:F0}%");
        _sb.Append($", GC pause {pause.TotalMilliseconds:F0} ms gen0/1/2 +{GC.CollectionCount(0) - _summaryGen0}/+{GC.CollectionCount(1) - _summaryGen1}/+{GC.CollectionCount(2) - _summaryGen2}");
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB, {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

<<<<<<< Updated upstream
        _sb.Append($", process alloc {(GC.GetTotalAllocatedBytes() - _summaryAllocStart) / (1024 * 1024)} MiB");
        if (_missingChunkProbes > 0)
            _sb.Append($", locality misses {_missingChunkProbes}");
        if (_physicsSteps > 0)
            _sb.Append($", lone bodies {(double) _loneBodies / _physicsSteps:F1}/substep");
=======
        // LuaM-start
        var seconds = (_timing.RealTime - _summaryStart).TotalSeconds;
        _sb.Append($", {ticks / seconds:F2} TPS");
        var afterMs = _summaryBusy - _summaryInputMs - _summaryEngineMs;
        _sb.Append($"\n  busy ms/tick: input {_summaryInputMs / ticks:F2}, engine {_summaryEngineMs / ticks:F2}, after {afterMs / ticks:F2}");
        if (_summaryOverflows > 0)
            _sb.Append($", incomplete profiles {_summaryOverflows}");
        if (_summaryOverflows == 0 && _prof.GetStringIdx("Systems") is { } idSystems
            && _summaryTotals.TryGetValue(idSystems, out var systems) && systems.Count == ticks)
            _sb.Append($", engine outside Systems {(_summaryEngineMs - systems.Time * 1000) / ticks:F2}");
        AppendPhases(_summaryTotals, ticks);
        AppendSamples(_summaryLone, _summaryParse);
        AppendPhysics();
        // LuaM-end
>>>>>>> Stashed changes

        _sorted.Clear();
        _sorted.AddRange(_summaryTotals);
        _sorted.Sort((a, b) => b.Value.Time.CompareTo(a.Value.Time));
        for (var i = 0; i < _sorted.Count && i < _top; i++)
        {
            var (id, entry) = _sorted[i];
            _sb.Append(i == 0 ? "\n  " : " | ");
            _sb.Append($"{entry.Time * 1000 / ticks:F2} ms/tick  {_prof.GetString(id)}");
            if (entry.Alloc > 1024 * 1024)
                _sb.Append($"  alloc {entry.Alloc / (1024 * 1024)} MB");
        }

        Log.Info(_sb.ToString());
        ResetSummary();
    }

    // LuaM-start
    private void Report(TimeSpan total)
    {
        var systems = Stopwatch.GetElapsedTime(_tickStart, _tickEnd);
        var state = total - systems - _tickInput;
        // LuaM-end
        var pause = GC.GetTotalPauseDuration() - _pauseStart;

        _sb.Clear();
        _sb.Append($"Slow tick {_timing.CurTick.Value - 1}: {total.TotalMilliseconds:F0} ms");
        _sb.Append($" (tick {systems.TotalMilliseconds:F0}, after tick {state.TotalMilliseconds:F0}, input {_tickInput.TotalMilliseconds:F0})");
        _sb.Append($", GC pause {pause.TotalMilliseconds:F0} ms");
        _sb.Append($" gen0/1/2 +{GC.CollectionCount(0) - _gen0}/+{GC.CollectionCount(1) - _gen1}/+{GC.CollectionCount(2) - _gen2}");
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");
        _sb.Append($", {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

        AppendPhysics();
        AppendProfile();
        Log.Warning(_sb.ToString());
    }

    // LuaM-start
    private void AppendPhases(Dictionary<int, Entry> totals, int ticks)
    {
        if (totals.Count == 0)
            return;

        AppendGroup("engine", EnginePhases);
        AppendGroup("PVS", PvsPhases);
        AppendGroup("physics", PhysicsPhases);
        AppendGroup("maps", MapPhases);

        void AppendGroup(string label, string[] names)
        {
            var first = true;
            foreach (var name in names)
            {
                if (_prof.GetStringIdx(name) is not { } id || !totals.TryGetValue(id, out var entry))
                    continue;

                if (first)
                    _sb.Append($"\n  {label} inclusive ms/tick:");
                first = false;
                _sb.Append($" {name}={entry.Time * 1000 / ticks:F2}");
            }
        }
    }
    // LuaM-end

    private void AppendPhysics()
    {
        _awakeByParent.Clear();
        var paused = 0;
        var weld = 0;
        var distance = 0;
        var otherJoints = 0;
        // LuaM-start
        var candidates = 0;
        var contactEnds = 0;
        var maxContacts = 0;
        var busiest = EntityUid.Invalid;
        foreach (var (uid, body, xform) in _physics.AwakeBodies)
        {
            if (!TryComp(uid, out MetaDataComponent? meta))
                continue;

            if (meta.EntityPaused)
                paused++;

            // Same initial eligibility as BuildIslands. Contact counts are endpoints, not unique pairs.
            if (xform.MapUid != null && (!meta.EntityPaused || body.IgnorePaused)
                && body.CanCollide && body.BodyType != BodyType.Static)
            {
                candidates++;
                contactEnds += body.ContactCount;
                if (body.ContactCount > maxContacts)
                {
                    maxContacts = body.ContactCount;
                    busiest = uid;
                }

                var parent = xform.GridUid ?? xform.MapUid.Value;
                CollectionsMarshal.GetValueRefOrAddDefault(_awakeByParent, parent, out _)++;
            }
            // LuaM-end

            if (!TryComp<JointComponent>(uid, out var joints))
                continue;

            foreach (var joint in joints.GetJoints.Values)
            {
                switch (joint.JointType)
                {
                    case JointType.Weld:
                        weld++;
                        break;
                    case JointType.Distance:
                        distance++;
                        break;
                    default:
                        otherJoints++;
                        break;
                }
            }
        }

        _sb.Append($"\n  awake bodies {_physics.AwakeBodies.Count} (paused {paused}, joints weld {weld} distance {distance} other {otherJoints})");
        // LuaM-start
        _sb.Append($", snapshot: island candidates {candidates}, contact ends {contactEnds}");
        if (maxContacts > 0)
            _sb.Append($", max {maxContacts} on {ToPrettyString(busiest)}");
        _sb.Append(", candidates by parent");
        // LuaM-end
        _awakeSorted.Clear();
        _awakeSorted.AddRange(_awakeByParent);
        _awakeSorted.Sort((a, b) => b.Value.CompareTo(a.Value));
        for (var i = 0; i < _awakeSorted.Count && i < 3; i++)
        {
            var (parent, count) = _awakeSorted[i];
            _sb.Append($", {count} on {(Exists(parent) ? ToPrettyString(parent) : "nullspace")}");
        }
    }

    private void AppendProfile()
    {
        if (!_prof.IsEnabled) // LuaM
            return;

        var buffer = _prof.Buffer;
        // LuaM-start
        var end = _logEnd ?? buffer.LogWriteOffset;
        var start = Math.Max(_logStart, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
        Samples lone = default, parse = default;

        _totals.Clear();
        Accumulate(_totals, start, end, ref lone, ref parse);
        AppendSamples(lone, parse);
        // LuaM-end
        AppendPhases(_totals, 1); // LuaM

        _sorted.Clear();
        _sorted.AddRange(_totals);
        _sorted.Sort((a, b) => b.Value.Time.CompareTo(a.Value.Time));

        if (start > _logStart)
            _sb.Append($"\n  profiler buffer overflowed, only the last {Math.Max(0, end - start)} entries; raise prof.buffer_size");

        for (var i = 0; i < _sorted.Count && i < _top; i++)
        {
            var (id, entry) = _sorted[i];
            _sb.Append(i == 0 ? "\n  " : " | ");
            _sb.Append($"{entry.Time * 1000:F1} ms  {_prof.GetString(id)}");
            if (entry.Count > 1)
                _sb.Append($" x{entry.Count}");
            if (entry.Alloc > 1024 * 1024)
                _sb.Append($"  alloc {entry.Alloc / (1024 * 1024)} MB");
        }
    }

    // LuaM-start
    private struct Samples
    {
        public long Sum;
        public long Max;
        public int Count;

        public void Add(long value)
        {
            Count++;
            Sum += value;
            Max = Math.Max(Max, value);
        }
    }

    private void AppendSamples(Samples lone, Samples parse)
    {
        if (lone.Count > 0)
            _sb.Append($"\n  Lone island bodies: avg {(double) lone.Sum / lone.Count:F1}, max {lone.Max}, substeps {lone.Count}");
        if (parse.Count > 0)
            _sb.Append($"\n  Bluespace background YAML: {parse.Count} files, avg {parse.Sum / 1000d / parse.Count:F2} ms, max {parse.Max / 1000d:F2} ms (outside tick)");
    }

    private void Accumulate(Dictionary<int, Entry> totals, long start, long end, ref Samples lone, ref Samples parse)
    {
        var loneId = _prof.GetStringIdx("Lone island bodies");
        var parseId = _prof.GetStringIdx("Bluespace parse us");
        // LuaM-end
        var buffer = _prof.Buffer;
        for (var i = start; i < end; i++)
        {
            ref var log = ref buffer.Log(i);
            ProfValue value;
            int id;
            switch (log.Type)
            {
                case ProfLogType.Value:
                    value = log.Value.Value;
                    id = log.Value.StringId;
                    break;
                case ProfLogType.GroupEnd when log.GroupEnd.StartIndex >= start:
                    value = log.GroupEnd.Value;
                    id = log.GroupEnd.StringId;
                    break;
                default:
                    continue;
            }

            // LuaM-start
            if (value.Type == ProfValueType.Int32 && id == loneId)
                lone.Add(value.Int32);
            else if (value.Type == ProfValueType.Int64 && id == parseId)
                parse.Add(value.Int64);
            // LuaM-end
            if (value.Type != ProfValueType.TimeAllocSample)
            {
                if (value.Type == ProfValueType.Int32 && ReferenceEquals(totals, _summaryTotals))
                {
                    switch (_prof.GetString(id))
                    {
                        case "Lone island bodies":
                            _loneBodies += value.Int32;
                            _physicsSteps++;
                            break;
                        case "Locality missing chunk probes":
                            _missingChunkProbes += value.Int32;
                            break;
                    }
                }
                continue;
            }

            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(totals, id, out _);
            entry.Time += value.TimeAllocSample.Time;
            entry.Alloc += value.TimeAllocSample.Alloc;
            entry.Count++;
        }
    }

    private struct Entry
    {
        public double Time;
        public long Alloc;
        public int Count;
    }
}
