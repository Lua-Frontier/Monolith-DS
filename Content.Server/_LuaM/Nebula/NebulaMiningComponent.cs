/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

namespace Content.Server._LuaM.Nebula;

public enum NebulaMachine
{
    Intake,
    Compressor,
    Analyzer,
    Console,
}

[RegisterComponent]
public sealed partial class NebulaMiningComponent : Component
{
    [DataField(required: true)]
    public NebulaMachine Role;

    [DataField]
    public float ThroughputMultiplier = 1f;

    [DataField]
    public bool Enabled;
}
