using System.Globalization;
using Content.Server.Administration;
using Content.Shared._LuaM.Performance;
using Content.Shared.Administration;
using Robust.Shared.Configuration;
using Robust.Shared.Console;

namespace Content.Server._LuaM.Performance;

/// <summary>
/// Changes the slow tick report threshold without the host-only cvar command.
/// </summary>
[AdminCommand(AdminFlags.Debug)]
public sealed partial class SlowTickCommand : IConsoleCommand
{
    [Dependency] private IConfigurationManager _cfg = default!;

    public string Command => "luam_slowtick";
    public string Description => "Порог отчёта о медленных тиках в мс; без аргумента показывает текущий.";
    public string Help => "luam_slowtick [ms, 0 = выключить, по умолчанию 250]";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length == 0)
        {
            shell.WriteLine($"luam.slow_tick.threshold_ms = {_cfg.GetCVar(PerformanceCVars.SlowTickThresholdMs)}");
            return;
        }

        if (args.Length != 1 || !float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || ms < 0)
        {
            shell.WriteError(Help);
            return;
        }

        // -- Ниже 30 мс отчёт пишется почти каждый тик и сам грузит сервер логом
        if (ms is > 0 and < 30)
            ms = 30;

        _cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, ms);
        shell.WriteLine($"luam.slow_tick.threshold_ms = {ms}");
    }
}
