/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.GameStates;

namespace Content.Shared._LuaM.Boombox;

[RegisterComponent, NetworkedComponent]
public sealed partial class VehicleRadioComponent : Component
{
    // The engine wall filter already attenuates the direct signal and rolls off the highs.
    [DataField] public float ClosedOcclusion = 5f;
    [DataField] public float OpenOcclusion = 0.35f;
}
