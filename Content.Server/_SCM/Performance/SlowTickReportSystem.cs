using Stopwatch = System.Diagnostics.Stopwatch;
using System.Runtime; // SCM
using System.Runtime.InteropServices;
using System.Text;
using System.Linq; // SCM
using Content.Shared._SCM.Performance;
using Content.Shared._SCM.CCVar; // SCM
// SCM-start
using Content.Server.Worldgen.Systems;
using Content.Server.Worldgen.Systems.GC;
using Content.Shared.CCVar;
using Content.Shared._WG.CCVar;
using Content.Shared.GameTicking;
using Robust.Shared.Replays;
using Robust.Shared.Threading;
// SCM-end
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics.Joints;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Profiling;
using Robust.Shared.Network; // SCM
using Robust.Shared.Timing;

namespace Content.Server._SCM.Performance;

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
    [Dependency] private IParallelManager _parallel = default!; // SCM
    [Dependency] private INetManager _net = default!; // SCM
    [Dependency] private IReplayRecordingManager _replays = default!; // SCM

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
    // SCM-start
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
    // SCM-end
    private long _logStart;
    private TimeSpan _pauseStart;
    private int _gen0;
    private int _gen1;
    private int _gen2;

    private readonly Dictionary<int, Entry> _summaryTotals = new();
    private TimeSpan _summaryPeriod;
    private TimeSpan _summaryStart;
    private int _summaryTicks;
    // SCM-start
    private GcPeak _summaryGcPeak;
    private TimeSpan _summaryCpuStart;
    private (long CpuNs, long WaitNs)? _summaryScheduler;
    private int _summaryThread;
    private NetworkStats _summaryNetwork;
    private int _summaryGcOverBudget;
    private TimeSpan _summaryJit;
    private TimeSpan _summaryMaxJit;
    private long _summaryJitMethods;
    private double _summaryInputMs;
    private double _summaryEngineMs;
    private int _summaryOverflows;
    private static readonly string[] EnginePhases =
    [
        "Server CVars", "Server commands", "Server timers", "Server tasks", "Entity network dispatch", // SCM
        "Systems", "Events", "QueueDel", "ComponentCull", "Server PostEngine", "Server EUI", "Server votes", "Server state",
        "Server encryption wait" // SCM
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
    // SCM-end
    private double _summaryBusy;
    private double _summaryMaxBusy;
    private int _summaryOverBudget;
    private TimeSpan _summaryPauseStart;
    private int _summaryGen0;
    private int _summaryGen1;
    private int _summaryGen2;
    private long _summaryAllocStart;
    private long _missingChunkProbes;

    // SCM-start
    private string? LastSummary { get; set; }
    private TimeSpan _summaryEnd;
    private bool _resumeSummary;
    private readonly int[] _busyMilliseconds = new int[502]; // Whole-ms upper bounds, final bin is over 500 ms.

    // Keep numbers only for ordinary budget misses. Only the warning path builds full reports.
    private const int HistoryCapacity = 2048;
    internal const int WarningCapacity = 8;
    private readonly Queue<(TimeSpan Time, string Text)> _warnings = new(WarningCapacity);
    private readonly Queue<TickCost> _recent = new(HistoryCapacity);
    private TickCost _cost;

    private struct TickCost
    {
        public TimeSpan Time;
        public uint Tick;
        public double Busy, Input, Engine, Pause, Jit;
        public bool Profiled, Incomplete;
        public double Physics, QueueDel, State, PvsSync, Serialize, Peak;
        public string? PeakName;

        public void Add(string name, double ms, bool value)
        {
            switch (name)
            {
                case "PhysicsSystem": Physics += ms; break;
                case "QueueDel": QueueDel += ms; break;
                case "Server state": State += ms; break;
                case "PVS sync": PvsSync += ms; break;
                case "PVS serialize": Serialize += ms; break;
            }

            // EntitySystemManager writes one Value per Update. Omit enclosing groups such as Systems.
            if (value && ms > Peak && (name.EndsWith("System", StringComparison.Ordinal) ||
                                      name.EndsWith("Controller", StringComparison.Ordinal)))
            {
                Peak = ms;
                PeakName = name;
            }
        }
    }

    private void ClearHistory()
    {
        LastSummary = null;
        _recent.Clear();
        _warnings.Clear();
    }

    public string ReadWarning(int number)
    {
        if (number < 1 || number > _warnings.Count)
            return $"Доступно подробных отчётов: {_warnings.Count}. Порог {_thresholdSeconds * 1000:F0} мс. Превышения бюджета: scm_slowtick recent";

        var (time, text) = _warnings.ElementAt(_warnings.Count - number);
        return $"Отчёт {number} из {_warnings.Count}, {(_timing.RealTime - time).TotalSeconds:F1} с назад.\n{text}";
    }

    public string ReadHistory(bool worst, int count)
    {
        if (_thresholdSeconds <= 0)
            return "Сбор отключён. Проверьте scm.slow_tick.threshold_ms.";

        var now = _timing.RealTime;
        var cutoff = now - TimeSpan.FromMinutes(1);
        // Bound temporary storage even if the whole minute was over budget.
        var top = new PriorityQueue<TickCost, double>(count);
        foreach (var sample in _recent)
        {
            if (sample.Time < cutoff)
                continue;

            var priority = worst ? sample.Busy : sample.Time.TotalSeconds;
            if (top.Count < count)
                top.Enqueue(sample, priority);
            else
                top.EnqueueDequeue(sample, priority);
        }

        if (top.Count == 0)
            return "За последние 60 с превышений бюджета не записано.";

        var sb = new StringBuilder();
        sb.Append($"Превышения бюджета за последние 60 с (до {HistoryCapacity} записей). Время в мс. Вложенные фазы не суммировать.");
        foreach (var (t, _) in top.UnorderedItems.OrderByDescending(item => item.Priority))
        {
            sb.Append($"\n#{t.Tick} {(now - t.Time).TotalSeconds:F1} с назад: busy {t.Busy:F1}, input {t.Input:F1}, engine {t.Engine:F1}, after {t.Busy - t.Engine - t.Input:F1}, GC {t.Pause:F1}, JIT {t.Jit:F1}");
            if (!t.Profiled)
                continue;
            if (t.Incomplete)
                sb.Append(" (неполный профиль)");
            sb.Append($"\n  Physics {t.Physics:F1}, QueueDel {t.QueueDel:F1}, Server state {t.State:F1}, PVS sync {t.PvsSync:F1}, serialize {t.Serialize:F1}");
            if (t.PeakName != null)
                sb.Append($", max {t.PeakName} {t.Peak:F1}");
        }
        return sb.ToString();
    }

    private string BusyPercentile(int percentile)
    {
        var target = (int) Math.Ceiling(_summaryTicks * (percentile / 100d));
        for (var i = 0; i < _busyMilliseconds.Length - 1; i++)
        {
            target -= _busyMilliseconds[i];
            if (target <= 0)
                return i.ToString();
        }

        return ">500";
    }

    internal bool ProductionPresetRead { get; set; }

    // ProcessorCount is fixed at startup. The host can narrow the process mask later.
    private static string ReadAffinity()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
            return "n/a";

        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var mask = (nuint) process.ProcessorAffinity;
            return mask == 0 ? "n/a" : $"{System.Numerics.BitOperations.PopCount(mask)} (0x{mask:X})";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return "n/a";
        }
    }

    public string ReadConfig()
    {
        System.Threading.ThreadPool.GetMaxThreads(out var maxWorkers, out _);
        System.Threading.ThreadPool.GetMinThreads(out var minWorkers, out _);
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var gc = GC.GetConfigurationVariables();
        gc.TryGetValue("GCDynamicAdaptationMode", out var adaptation);
        gc.TryGetValue("ConcurrentGC", out var concurrent);
        return $"config.preset_production={_cfg.GetCVar(CCVars.ConfigPresetProduction)}, production.toml read at startup={ProductionPresetRead}, " +
                     $"tickrate {_timing.TickRate}, budget {_timing.TickPeriod.TotalMilliseconds:F2} ms, " +
                     $"game.time_scale={_timing.TimeScale}, adjusted period {_timing.CalcAdjustedTickPeriod().TotalMilliseconds:F2} ms.\n" +
                     $".NET {Environment.Version}, logical CPUs (.NET) {Environment.ProcessorCount}, process affinity {ReadAffinity()}, " +
                     $"parallel limit {_parallel.ParallelProcessCount} (thread.parallel_count={_cfg.GetCVar(CVars.ThreadParallelCount)}), workers min/max {minWorkers}/{maxWorkers}.\n" +
                     $"Server GC {GCSettings.IsServerGC}, latency {GCSettings.LatencyMode}, concurrent {concurrent ?? "?"}, DATAS {adaptation ?? "?"}, GC memory budget {memory / (1024 * 1024)} MiB. " +
                     $"DB config {_cfg.GetCVar(CCVars.DatabaseEngine)}, sync {_cfg.GetCVar(CCVars.DatabaseSynchronous)}, replay recording {_replays.IsRecording}.\n" +
                     $"Profiler {_prof.IsEnabled}, warning {_thresholdSeconds * 1000:F0} ms, summary {_summaryPeriod.TotalSeconds:F0} s. " +
                     $"PVS {_cfg.GetCVar(CVars.NetPVS)}, range {_cfg.GetCVar(CVars.NetMaxUpdateRange)}, priority {_cfg.GetCVar(CVars.NetPvsPriorityRange)}, detail {_cfg.GetCVar(CVars.NetPvsDetailRange)}, " +
                     $"compression {_cfg.GetCVar(CVars.NetPvsCompressLevel)}, late msg log {_cfg.GetCVar(CVars.NetLogLateMsg)}, " +
                     $"async {_cfg.GetCVar(CVars.NetPvsAsync)}, full states {_cfg.GetCVar<int>("net.pvs_full_states_per_tick")}/tick.\n" +
                     $"Physics minimum {_cfg.GetCVar(CVars.TargetMinimumTickrate)} Hz, iterations pos/vel {_cfg.GetCVar(CVars.PositionIterations)}/{_cfg.GetCVar(CVars.VelocityIterations)}, sleep {_cfg.GetCVar(CVars.TimeToSleep)} s, space wind {_cfg.GetCVar(CCVars.SpaceWind)}. " +
                     $"NPC max updates {_cfg.GetCVar(CCVars.NPCMaxUpdates)}, pause outside range {_cfg.GetCVar(CCVars.NPCPauseWhenNoPlayersInRange)}.\n" +
                     $"Planet preload {_cfg.GetCVar(PlanetCVars.Preload)}, radius {_cfg.GetCVar(PlanetCVars.Radius)}, range limited {_cfg.GetCVar(PlanetCVars.PvsRangeLimited)}, off-planet dormancy {_cfg.GetCVar(SCMCVars.OffPlanetDormancy)}.\n" +
                     $"Budgets (ms): chunks {_cfg.GetCVar(PerformanceCVars.ChunkLoadBudgetMs)}, debris {_cfg.GetCVar(PerformanceCVars.DebrisDeleteBudgetMs)}, " +
                     $"entgc {_cfg.GetCVar(CCVars.GCMaximumTimeMs)}, map init/delete {_cfg.GetCVar(PerformanceCVars.MapInitBudgetMs)}/{_cfg.GetCVar(PerformanceCVars.MapDeletionBudgetMs)}, " +
                     $"planet preload/generation {_cfg.GetCVar(PlanetCVars.PreloadBudget)}/{_cfg.GetCVar(PlanetCVars.GenerationBudget)}.";
    }

    public string ReadSummary()
    {
        if (_thresholdSeconds <= 0 || _summaryPeriod <= TimeSpan.Zero)
            return "Сводка отключена. Проверьте scm.slow_tick.threshold_ms и scm.slow_tick.summary_minutes.";

        var status = ReadConfig();
        if (LastSummary == null)
            return $"{status}\nИдёт сбор первой сводки за {_summaryPeriod.TotalSeconds:F0} с. Собрано тиков: {_summaryTicks}.";

        return $"{status}\nПоследняя сводка завершена {(_timing.RealTime - _summaryEnd).TotalSeconds:F0} с назад.\n{LastSummary}";
    }
    // SCM-end

    public override void Initialize()
    {
        base.Initialize();

        // SCM-start
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            ClearHistory();
            _started = false;
            _pendingInput = TimeSpan.Zero;
            _pendingPhases = default;
            _resumeSummary = true;
        });
        // SCM-end

        Subs.CVar(_cfg, PerformanceCVars.SlowTickThresholdMs, v =>
        {
            // SCM-start
            if ((_thresholdSeconds > 0) != (v > 0))
            {
                ClearHistory();
                _pendingInput = TimeSpan.Zero;
                _pendingPhases = default;
                ResetSummary();
            }
            // SCM-end
            _thresholdSeconds = v / 1000.0;
            if (_thresholdSeconds <= 0)
                _started = false; // SCM: a disabled interval must not be reported after re-enabling.
            UpdateProfiler();
        }, true);
        Subs.CVar(_cfg, PerformanceCVars.SlowTickTop, v => _top = v, true);
        Subs.CVar(_cfg, PerformanceCVars.SlowTickSummaryMinutes, v =>
        {
            _summaryPeriod = TimeSpan.FromMinutes(Math.Max(0, v));
            LastSummary = null; // SCM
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

        // SCM-start
        if (_resumeSummary)
        {
            ResetSummary();
            _resumeSummary = false;
        }

        var now = Stopwatch.GetTimestamp();
        // Catch-up ticks can run back-to-back without a FramePreEngine boundary.
        if (_started && _frameStart == 0)
            FinishTickSample();

        CaptureInput();
        if (_started)
        {
            var busy = _tickInput + Stopwatch.GetElapsedTime(_tickStart, _frameStart > _tickEnd ? _frameStart : now);
            var overBudget = busy > _timing.TickPeriod;
            _cost = default;
            if (overBudget)
            {
                _cost.Time = _timing.RealTime;
                _cost.Tick = _timing.CurTick.Value - 1;
                _cost.Busy = busy.TotalMilliseconds;
                _cost.Engine = Stopwatch.GetElapsedTime(_tickStart, _tickEnd).TotalMilliseconds;
                _cost.Input = _tickInput.TotalMilliseconds;
                _cost.Pause = _tickPause.TotalMilliseconds;
                _cost.Jit = _tickJit.TotalMilliseconds;
                _cost.Profiled = _prof.IsEnabled && _summaryPeriod > TimeSpan.Zero;
            }
            if (_summaryPeriod > TimeSpan.Zero)
                AddToSummary(busy);
            if (overBudget)
            {
                if (_recent.Count >= HistoryCapacity)
                    _recent.Dequeue();
                _recent.Enqueue(_cost);
            }
            if (busy.TotalSeconds >= _thresholdSeconds)
                Report(busy);
        }

        _tickPhases = _pendingPhases;
        _pendingPhases = default;
        _tickInput = _pendingInput;
        _pendingInput = TimeSpan.Zero;
        _logEnd = null;
        // SCM-end
        _started = true;
        _tickStart = _tickEnd = Stopwatch.GetTimestamp(); // SCM
        _frameStart = 0;
        _logStart = _prof.Buffer.LogWriteOffset;
        _pauseStart = GC.GetTotalPauseDuration();
        _gen0 = GC.CollectionCount(0);
        _gen1 = GC.CollectionCount(1);
        _gen2 = GC.CollectionCount(2);
        // SCM-start
        // Start after formatting the previous report. Input has already run for this frame.
        _jitStart = JitInfo.GetCompilationTime(currentThread: true);
        _jitMethodsStart = JitInfo.GetCompiledMethodCount(currentThread: true);
        // SCM-end
    }

    public void PostEngine()
    {
        if (_started)
            _tickEnd = Stopwatch.GetTimestamp();
    }

    // SCM-start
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
            if (_timing.Paused && !_resumeSummary)
            {
                _resumeSummary = true;
                ClearHistory();
            }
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

    // Linux records runnable delay separately from sleep and locks. Sample only at interval boundaries.
    private static (long CpuNs, long WaitNs)? ReadScheduler()
    {
        if (!OperatingSystem.IsLinux())
            return null;

        try
        {
            return ParseScheduler(System.IO.File.ReadAllText("/proc/thread-self/schedstat"));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static (long CpuNs, long WaitNs)? ParseScheduler(string text)
    {
        var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 3 || !long.TryParse(fields[0], out var cpu) || cpu <= 0 ||
            !long.TryParse(fields[1], out var wait) || wait < 0 || !long.TryParse(fields[2], out var slices) || slices < 0)
            return null;

        return (cpu, wait);
    }
    // SCM-end

    private void ResetSummary(long? allocationBoundary = null) // SCM
    {
        _summaryTotals.Clear();
        _summaryPhysics.Clear(); // SCM
        _summaryParse = default; // SCM
        _summaryPhases = default; // SCM
        _summaryStart = _timing.RealTime;
        _summaryTicks = 0;
        _summaryBusy = 0;
        // SCM-start
        Array.Clear(_busyMilliseconds);
        _summaryCpuStart = Environment.CpuUsage.TotalTime;
        _summaryThread = Environment.CurrentManagedThreadId;
        _summaryScheduler = ReadScheduler();
        _summaryNetwork = _net.Statistics;
        _summaryGcPeak = default;
        _summaryGcOverBudget = 0;
        _summaryJit = _summaryMaxJit = TimeSpan.Zero;
        _summaryJitMethods = 0;
        // SCM-end
        _summaryInputMs = _summaryEngineMs = 0; // SCM
        _summaryOverflows = 0; // SCM
        _summaryMaxBusy = 0;
        _summaryOverBudget = 0;
        _summaryAllocStart = allocationBoundary ?? GC.GetTotalAllocatedBytes(precise: true); // SCM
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
    private void AddToSummary(TimeSpan busy) // SCM
    {
        var ms = busy.TotalMilliseconds;

        _summaryTicks++;
        _summaryBusy += ms;
        // SCM-start
        _busyMilliseconds[(int) Math.Clamp(Math.Ceiling(ms), 0, _busyMilliseconds.Length - 1)]++;
        if (_tickPause > _summaryGcPeak.Pause)
            _summaryGcPeak = new(_tickPause, _timing.CurTick.Value - 1, ms, _tickGen0, _tickGen1, _tickGen2, _tickPromotedBytes);
        if (_tickPause > _timing.TickPeriod)
            _summaryGcOverBudget++;
        _summaryJit += _tickJit;
        _summaryJitMethods += _tickJitMethods;
        if (_tickJit > _summaryMaxJit)
            _summaryMaxJit = _tickJit;
        // SCM-end
        _summaryInputMs += _tickInput.TotalMilliseconds; // SCM
        _summaryPhases.Add(_tickPhases); // SCM
        _summaryEngineMs += Stopwatch.GetElapsedTime(_tickStart, _tickEnd).TotalMilliseconds; // SCM
        _summaryMaxBusy = Math.Max(_summaryMaxBusy, ms);
        if (busy > _timing.TickPeriod)
            _summaryOverBudget++;

        if (_prof.IsEnabled)
        {
            var buffer = _prof.Buffer;
            // SCM-start
            var start = Math.Max(_logStart, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
            if (start > _logStart)
            {
                _summaryOverflows++;
                _cost.Incomplete = true;
            }
            Accumulate(_summaryTotals, start, _logEnd ?? buffer.LogWriteOffset, _summaryPhysics, ref _summaryParse);
            // SCM-end
        }

        var elapsed = _timing.RealTime - _summaryStart; // SCM
        if (elapsed < _summaryPeriod)
            return;

        var ticks = Math.Max(1, _summaryTicks);
        var pause = GC.GetTotalPauseDuration() - _summaryPauseStart;
        // SCM-start
        var seconds = elapsed.TotalSeconds;
        var cpu = Environment.CpuUsage.TotalTime - _summaryCpuStart;
        var scheduler = _summaryScheduler == null ? null : ReadScheduler();
        // SCM-end
        _sb.Clear();
        _sb.Append($"Tick summary {elapsed.TotalMinutes:F0} min: {_summaryTicks} ticks, busy avg {_summaryBusy / ticks:F1} ms, max {_summaryMaxBusy:F0} ms, "); // SCM
        _sb.Append($"over the {_timing.TickPeriod.TotalMilliseconds:F0} ms budget {_summaryOverBudget} ({100.0 * _summaryOverBudget / ticks:F0}%), ");
        _sb.Append($"load {100.0 * _summaryBusy / elapsed.TotalMilliseconds:F0}%"); // SCM
        _sb.Append($", GC pause {pause.TotalMilliseconds:F0} ms gen0/1/2 +{GC.CollectionCount(0) - _summaryGen0}/+{GC.CollectionCount(1) - _summaryGen1}/+{GC.CollectionCount(2) - _summaryGen2}");
        // SCM-start
        _sb.Append($", GC paused {100 * pause.TotalSeconds / seconds:F2}% of {seconds:F2} s");
        AppendGcPeak();
        AppendJit(_summaryJit, _summaryJitMethods);
        _sb.Append($", JIT max {_summaryMaxJit.TotalMilliseconds:F2} ms/tick");
        // SCM-end
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB, {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

        // SCM-start
        // Sample once per summary, never per tick. The approximate counter can stay flat across intervals.
        var allocationBoundary = GC.GetTotalAllocatedBytes(precise: true);
        if (allocationBoundary >= _summaryAllocStart)
        {
            var allocated = (allocationBoundary - _summaryAllocStart) / (1024.0 * 1024);
            _sb.Append($", process alloc {(long) allocated} MiB ({allocated / seconds:F1} MiB/s)");
        }
        else
            _sb.Append(", process alloc unavailable (counter decreased)");
        // SCM-end
        if (_missingChunkProbes > 0)
            _sb.Append($", locality misses {_missingChunkProbes}");
        // SCM-start
        _sb.Append($", {ticks / seconds:F2} TPS, wall {elapsed.TotalMilliseconds / ticks:F2} ms/tick");
        _sb.Append($", busy p95 {BusyPercentile(95)} ms, p99 {BusyPercentile(99)} ms");
        var network = _net.Statistics;
        _sb.Append($"\n  process CPU avg {cpu.TotalSeconds / seconds:F2} logical CPUs, pool now {System.Threading.ThreadPool.ThreadCount} threads, {System.Threading.ThreadPool.PendingWorkItemCount} pending");
        if (network.SentBytes >= _summaryNetwork.SentBytes && network.ReceivedBytes >= _summaryNetwork.ReceivedBytes)
        {
            _sb.Append($", network out/in {(network.SentBytes - _summaryNetwork.SentBytes) / seconds / 131072:F2}/{(network.ReceivedBytes - _summaryNetwork.ReceivedBytes) / seconds / 131072:F2} Mibit/s");
        }
        _sb.Append($", pending chunks {EntityManager.System<WorldControllerSystem>().PendingLoads}, entgc {EntityManager.System<GCQueueSystem>().PendingCount}");
        if (_summaryThread == Environment.CurrentManagedThreadId && _summaryScheduler is { } from &&
            scheduler is { } to && to.CpuNs >= from.CpuNs && to.WaitNs >= from.WaitNs)
        {
            _sb.Append($"\n  tick thread CPU {(to.CpuNs - from.CpuNs) / 1e6 / ticks:F2} ms/tick");
            // Some kernels return a permanent zero when scheduler delay accounting is disabled.
            if (to.WaitNs > 0)
                _sb.Append($", run queue wait {(to.WaitNs - from.WaitNs) / 1e6 / ticks:F2} ms/tick");
            else
                _sb.Append(", run queue wait unavailable");
        }
        else if (OperatingSystem.IsLinux())
            _sb.Append("\n  tick thread scheduler stats unavailable");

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
        // SCM-end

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

        // SCM-start: Debug admins can read a completed interval without a new world scan.
        LastSummary = _sb.ToString();
        _summaryEnd = _timing.RealTime;
        Log.Info(LastSummary);
        // SCM-end
        ResetSummary(allocationBoundary); // SCM
    }

    // SCM-start
    private void Report(TimeSpan total)
    {
        var systems = Stopwatch.GetElapsedTime(_tickStart, _tickEnd);
        var state = total - systems - _tickInput;
        // SCM-end

        _sb.Clear();
        _sb.Append($"Slow tick {_timing.CurTick.Value - 1}: {total.TotalMilliseconds:F0} ms");
        _sb.Append($" (tick {systems.TotalMilliseconds:F0}, after tick {state.TotalMilliseconds:F0}, input {_tickInput.TotalMilliseconds:F0})");
        // SCM-start
        _sb.Append($", GC pause {_tickPause.TotalMilliseconds:F0} ms");
        _sb.Append($" gen0/1/2 +{_tickGen0}/+{_tickGen1}/+{_tickGen2}");
        if (_tickPromotedBytes is { } bytes)
            _sb.Append($", promoted {bytes / 1048576d:F2} MiB");
        AppendJit(_tickJit, _tickJitMethods);
        // SCM-end
        _sb.Append($", heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");
        _sb.Append($", {EntityManager.EntityCount} entities, {_players.PlayerCount} players");

        _tickPhases.Append(_sb, 1); // SCM
        AppendPhysics();
        AppendProfile();
        // SCM-start: reuse the log text. No live subscriptions or extra scans on console reads.
        var text = _sb.ToString();
        if (_warnings.Count >= WarningCapacity)
            _warnings.Dequeue();
        _warnings.Enqueue((_timing.RealTime, text));
        Log.Warning(text);
        // SCM-end
    }

    // SCM-start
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
    // SCM-end

    private void AppendPhysics()
    {
        _awakeByParent.Clear();
        var paused = 0;
        var weld = 0;
        var distance = 0;
        var otherJoints = 0;
        // SCM-start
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
            // SCM-end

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
        // SCM-start
        _sb.Append($", snapshot: island candidates {candidates}, contact ends {contactEnds}");
        if (maxContacts > 0)
            _sb.Append($", max {maxContacts} on {ToPrettyString(busiest)}");
        _sb.Append(", candidates by parent");
        // SCM-end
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
        if (!_prof.IsEnabled) // SCM
            return;

        var buffer = _prof.Buffer;
        // SCM-start
        var end = _logEnd ?? buffer.LogWriteOffset;
        var start = Math.Max(_logStart, buffer.LogWriteOffset - buffer.LogBuffer.LongLength);
        Samples parse = default;

        _totals.Clear();
        _physicsSamples.Clear();
        Accumulate(_totals, start, end, _physicsSamples, ref parse);
        AppendSamples(_physicsSamples, parse);
        // SCM-end
        AppendPhases(_totals, 1); // SCM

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

    // SCM-start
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
        var capture = _cost.Profiled && ReferenceEquals(totals, _summaryTotals);
        var localityId = ReferenceEquals(totals, _summaryTotals)
            ? _prof.GetStringIdx("Locality missing chunk probes")
            : null;
        var parseId = _prof.GetStringIdx("Bluespace parse us");
        // SCM-end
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

            // SCM-start
            if (value.Type == ProfValueType.Int32)
            {
                if (id == localityId)
                    _missingChunkProbes += value.Int32;
                else
                    CollectionsMarshal.GetValueRefOrAddDefault(physics, id, out _).Add(value.Int32);
            }
            else if (value.Type == ProfValueType.Int64 && id == parseId)
                parse.Add(value.Int64);
            // SCM-end
            if (value.Type != ProfValueType.TimeAllocSample)
                continue;

            if (capture) // SCM
                _cost.Add(_prof.GetString(id), value.TimeAllocSample.Time * 1000d, log.Type == ProfLogType.Value); // SCM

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
