/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared.Containers.ItemSlots;
using Robust.Shared.GameStates;

namespace Content.Shared._LuaM.Clothing.ModsuitModules;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ModsuitSocketsComponent : Component
{
    [AutoNetworkedField] public EntityUid? ActiveGun;

    [DataField(required: true)] public Dictionary<string, ItemSlot> Sockets = new();
}
