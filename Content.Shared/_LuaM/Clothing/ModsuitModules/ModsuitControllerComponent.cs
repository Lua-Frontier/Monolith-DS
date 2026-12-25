/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.GameStates;

namespace Content.Shared._LuaM.Clothing.ModsuitModules;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ModsuitControllerComponent : Component
{
    [AutoNetworkedField] public float Speed = 1f;
    [AutoNetworkedField] public float ShieldSpeed = 1f;
    public float? BaseDraw;
    public EntityUid? ActiveWearer;
    public EntityUid? Gloves;
    public EntityUid? Weapon;
    public bool GrantedSurgery;
}
