/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared.Actions;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Clothing.ModsuitModules;

[RegisterComponent, NetworkedComponent]
public sealed partial class ModsuitModuleComponent : Component
{
    [DataField(required: true)] public float Draw;
    [DataField] public bool PlateCarrier;
    [DataField] public bool RequiresGrid = true;
    [DataField] public ComponentRegistry? BootModifiers;
    [DataField] public ComponentRegistry? GloveModifiers;
    [DataField] public bool SurgeryThroughClothing;
    public EntityUid? BootAction;
    [DataField] public float Speed = 1f;

    // Keep the cooldown on the module across unsealing and equipment changes.
    public EntityUid? JumpAction;

    // The firing preference follows the module when the suit is cycled.
    public EntityUid? WeaponAction;
    public bool WeaponEnabled = true;
}

public sealed partial class ModsuitWeaponToggleEvent : InstantActionEvent;
