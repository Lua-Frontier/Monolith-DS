/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._Mono.PersonalShield;
using Robust.Shared.Prototypes;

namespace Content.Server._LuaM.Clothing;

[RegisterComponent]
public sealed partial class ModsuitShieldComponent : Component
{
    [DataField] public EntProtoId Profile = "ClothingOuterHardsuitViperGroupShield";
    [DataField(required: true)] public Color Color;
    [DataField(required: true)] public float Capacity;
    [DataField] public float BreakCooldown = 30f;
    [DataField(required: true)] public float Speed;

    public EntityUid? Action;
    public PersonalShieldRuntime Runtime;
}
