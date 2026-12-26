/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._WG.Planets;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Planets;

[RegisterComponent]
public sealed partial class SCMPlanetWreckRuleComponent : Component
{
    [DataField(required: true)] public ProtoId<WGPlanetSurfacePrototype> Surface;
    [DataField] public float Chance = 0.08f;
}
