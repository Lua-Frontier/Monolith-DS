using Content.Client._Lua.Tick;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._Lua.UserInterface.Controls;

public sealed class HudPerfLabel : RichTextLabel
{
    private readonly IGameTiming _gameTiming;
    private readonly ClientServerPerfSystem _serverPerf;

    // LuaM-start: setting the text parses its markup and relayouts the label, so it isn't done every frame
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(0.25);
    private TimeSpan _nextUpdate;
    private string? _lastText;

    private const string Good = "#00FF00";
    private const string Medium = "#FFFF00";
    private const string Bad = "#FF0000";
    // LuaM-end

    public HudPerfLabel(IGameTiming gameTiming, ClientServerPerfSystem serverPerf)
    {
        _gameTiming = gameTiming;
        _serverPerf = serverPerf;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        if (!VisibleInTree)
            return;
        // LuaM-start
        var now = _gameTiming.RealTime;
        if (now < _nextUpdate)
            return;
        _nextUpdate = now + UpdateInterval;

        var clientFps = _gameTiming.FramesPerSecondAvg;
        string text;
        if (!_serverPerf.HasData)
        {
            text = $"FPS: {clientFps:N0} | SrvFPS: — | TPS: —";
        }
        else
        {
            var serverFps = _serverPerf.ServerFps;
            var realTps = _serverPerf.ServerRealTps;
            var targetTps = Math.Max((int) _serverPerf.ServerTickRate, 1);

            // -- SrvFPS: сколько тиков в секунду сервер успел бы; ниже заданного TPS он не успевает
            var fpsLevel = serverFps >= targetTps * 2 ? 0 : serverFps >= targetTps ? 1 : 2;
            // -- TPS: реально выполненные тики против заданных
            var tpsRatio = realTps / targetTps;
            var tpsLevel = tpsRatio >= 0.95f ? 0 : tpsRatio >= 0.8f ? 1 : 2;
            var status = Math.Max(fpsLevel, tpsLevel);

            var statusText = Loc.GetString(status switch
            {
                0 => "server-status-stable",
                1 => "server-status-medium",
                _ => "server-status-high",
            });

            text = $"FPS: {clientFps:N0} | SrvFPS: [color={Color(fpsLevel)}]{serverFps:N0}[/color] | TPS: [color={Color(tpsLevel)}]{realTps:N0}[/color]/{targetTps} | [color={Color(status)}]{statusText}[/color]";
        }

        if (text == _lastText)
            return;
        _lastText = text;
        Text = text;
        // LuaM-end
    }

    // LuaM-start
    private static string Color(int level) => level switch
    {
        0 => Good,
        1 => Medium,
        _ => Bad,
    };
    // LuaM-end
}
