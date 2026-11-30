using Content.Shared._Lua.Performance;
using Prometheus;
using Robust.Server.Player;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Lua.Tick;

public sealed partial class ServerPerfBroadcastSystem : EntitySystem
{
    [Dependency] private IGameTiming _time = default!;
    [Dependency] private IPlayerManager _players = default!;

    // LuaM-start
    // -- FramesPerSecondAvg считает пробуждения цикла (не реже раза в 1 мс), а не тики. Время тика движок пишет в эту гистограмму, реестр по имени отдаёт тот же экземпляр
    private static readonly Histogram TickTime = Metrics.CreateHistogram(
        "robust_game_loop_frametime",
        "Histogram of frametimes in ms",
        new HistogramConfiguration
        {
            Buckets = Histogram.ExponentialBuckets(.001, 1.5, 10)
        });

    private GameTick _lastTick;
    private double _lastTickTimeSum;
    private long _lastTickCount;
    private float _serverFps;
    private float _tickLoad;
    // LuaM-end

    private TimeSpan _lastSent;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _time.RealTime;
        if ((now - _lastSent).TotalSeconds < 1)
            return;
        // LuaM-start
        var elapsed = (now - _lastSent).TotalSeconds;
        var firstSample = _lastSent == TimeSpan.Zero;
        _lastSent = now;

        var curTick = _time.CurTick;
        var realTps = firstSample ? 0f : (float) ((curTick.Value - _lastTick.Value) / elapsed);
        _lastTick = curTick;

        var tickTimeSum = TickTime.Sum;
        var tickCount = TickTime.Count;
        var ticks = tickCount - _lastTickCount;
        if (!firstSample && ticks > 0)
        {
            var avgTick = (tickTimeSum - _lastTickTimeSum) / ticks;
            _serverFps = avgTick > 0 ? (float) (1 / avgTick) : 0f;
            _tickLoad = (float) (avgTick * _time.TickRate);
        }

        _lastTickTimeSum = tickTimeSum;
        _lastTickCount = tickCount;

        var ev = new ServerPerfUpdateEvent
        {
            ServerFps = _serverFps,
            ServerRealTps = realTps,
            ServerTickRate = _time.TickRate,
            ServerTickLoad = _tickLoad,
        };
        // LuaM-end
        RaiseNetworkEvent(ev, Filter.Empty().AddAllPlayers(_players));
    }
}
