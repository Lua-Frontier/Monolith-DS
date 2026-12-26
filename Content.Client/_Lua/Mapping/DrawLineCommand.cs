// LuaWorld - This file is licensed under AGPLv3
// Copyright (c) 2025 LuaWorld
// See LICENSE-AGPLv3.txt for details.
using Robust.Shared.Console;
using Robust.Shared.IoC; // SCM
using Robust.Shared.Localization; // SCM

namespace Content.Client._Lua.Mapping;

public sealed partial class DrawLineClientCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entManager = default!;

    public string Command => "drawline";
    public string Description => IoCManager.Resolve<ILocalizationManager>().GetString("cmd-drawline-desc"); // SCM: "Линейка и категории шаттлов"; > IoCManager.Resolve<ILocalizationManager>().GetString("cmd-drawline-desc")
    public string Help => "drawline";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var sys = _entManager.System<DrawLineSystem>();
        sys.SendDrawRequest();
    }
}