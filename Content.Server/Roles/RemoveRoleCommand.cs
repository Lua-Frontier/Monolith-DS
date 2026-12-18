using Content.Server.Administration;
using Content.Server.Administration.Logs; // LuaM
using Content.Shared.Administration;
using Content.Shared.Database; // LuaM
using Content.Shared.Players;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Server.Player;
using Robust.Shared.Console;

namespace Content.Server.Roles
{
    [AdminCommand(AdminFlags.Admin)]
    public sealed partial class RemoveRoleCommand : LocalizedEntityCommands
    {
        [Dependency] private IPlayerManager _playerManager = default!;
        [Dependency] private SharedJobSystem _jobs = default!;
        [Dependency] private SharedRoleSystem _roles = default!;
        [Dependency] private IAdminLogManager _adminLogger = default!; // LuaM

        public override string Command => "rmrole";

        public override void Execute(IConsoleShell shell, string argStr, string[] args)
        {
            if (args.Length != 2)
            {
                shell.WriteLine(Loc.GetString($"shell-wrong-arguments-number-need-specific",
                    ("properAmount", 2),
                    ("currentAmount", args.Length)));
                return;
            }

            if (!_playerManager.TryGetPlayerDataByUsername(args[0], out var data))
            {
                shell.WriteLine(Loc.GetString($"cmd-addrole-mind-not-found"));
                return;
            }

            var mind = data.ContentData()?.Mind;

            if (mind == null)
            {
                shell.WriteLine(Loc.GetString($"cmd-addrole-mind-not-found"));
                return;
            }

            // LuaM-start
            if (_jobs.MindHasJobWithId(mind, args[1]) &&
                _roles.MindRemoveRole<JobRoleComponent>(mind.Value))
            {
                var actor = shell.Player?.Name ?? "Server console";
                _adminLogger.Add(LogType.AdminCommands, LogImpact.Medium,
                    $"{actor} removed job {args[1]} from {args[0]} via rmrole");
            }
            // LuaM-end
        }
    }
}
