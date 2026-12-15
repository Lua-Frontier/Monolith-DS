using Content.Client._LuaM.Administration.UI;
using Content.Shared._LuaM.Administration;
using Content.Shared.GameTicking;

namespace Content.Client._LuaM.Administration;

public sealed class AdminSafeZoneSystem : EntitySystem
{
    private AdminSafeZoneWindow? _window;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<AdminSafeZoneState>(state => _window?.SetState(state));
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => Close());
    }

    public void Open()
    {
        if (_window == null)
        {
            _window = new AdminSafeZoneWindow(EntityManager, Request, change => RaiseNetworkEvent(change));
            _window.OnClose += () => _window = null;
            _window.OpenCentered();
        }

        Request();
    }

    public void Close() => _window?.Close();

    private void Request() => RaiseNetworkEvent(new AdminSafeZoneRequest());
}
