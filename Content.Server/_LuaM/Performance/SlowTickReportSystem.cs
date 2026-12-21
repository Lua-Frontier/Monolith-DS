using Stopwatch = System.Diagnostics.Stopwatch;
using System.Runtime; // LuaM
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
/// where the time went (systems, game state, input), GC pauses, main-thread JIT and the slowest profiler entries of that tick.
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
    private readonly record struct GcPeak(TimeSpan Pause, uint Tick, double BusyMs,
        int Gen0, int Gen1, int Gen2, long? PromotedBytes);

    private TimeSpan _tickPause;
    private long? _tickPromotedBytes;
    private int _tickGen0;
    private int _tickGen1;
    private int _tickGen2;
    private TimeSpan _jitStart;
    private long _jitMethodsStart;
    private TimeSpan _tickJit;
    private long _tickJitMethods;
    private TimeSpan _lastFrame = TimeSpan.MinValue;
    private TimeSpan _pendingInput;
    private long? _logEnd;
    private InputProfile _pendingPhases;
    private InputProfile _tickPhases;
    private InputProfile _summaryPhases;
    private readonly Dictionary<int, Samples> _physicsSamples = new();
    private readonly Dictionary<int, Samples> _summaryPhysics = new();
    private static readonly string[] PhysicsCounters =
    [
        "Awake bodies", "Moving grids", "Piloted shuttles", "Connected islands", "Largest island", "Solver contacts"
    ];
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
    private GcPeak _summaryGcPeak;
    private int _summaryGcOverBudget;
    private TimeSpan _summaryJit;
    private TimeSpan _summaryMaxJit;
    private long _summaryJitMethods;
    private double _summaryInputMs;
    private double _summaryEngineMs;
    private int _summaryOverflows;
    private static readonly string[] EnginePhases =
    [
        "Server CVars", "Server commands", "Server timers", "Server tasks", "Entity network dispatch", // LuaM
        "Systems", "Events", "QueueDel", "ComponentCull", "Server PostEngine", "Server EUI", "Server votes", "Server state",
        "Server encryption wait" // LuaM
    ];
    private static readonly string[] PvsPhases =
    [
        "PVS sync", "PVS full", "PVS sessions", "PVS evict", "PVS prepare", "PVS visible", "PVS chunks",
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
    private long _missingChunkProbes;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, PerformanceCVars.SlowTickThresholdMs, v =>
        {
            _thresholdSeconds = v / 1000.0;
            if (_thresholdSeconds <= 0)
                _started = false; // LuaM: a disabled interval must not be reported after re-enabling.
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
        // Catch-up ticks can run back-to-back without a FramePreEngine boundary.
        if (_started && _frameStart == 0)
            FinishTickSample();

        CaptureInput();
        if (_started)
        {
            var busy = _tickInput + Stopwatch.GetElapsedTime(_tickStart, _frameStart > _tickEnd ? _frameStart : now);
            if (_summaryPeriod > TimeSpan.Zero)
                AddToSummary(busy);
            if (busy.TotalSeconds >= _thresholdSeconds)
                Report(busy);
        }

        _tickPhases = _pendingPhases;
        _pendingPhases = default;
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
        // LuaM-start
        // Start after formatting the previous report. Input has already run for this frame.
        _jitStart = JitInfo.GetCompilationTime(currentThread: true);
        _jitMethodsStart = JitInfo.GetCompiledMethodCount(currentThread: true);
        // LuaM-end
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
                if (log.GroupEnd.StartIndex >= start)
                    _pendingPhases.Capture(_prof, log.GroupEnd.StartIndex, i);
                return;
            }
        }

        // Without profiling, estimate before formatting any reports.
        _pendingInput += _timing.RealTime - frame;
    }

    private void FinishTickSample()
    {
        _tickJit = JitInfo.GetCompilationTime(currentThread: true) - _jitStart;
        _tickJitMethods = JitInfo.GetCompiledMethodCount(currentThread: true) - _jitMethodsStart;
        // The next input or even printing the summary can trigger a collection before Report runs.
        _tickPause = GC.GetTotalPauseDuration() - _pauseStart;
        _tickGen0 = GC.CollectionCount(0) - _gen0;
        _tickGen1 = GC.CollectionCount(1) - _gen1;
        _tickGen2 = GC.CollectionCount(2) - _gen2;
        _tickPromotedBytes = null;

        // A single short-lived generation collection can be attributed to this tick.
        // Never attribute the last GC's survivors to several collections or a background Gen2.
        if (_tickGen0 == 1 && _tickGen2 == 0 && _tickPause > TimeSpan.Zero)
        {
            var info = GC.GetGCMemoryInfo(GCKind.Ephemeral);
            if (info.Generation == _tickGen1 && info.PauseDurations[0] == _tickPause &&
                GC.CollectionCount(0) == _gen0 + 1)
                _tickPromotedBytes = info.PromotedBytes;
        }
    }

    private void AppendGcPeak()
    {
        var peak = _summaryGcPeak;
        _sb.Append($", GC tick max {peak.Pause.TotalMilliseconds:F2} ms, GC over budget {_summaryGcOverBudget} ticks");
        if (peak.Pause == TimeSpan.Zero)
            return;

        _sb.Append($" (peak tick {peak.Tick}, busy {peak.BusyMs:F2} ms, gen0/1/2 +{peak.Gen0}/+{peak.Gen1}/+{peak.Gen2}");
        if (peak.PromotedBytes is { } bytes)
            _sb.Append($", promoted {bytes / 1048576d:F2} MiB");
        _sb.Append(')');
    }

    private void AppendJit(TimeSpan time, long methods)
    {
        _sb.Append($", JIT main (tick+after) {time.TotalMilliseconds:F2} ms, {methods} compilations");
    }

    public void FramePreEngine()
    {
        if (_timing.Paused || _thresholdSeconds <= 0)
        {
            _started = false;
            _pendingInput = TimeSpan.Zero;
            _pendingPhases = default;
            return;
        }

        if (_started && _frameStart == 0)
        {
            // Freeze the sample before idle frames and the next frame's input.
            _frameStart = Stopwatch.GetTimestamp();
            FinishTickSample();
            _logEnd = _prof.Buffer.LogWriteOffset;
        }

        CaptureInput();
    }
    // LuaM-end

    private void ResetSummary(long? allocationBoundary = null) // LuaM
    {
        _summaryTotals.Clear();
        _summaryPhysics.Clear(); // LuaM
        _summaryParse = default; // LuaM
        _summaryPhases = default; // LuaM
        _summaryStart = _timing.RealTime;
        _summaryTicks = 0;
        _summaryBusy = 0;
        // LuaM-start
        _summaryGcPeak = default;
        _summaryGcOverBudget = 0;
        _summaryJit = _summaryMaxJit = TimeSpan.Zero;
        _summaryJitMethods = 0;
        // LuaM-end
        _summaryInputMs = _summaryEngineMs = 0; // LuaM
        _summaryOverflows = 0; // LuaM
        _summaryMaxBusy = 0;
        _summaryOverBudget = 0;
        _summaryAllocStart = allocationBoundary ?? GC.GetTotalAllocatedBytes(precise: true); // LuaM
        _missingChunkProbes = 0;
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
        // LuaM-start
        if (_tickPause > _summaryGcPeak.Pause)
            _summaryGcPeak = new(_tickPause, _timing.CurTick.Value - 1, ms, _tickGen0, _tickGen1, _tickGen2, _tickPromotedBytes);
        if (_tickPause > _timing.TickPeriod)
            _summaryGcOverBudget++;
        _summaryJit += _tickJit;
        _summaryJitMethods += _tickJitMethods;
        if (_tickJit > _summaryMaxJit)
            _summaryMaxJit = _tickJit;
        // LuaM-end
        _summaryInputMs += _tickInput.TotalMilliseconds; // LuaM
        _summaryPhases.Add(_tickPhases); // LuaM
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
            Accumulate(_summaryTotals, start, _logEnd ?? buffer.LogWriteOffset, _summaryPhysics, ref _summaryParse);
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
        // LuaM-start
        AppendGcPeak();
        AppendJit(_summaryJit, _summaryJitMethods);
        _sb.Append($", JIT max {_summaryMaxJit.TotalMilliseconds:F2} ms/tick");
        // LuaM-end
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB, {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

        // LuaM-start
        // Sample once per summary, never per tick. The approximate counter can stay flat across intervals.
        var allocationBoundary = GC.GetTotalAllocatedBytes(precise: true);
        if (allocationBoundary >= _summaryAllocStart)
            _sb.Append($", process alloc {(allocationBoundary - _summaryAllocStart) / (1024 * 1024)} MiB");
        else
            _sb.Append(", process alloc unavailable (counter decreased)");
        // LuaM-end
        if (_missingChunkProbes > 0)
            _sb.Append($", locality misses {_missingChunkProbes}");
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
        _summaryPhases.Append(_sb, ticks);
        AppendSamples(_summaryPhysics, _summaryParse);
        AppendPhysics();
        // LuaM-end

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
        ResetSummary(allocationBoundary); // LuaM
    }

    // LuaM-start
    private void Report(TimeSpan total)
    {
        var systems = Stopwatch.GetElapsedTime(_tickStart, _tickEnd);
        var state = total - systems - _tickInput;
        // LuaM-end

        _sb.Clear();
        _sb.Append($"Slow tick {_timing.CurTick.Value - 1}: {total.TotalMilliseconds:F0} ms");
        _sb.Append($" (tick {systems.TotalMilliseconds:F0}, after tick {state.TotalMilliseconds:F0}, input {_tickInput.TotalMilliseconds:F0})");
        // LuaM-start
        _sb.Append($", GC pause {_tickPause.TotalMilliseconds:F0} ms");
        _sb.Append($" gen0/1/2 +{_tickGen0}/+{_tickGen1}/+{_tickGen2}");
        if (_tickPromotedBytes is { } bytes)
            _sb.Append($", promoted {bytes / 1048576d:F2} MiB");
        AppendJit(_tickJit, _tickJitMethods);
        // LuaM-end
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");
        _sb.Append($", {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

        _tickPhases.Append(_sb, 1); // LuaM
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
        Samples parse = default;

        _totals.Clear();
        _physicsSamples.Clear();
        Accumulate(_totals, start, end, _physicsSamples, ref parse);
        AppendSamples(_physicsSamples, parse);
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
    // Frame input precedes the simulation profiler range. Carry it to the next tick exactly once.
    internal struct InputProfile
    {
        public int Frames;
        public double ConsoleMs;
        public double PacketsMs;
        public double TasksMs;
        public double PostMs;
        public long Messages;
        public long DataMessages;
        public long Callbacks;

        public void Capture(ProfManager prof, long start, long end)
        {
            Frames++;
            var buffer = prof.Buffer;
            for (var i = end - 1; i > start; i--)
            {
                ref var log = ref buffer.Log(i);
                if (log.Type == ProfLogType.Value && log.Value.Value.Type == ProfValueType.Int32)
                {
                    var count = log.Value.Value.Int32;
                    switch (prof.GetString(log.Value.StringId))
                    {
                        case "Count Processed": Messages += count; break;
                        case "Count Data Processed": DataMessages += count; break;
                        case "Input callbacks": Callbacks += count; break;
                    }
                }

                if (log.Type != ProfLogType.GroupEnd || log.GroupEnd.StartIndex <= start ||
                    log.GroupEnd.Value.Type != ProfValueType.TimeAllocSample)
                    continue;

                var ms = log.GroupEnd.Value.TimeAllocSample.Time * 1000d;
                switch (prof.GetString(log.GroupEnd.StringId))
                {
                    case "Input console": ConsoleMs += ms; break;
                    case "Input packets":
                        PacketsMs += ms;
                        continue; // NetManager writes message counts inside this group.
                    case "Input tasks": TasksMs += ms; break;
                    case "Input post engine": PostMs += ms; break;
                }

                i = log.GroupEnd.StartIndex;
            }
        }

        public void Add(in InputProfile other)
        {
            Frames += other.Frames;
            ConsoleMs += other.ConsoleMs;
            PacketsMs += other.PacketsMs;
            TasksMs += other.TasksMs;
            PostMs += other.PostMs;
            Messages += other.Messages;
            DataMessages += other.DataMessages;
            Callbacks += other.Callbacks;
        }

        public readonly void Append(StringBuilder sb, int ticks)
        {
            if (Frames == 0)
                return;

            sb.Append($"\n  Input ms/tick: console={ConsoleMs / ticks:F2} packets={PacketsMs / ticks:F2}");
            sb.Append($" tasks={TasksMs / ticks:F2} post={PostMs / ticks:F2}");
            sb.Append($", totals: frames {Frames}, messages {Messages} (data {DataMessages}), callbacks {Callbacks}");
        }
    }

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

    private void AppendSamples(Dictionary<int, Samples> physics, Samples parse)
    {
        var first = true;
        foreach (var name in PhysicsCounters)
        {
            if (_prof.GetStringIdx(name) is not { } id || !physics.TryGetValue(id, out var sample))
                continue;

            if (first)
                _sb.Append("\n  Physics counts (avg/max per sample):");
            first = false;
            _sb.Append($" {name}={(double) sample.Sum / sample.Count:F1}/{sample.Max}");
        }

        if (_prof.GetStringIdx("Lone island bodies") is { } loneId && physics.TryGetValue(loneId, out var lone))
            _sb.Append($"\n  Lone island bodies: avg {(double) lone.Sum / lone.Count:F1}, max {lone.Max}, substeps {lone.Count}");
        if (parse.Count > 0)
            _sb.Append($"\n  Bluespace background YAML: {parse.Count} files, avg {parse.Sum / 1000d / parse.Count:F2} ms, max {parse.Max / 1000d:F2} ms (outside tick)");
    }

    private void Accumulate(Dictionary<int, Entry> totals, long start, long end, Dictionary<int, Samples> physics, ref Samples parse)
    {
        var localityId = ReferenceEquals(totals, _summaryTotals)
            ? _prof.GetStringIdx("Locality missing chunk probes")
            : null;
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
            if (value.Type == ProfValueType.Int32)
            {
                if (id == localityId)
                    _missingChunkProbes += value.Int32;
                else
                    CollectionsMarshal.GetValueRefOrAddDefault(physics, id, out _).Add(value.Int32);
            }
            else if (value.Type == ProfValueType.Int64 && id == parseId)
                parse.Add(value.Int64);
            // LuaM-end
            if (value.Type != ProfValueType.TimeAllocSample)
                continue;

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
