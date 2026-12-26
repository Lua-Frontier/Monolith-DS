/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Planets;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class SCMSpawnTraceCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public string Command => "scm_spawntrace";
    public string Description => "Записывает в серверный лог координаты и стек следующего появления прототипа.";
    public string Help => "scm_spawntrace <ID прототипа|off>";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1 || args[0] != "off" && !_prototypes.HasIndex<EntityPrototype>(args[0]))
        {
            shell.WriteError(Help);
            return;
        }

        var prototype = args[0] == "off" ? null : args[0];
        _entities.System<SCMSpawnTraceSystem>().TraceNext(prototype);
        shell.WriteLine(prototype == null ? "Трассировка выключена." : $"Ожидаю следующее появление {prototype}.");
    }
}
