using Content.Server._LuaM.Shuttles;
using Content.Server.NPC.HTN;
using Content.Server.Shuttles.Components;
using Robust.Shared.Map;

namespace Content.Server.Shuttles.Systems;

// LuaM: what the autopilot block on the console shows: is the autopilot flying, and which grid it follows
public sealed partial class ShuttleConsoleSystem
{
    [Dependency] private ShuttleRadarMenuSystem _radarMenu = default!;

    private bool IsAutopilotActive(EntityUid console)
    {
        return TryComp<ShuttleConsoleComponent>(console, out var comp)
               && TryComp<HTNComponent>(console, out var htn)
               && htn.Blackboard.ContainsKey(comp.AutopilotTargetKey);
    }
}
