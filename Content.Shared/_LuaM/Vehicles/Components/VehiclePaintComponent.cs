/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared.DoAfter;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Vehicles.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class VehiclePaintComponent : Component
{
    [DataField, AutoNetworkedField]
    public Color Tint = Color.White;

    [DataField]
    public string[] Layers = [];

    [DataField]
    public string[] AccentLayers = [];
}

[Serializable, NetSerializable]
public sealed partial class PaintVehicleDoAfterEvent : DoAfterEvent
{
    [DataField]
    public Color Tint;

    public override DoAfterEvent Clone() => this;
}
