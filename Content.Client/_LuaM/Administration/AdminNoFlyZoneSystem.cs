/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Client._LuaM.Administration.UI;
using Content.Shared._LuaM.Administration;
using Content.Shared.GameTicking;

namespace Content.Client._LuaM.Administration;

public sealed class AdminNoFlyZoneSystem : EntitySystem
{
    private AdminNoFlyZoneWindow? _window;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<AdminNoFlyZoneState>(state => _window?.SetState(state));
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => Close());
    }

    public void Open()
    {
        if (_window == null)
        {
            _window = new AdminNoFlyZoneWindow(EntityManager, Request, change => RaiseNetworkEvent(change));
            _window.OnClose += () => _window = null;
            _window.OpenCentered();
        }

        Request();
    }

    public void Close() => _window?.Close();

    private void Request() => RaiseNetworkEvent(new AdminNoFlyZoneRequest());
}
