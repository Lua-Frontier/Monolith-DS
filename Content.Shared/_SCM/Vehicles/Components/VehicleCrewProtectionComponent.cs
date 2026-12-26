/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared.Damage;
using Robust.Shared.GameStates;

namespace Content.Shared._SCM.Vehicles.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class VehicleCrewProtectionComponent : Component
{
    [DataField]
    public float ExplosionDamageCoefficient = 1f;

    [DataField] public bool ProtectsFromVacuum; // SCM

    // Для обычного урона от внешнего источника. Взрыв рассчитывается отдельно.
    [DataField]
    public DamageModifierSet? Modifiers;
}
