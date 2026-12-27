using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Shared.Administration;
using Robust.Server.Player;
using Robust.Shared.Console;

namespace Content.Server._SCM.Administration;

[AdminCommand(AdminFlags.Permissions)]
public sealed class SCMForceDeAdminCommand : SCMForceAdminCommand
{
    public override string Command => "forcedeadmin";
    protected override bool Activate => false;
}

[AdminCommand(AdminFlags.Permissions)]
public sealed class SCMForceReAdminCommand : SCMForceAdminCommand
{
    public override string Command => "forcereadmin";
    protected override bool Activate => true;
}

public abstract class SCMForceAdminCommand : LocalizedCommands
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IPlayerManager _players = default!;

    protected abstract bool Activate { get; }

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1)
        {
            shell.WriteError(Help);
            return;
        }

        if (!_players.TryGetSessionByUsername(args[0], out var player))
        {
            shell.WriteError(Loc.GetString("shell-target-player-does-not-exist"));
            return;
        }

        var data = _admins.GetAdminData(player, includeDeAdmin: true);
        if (data == null)
        {
            shell.WriteError(Loc.GetString("cmd-forceadmin-not-admin", ("player", player.Name)));
            return;
        }

        if (data.Active == Activate)
        {
            shell.WriteError(Loc.GetString($"cmd-{Command}-already", ("player", player.Name)));
            return;
        }

        if (Activate)
            _admins.ReAdmin(player, forced: true);
        else
            _admins.DeAdmin(player, forced: true);

        shell.WriteLine(Loc.GetString($"cmd-{Command}-success", ("player", player.Name)));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1
            ? CompletionResult.FromOptions(CompletionHelper.SessionNames(players: _players))
            : CompletionResult.Empty;
    }
}
