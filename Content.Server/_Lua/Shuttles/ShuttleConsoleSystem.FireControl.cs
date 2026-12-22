using Content.Server._Mono.FireControl;
using Content.Shared._Mono.FireControl;
using Content.Shared.Shuttles.BUIStates;
using Content.Server.Shuttles.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Events;

namespace Content.Server.Shuttles.Systems;

/// <summary>
/// Gunnery inside the shuttle console: weapon list in the state, firing and refreshing.
/// </summary>
public sealed partial class ShuttleConsoleSystem
{
    [Dependency] private FireControlSystem _fireControl = default!;

    private void InitializeFireControl()
    {
        Subs.BuiEvents<ShuttleConsoleComponent>(ShuttleConsoleUiKey.Key, subs =>
        {
            subs.Event<ShuttleConsoleFireMessage>(OnShuttleConsoleFire);
            subs.Event<ShuttleConsoleRefreshFireControlMessage>(OnShuttleConsoleRefreshFireControl);
        });
    }

    // LuaM-start
    public void UpdateConsoleWeapons(EntityUid console)
    {
        if (!_ui.IsUiOpen(console, ShuttleConsoleUiKey.Key))
            return;

        var weapons = _fireControl.GetShuttleConsoleWeapons(console);
        _ui.ServerSendUiMessage(console, ShuttleConsoleUiKey.Key, new ShuttleConsoleWeaponsMessage(weapons));
    }
    // LuaM-end

    private ShuttleBoundUserInterfaceState WithFireControl(EntityUid console, ShuttleBoundUserInterfaceState state)
    {
        var weapons = _fireControl.GetShuttleConsoleWeapons(console);
        state.FireControlConnected = weapons != null;
        state.FireControllables = weapons;
        return state;
    }

    private void OnShuttleConsoleFire(EntityUid uid, ShuttleConsoleComponent component, ShuttleConsoleFireMessage args)
    {
        _fireControl.FireFromShuttleConsole(uid, args.Actor, args.Selected, args.Coordinates);
    }

    private void OnShuttleConsoleRefreshFireControl(EntityUid uid, ShuttleConsoleComponent component, ShuttleConsoleRefreshFireControlMessage args)
    {
        _fireControl.RefreshShuttleConsoleWeapons(uid);
        UpdateConsoleWeapons(uid); // LuaM
    }
}
