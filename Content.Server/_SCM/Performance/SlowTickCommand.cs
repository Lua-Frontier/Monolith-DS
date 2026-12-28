using System.Globalization;
using Content.Server.Administration;
using Content.Shared._SCM.Performance;
using Content.Shared.Administration;
using Robust.Shared.Configuration;
using Robust.Shared.Console;

namespace Content.Server._SCM.Performance;

/// <summary>
/// Changes the slow tick report threshold without the host-only cvar command.
/// </summary>
[AdminCommand(AdminFlags.Debug)]
public sealed partial class SlowTickCommand : IConsoleCommand
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IEntityManager _entities = default!; // SCM

    public string Command => "scm_slowtick";
    // SCM-start
    public string Description => "Настройки, сводка и история медленных тиков сервера.";
    public string Help => "scm_slowtick [summary | config | recent [1..10] | worst [1..10] | log [1..8] | мс]\n" +
                          "summary - последний полный интервал, config - текущие настройки.\n" +
                          "recent / worst - последние / самые долгие превышения бюджета за минуту.\n" +
                          "log - подробный отчёт по порогу, 1 - самый свежий. Число без подкоманды меняет порог в мс, 0 отключает сбор.";
    // SCM-end

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length == 0)
        {
            shell.WriteLine($"scm.slow_tick.threshold_ms = {_cfg.GetCVar(PerformanceCVars.SlowTickThresholdMs)}\n{Help}"); // SCM
            return;
        }

        // SCM-start
        var report = _entities.System<SlowTickReportSystem>();
        if (args is ["summary"] or ["config"])
        {
            shell.WriteLine(args[0] == "summary" ? report.ReadSummary() : report.ReadConfig());
            return;
        }

        if (args[0] is "recent" or "worst" or "log")
        {
            var log = args[0] == "log";
            var number = log ? 1 : 5;
            if (args.Length > 2 || args.Length == 2 && !int.TryParse(args[1], out number) ||
                number < 1 || number > (log ? SlowTickReportSystem.WarningCapacity : 10))
            {
                shell.WriteError(Help);
                return;
            }

            shell.WriteLine(log ? report.ReadWarning(number) : report.ReadHistory(args[0] == "worst", number));
            return;
        }

        if (args.Length != 1 || !float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)
            || !float.IsFinite(ms) || ms < 0)
        // SCM-end
        {
            shell.WriteError(Help);
            return;
        }

        // -- Ниже 30 мс отчёт пишется почти каждый тик и сам грузит сервер логом
        if (ms is > 0 and < 30)
            ms = 30;

        _cfg.SetCVar(PerformanceCVars.SlowTickThresholdMs, ms);
        shell.WriteLine($"scm.slow_tick.threshold_ms = {ms}");
    }
}
