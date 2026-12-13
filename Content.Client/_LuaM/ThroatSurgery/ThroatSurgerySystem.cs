/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Client._Shitmed.Medical.Surgery;
using Content.Shared._LuaM.ThroatSurgery;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared.Body.Part;
using Robust.Client.GameObjects;

namespace Content.Client._LuaM.ThroatSurgery;

public sealed partial class ThroatSurgerySystem : SharedThroatSurgerySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<VocalCordsVoiceSelectedComponent, ComponentStartup>(OnVoiceSelected);
    }

    private void OnVoiceSelected(Entity<VocalCordsVoiceSelectedComponent> ent, ref ComponentStartup args)
    {
        if (TryComp<BodyPartComponent>(ent, out var part) &&
            part.Body is { } body &&
            _ui.TryGetOpenUi<SurgeryBui>(body, SurgeryUIKey.Key, out var surgery))
            surgery.RefreshUI();
    }
}
