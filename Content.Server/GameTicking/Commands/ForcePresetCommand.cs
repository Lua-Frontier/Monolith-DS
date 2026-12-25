using System.Linq;
using System.Net; // LuaM
using Content.Server.Administration;
using Content.Server.GameTicking.Presets;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Prototypes;

namespace Content.Server.GameTicking.Commands
{
    [AdminCommand(AdminFlags.Round)]
    sealed partial class ForcePresetCommand : IConsoleCommand
    {
        [Dependency] private IEntityManager _e = default!;

        public string Command => "forcepreset";
        public string Description => "Forces a specific game preset to start for the current lobby.";
        public string Help => $"Usage: {Command} <preset>";

        public void Execute(IConsoleShell shell, string argStr, string[] args)
        {
            var ticker = _e.System<GameTicker>();
            if (ticker.RunLevel != GameRunLevel.PreRoundLobby)
            {
                shell.WriteLine("This can only be executed while the game is in the pre-round lobby.");
                return;
            }

            if (args.Length != 1)
            {
                shell.WriteLine("Need exactly one argument.");
                return;
            }

            var name = args[0];
            if (!ticker.TryFindGamePreset(name, out var type))
            {
                shell.WriteLine($"No preset exists with name {name}.");
                return;
            }

            // LuaM-start
            if (!CanSelect(shell, type))
            {
                shell.WriteError($"Preset {type.ID} is unavailable for {Command}.");
                return;
            }
            // LuaM-end

            ticker.SetGamePreset(type, true);
            shell.WriteLine($"Forced the game to start with preset {name}.");
            ticker.UpdateInfoText();
        }

        // LuaM-start
        internal static bool CanSelect(IConsoleShell shell, GamePresetPrototype preset)
        {
            if (preset.ShowInVote)
                return true;

            return preset.ID == "LuaMDevPlanets" &&
                   (shell.IsLocal || shell.Player?.Channel.RemoteEndPoint.Address is { } address &&
                       IPAddress.IsLoopback(address));
        }

        internal static IEnumerable<string> PresetIds(IConsoleShell shell)
        {
            return IoCManager.Resolve<IPrototypeManager>()
                .EnumeratePrototypes<GamePresetPrototype>()
                .Where(p => CanSelect(shell, p))
                .OrderBy(p => p.ID)
                .Select(p => p.ID);
        }
        // LuaM-end

        public CompletionResult GetCompletion(IConsoleShell shell, string[] args)
        {
            if (args.Length == 1)
            {
                return CompletionResult.FromHintOptions(PresetIds(shell), "<preset>");
            }

            return CompletionResult.Empty;
        }
    }
}
