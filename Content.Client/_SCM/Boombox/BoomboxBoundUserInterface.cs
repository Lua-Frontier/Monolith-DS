/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._SCM.Boombox;
using Robust.Client.UserInterface;

namespace Content.Client._SCM.Boombox;

public sealed class BoomboxBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private BoomboxWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<BoomboxWindow>();
        if (EntMan.HasComponent<VehicleRadioComponent>(Owner))
            _window.Title = Loc.GetString("scm-vehicle-radio-title");
        _window.Command += message => SendMessage(message);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is BoomboxUiState box)
            _window?.UpdateState(box);
    }
}
