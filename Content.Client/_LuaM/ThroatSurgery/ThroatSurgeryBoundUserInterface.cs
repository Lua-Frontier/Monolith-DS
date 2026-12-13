/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Client.VoiceMask;
using Content.Shared._LuaM.ThroatSurgery;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.ThroatSurgery;

public sealed partial class ThroatSurgeryBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    [Dependency] private IPrototypeManager _prototypes = default!;

    protected override void Open()
    {
        base.Open();

        var window = this.CreateWindow<VoiceMaskNameChangeWindow>();
        window.ShowVoicePickerOnly();
        window.ReloadVoices(_prototypes);
        window.OnVoiceChange += voice => SendMessage(new ThroatSurgerySelectVoiceMessage(voice));
    }
}
