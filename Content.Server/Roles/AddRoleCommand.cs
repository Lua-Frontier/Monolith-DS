using Content.Server.Administration;
using Content.Server.Administration.Logs; // LuaM
using Content.Server.Roles.Jobs;
using Content.Shared.Administration;
using Content.Shared.Database; // LuaM
using Content.Shared.Players;
using Content.Shared.Roles;
using Robust.Server.Player;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;

namespace Content.Server.Roles
{
    [AdminCommand(AdminFlags.Admin)]
    public sealed partial class AddRoleCommand : LocalizedEntityCommands
    {
        [Dependency] private IPlayerManager _playerManager = default!;
        [Dependency] private IPrototypeManager _prototypeManager = default!;
        [Dependency] private JobSystem _jobSystem = default!;
        [Dependency] private IAdminLogManager _adminLogger = default!; // LuaM

        public override string Command => "addrole";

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

            if (!_prototypeManager.TryIndex<JobPrototype>(args[1], out var jobPrototype))
            {
                shell.WriteLine(Loc.GetString($"cmd-addrole-role-not-found"));
                return;
            }

            if (_jobSystem.MindHasJobWithId(mind, jobPrototype.ID)) // LuaM
            {
                shell.WriteLine(Loc.GetString($"cmd-addrole-mind-already-has-role"));
                return;
            }

            // LuaM-start
            _jobSystem.MindAddJob(mind.Value, jobPrototype.ID);
            if (_jobSystem.MindHasJobWithId(mind, jobPrototype.ID))
            {
                var actor = shell.Player?.Name ?? "Server console";
                _adminLogger.Add(LogType.AdminCommands, LogImpact.Medium,
                    $"{actor} assigned job {jobPrototype.ID} to {args[0]} via addrole");
            }
            // LuaM-end
        }
    }
}
