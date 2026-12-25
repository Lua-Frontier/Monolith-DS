/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime;
using System.Text.RegularExpressions;
using Content.Server._LuaM.Performance;
using Content.Shared._LuaM.Performance;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Profiling;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class SlowTickInputTest
{
    // LuaM-start
    private static readonly Regex GcPeakPattern = new(@"GC tick max ([\d.,]+) ms, GC over budget (\d+) ticks");
    private static readonly Regex GcPattern = new(@"GC pause (\d+) ms gen0/1/2 \+(\d+)");
    private static readonly Regex JitPattern = new(@"JIT main \(tick\+after\) ([\d.,]+) ms, (\d+) compilations");

    [TestCase(true)]
    [TestCase(false)]
    public async Task JitMatchesCompletedTickAndSingleTickSummary(bool endsFrame)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var report = server.System<SlowTickReportSystem>();
            var cfg = server.CfgMan;
            var threshold = cfg.GetCVar(PerformanceCVars.SlowTickThresholdMs);
            var period = cfg.GetCVar(PerformanceCVars.SlowTickSummaryMinutes);
            var profile = cfg.GetCVar(PerformanceCVars.SlowTickProfile);
            var level = report.Log.Level;
            var paused = server.Timing.Paused;
            using var output = new StringWriter();
            var logs = new PoolTestLogHandler(null);
            logs.ActivateContext(output);
            report.Log.AddHandler(logs);
            try
            {
                server.Timing.Paused = false;
                report.Log.Level = LogLevel.Info;
                cfg.SetCVar(PerformanceCVars.SlowTickProfile, false);
                cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, 0.00000001f);
                cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, 0.001f);

                // The integration loop does not advance the real frame clock.
                server.Timing.StartFrame();
                var pauseBefore = GC.GetTotalPauseDuration();
                var gen0Before = GC.CollectionCount(0);
                var before = JitInfo.GetCompiledMethodCount(currentThread: true);
                report.PreEngine();
                var start = JitInfo.GetCompiledMethodCount(currentThread: true);
                var startTime = JitInfo.GetCompilationTime(currentThread: true);
                Expression.Lambda<Action>(Expression.Empty()).Compile()();
                var elapsed = JitInfo.GetCompilationTime(currentThread: true) - startTime;
                var inside = JitInfo.GetCompiledMethodCount(currentThread: true) - start;
                if (!endsFrame)
                    GC.Collect(0); // In the catch-up case the collection belongs to this tick.
                report.PostEngine();
                if (endsFrame)
                    report.FramePreEngine();
                else
                    report.PreEngine(); // Catch-up tick in the same frame.

                var upper = JitInfo.GetCompiledMethodCount(currentThread: true) - before;
                var maxPause = GC.GetTotalPauseDuration() - pauseBefore;
                var maxGen0 = GC.CollectionCount(0) - gen0Before;
                if (endsFrame)
                {
                    // Neither compilation nor collection between frames belongs to the finished tick.
                    server.Timing.StartFrame();
                    GC.Collect(0); // Test process only.
                    Expression.Lambda<Func<int>>(Expression.Constant(42)).Compile()();
                    report.FramePreEngine();
                    report.PreEngine();
                }

                var lines = output.ToString().Split('\n');
                var slow = lines.Single(line => line.Contains("Slow tick "));
                var summary = lines.Single(line => line.Contains("Tick summary "));
                var gc = GcPattern.Match(slow);
                Assert.That(gc.Success, Is.True, slow);
                Assert.That(int.Parse(gc.Groups[1].Value), Is.LessThanOrEqualTo(Math.Round(maxPause.TotalMilliseconds)));
                Assert.That(int.Parse(gc.Groups[2].Value), Is.LessThanOrEqualTo(maxGen0));
                var peak = GcPeakPattern.Match(summary);
                Assert.That(peak.Success, Is.True, summary);
                var peakMs = double.Parse(peak.Groups[1].Value);
                Assert.That(peakMs, Is.EqualTo(int.Parse(gc.Groups[1].Value)).Within(0.51));
                Assert.That(peakMs, Is.LessThanOrEqualTo(maxPause.TotalMilliseconds + 0.01));
                if (!endsFrame)
                {
                    Assert.That(int.Parse(gc.Groups[2].Value), Is.Positive);
                    Assert.That(summary, Does.Contain("peak tick "));
                }

                var jit = JitPattern.Match(slow);
                Assert.That(jit.Success, Is.True, slow);
                Assert.That(inside, Is.Positive);
                Assert.That(long.Parse(jit.Groups[2].Value), Is.InRange(inside, upper));
                // The log rounds to hundredths of a millisecond.
                Assert.That(double.Parse(jit.Groups[1].Value), Is.GreaterThanOrEqualTo(elapsed.TotalMilliseconds - 0.01));
                Assert.That(summary, Does.Contain($"{jit.Value}, JIT max {jit.Groups[1].Value} ms/tick"));
            }
            finally
            {
                report.Log.RemoveHandler(logs);
                report.Log.Level = level;
                server.Timing.Paused = paused;
                cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, threshold);
                cfg.SetCVar(PerformanceCVars.SlowTickSummaryMinutes, period);
                cfg.SetCVar(PerformanceCVars.SlowTickProfile, profile);
            }
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task InputFramesIncludePacketCountsAndExcludeNestedTaskWork()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var cfg = server.ResolveDependency<IConfigurationManager>();
            var prof = server.ResolveDependency<ProfManager>();
            var enabled = prof.IsEnabled;
            cfg.SetCVar(CVars.ProfEnabled, true);
            try
            {
                static ProfValue Sample(int ms) => new()
                {
                    Type = ProfValueType.TimeAllocSample,
                    TimeAllocSample = new TimeAndAllocSample { Time = ms / 1000f },
                };

                SlowTickReportSystem.InputProfile pending = default;
                for (var i = 0; i < 2; i++)
                {
                    var start = prof.WriteGroupStart();
                    prof.WriteGroupEnd(prof.WriteGroupStart(), "Input console", Sample(1));
                    var packets = prof.WriteGroupStart();
                    prof.WriteValue("Count Processed", 19);
                    prof.WriteValue("Count Data Processed", 17);
                    prof.WriteGroupEnd(packets, "Input packets", Sample(200));
                    var tasks = prof.WriteGroupStart();
                    prof.WriteValue("Count Processed", 999);
                    prof.WriteGroupEnd(tasks, "Input tasks", Sample(8));
                    prof.WriteValue("Input callbacks", 4);
                    prof.WriteGroupEnd(prof.WriteGroupStart(), "Input post engine", Sample(5));
                    prof.WriteGroupEnd(start, "Input", Sample(214));
                    pending.Capture(prof, start, prof.Buffer.LogWriteOffset - 1);
                }

                SlowTickReportSystem.InputProfile summary = default;
                summary.Add(pending);
                Assert.That(summary.Frames, Is.EqualTo(2));
                Assert.That(summary.PacketsMs, Is.EqualTo(400).Within(0.01));
                Assert.That(summary.TasksMs, Is.EqualTo(16).Within(0.01));
                Assert.That(summary.ConsoleMs, Is.EqualTo(2).Within(0.01));
                Assert.That(summary.PostMs, Is.EqualTo(10).Within(0.01));
                Assert.That(summary.Messages, Is.EqualTo(38));
                Assert.That(summary.DataMessages, Is.EqualTo(34));
                Assert.That(summary.Callbacks, Is.EqualTo(8));
            }
            finally
            {
                cfg.SetCVar(CVars.ProfEnabled, enabled);
            }
        });
        await pair.CleanReturnAsync();
    }
}
