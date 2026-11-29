/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;

namespace Content.Server._LuaM.Planets;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class LuaMSpawnTraceCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public string Command => "luam_spawntrace";
    public string Description => "Записывает в серверный лог координаты и стек следующего появления прототипа.";
    public string Help => "luam_spawntrace <ID прототипа|off>";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1 || args[0] != "off" && !_prototypes.HasIndex<EntityPrototype>(args[0]))
        {
            shell.WriteError(Help);
            return;
        }

        var prototype = args[0] == "off" ? null : args[0];
        _entities.System<LuaMSpawnTraceSystem>().TraceNext(prototype);
        shell.WriteLine(prototype == null ? "Трассировка выключена." : $"Ожидаю следующее появление {prototype}.");
    }
}
