/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared.DoAfter;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Vehicles.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class VehiclePaintComponent : Component
{
    [DataField, AutoNetworkedField]
    public Color Tint = Color.White;

    [DataField]
    public string[] Layers = [];

    [DataField]
    public string[] AccentLayers = [];

    [DataField] public string? TurretTrim; // SCM
}

[Serializable, NetSerializable]
public sealed partial class PaintVehicleDoAfterEvent : DoAfterEvent
{
    [DataField]
    public Color Tint;

    public override DoAfterEvent Clone() => this;
}
