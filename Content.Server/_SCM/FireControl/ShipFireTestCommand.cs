using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Map;

namespace Content.Server._SCM.FireControl;

/// <summary>
/// Load test of ship gunnery, see <see cref="ShipFireTestSystem"/>.
/// </summary>
[AdminCommand(AdminFlags.Debug)]
public sealed partial class ShipFireTestCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;

    public string Command => "scm_shipfire";
    public string Description => "Нагрузочный тест: все корабельные орудия на карте стреляют без стрелка, питания и расхода патронов.";
    public string Help => "scm_shipfire on <карта> [space] — стрелять по ближайшему кораблю; space — в пустоту от него\n"
        + "scm_shipfire off — прекратить\n"
        + "scm_shipfire status — сколько снарядов в полёте и тиков в секунду";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var test = _entities.System<ShipFireTestSystem>();
        switch (args)
        {
            case ["status"]:
                shell.WriteLine(test.Report());
                return;
            case ["off"]:
                test.Stop();
                shell.WriteLine("Стрельба прекращена.");
                return;
            case ["on", var id] when int.TryParse(id, out var map):
                Start(shell, test, map, false);
                return;
            case ["on", var id, "space"] when int.TryParse(id, out var map):
                Start(shell, test, map, true);
                return;
            default:
                shell.WriteError(Help);
                return;
        }
    }

    private void Start(IConsoleShell shell, ShipFireTestSystem test, int map, bool intoSpace)
    {
        var mapId = new MapId(map);
        if (!_entities.System<SharedMapSystem>().MapExists(mapId))
        {
            shell.WriteError($"Карты {map} нет.");
            return;
        }

        var (ships, guns) = test.Start(mapId, intoSpace);
        if (guns == 0)
        {
            test.Stop();
            shell.WriteError($"На карте {map} нет закреплённых корабельных орудий.");
            return;
        }

        shell.WriteLine($"Огонь: кораблей {ships}, орудий {guns}. Остановить: scm_shipfire off");
    }

    public CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length switch
        {
            1 => CompletionResult.FromHintOptions(["on", "off", "status"], "on | off | status"),
            2 when args[0] == "on" => CompletionResult.FromHintOptions(CompletionHelper.MapIds(_entities), "карта"),
            3 when args[0] == "on" => CompletionResult.FromHintOptions(["space"], "space — стрелять в пустоту"),
            _ => CompletionResult.Empty,
        };
    }
}
