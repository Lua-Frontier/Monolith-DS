/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.Actions;
using Content.Shared.DoAfter;
using Robust.Shared.Map; // SCM
using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class VehicleHornActionEvent : InstantActionEvent;

public sealed partial class VehicleOverchargeActionEvent : InstantActionEvent;

public sealed partial class VehicleSpotlightActionEvent : InstantActionEvent;

public sealed partial class VehicleTurretControlActionEvent : InstantActionEvent; // SCM

public sealed partial class VehicleSwitchWeaponActionEvent : InstantActionEvent;

public sealed partial class VehicleSwitchShellActionEvent : InstantActionEvent;

public sealed partial class VehicleLockActionEvent : InstantActionEvent;

// SCM-start
[Serializable, NetSerializable]
public sealed partial class VehicleAccessDoAfterEvent : DoAfterEvent
{
    public NetCoordinates Position;
    public Angle Rotation;
    public NetEntity? Occupant;

    public override DoAfterEvent Clone() => new VehicleAccessDoAfterEvent
    {
        Position = Position,
        Rotation = Rotation,
        Occupant = Occupant,
    };
}
// SCM-end

public sealed partial class VehicleWindowsActionEvent : InstantActionEvent;

public sealed partial class VehicleCursorSteeringActionEvent : InstantActionEvent;

[Serializable, NetSerializable]
public sealed class VehicleSteeringEvent(NetEntity vehicle, float? heading) : EntityEventArgs
{
    public readonly NetEntity Vehicle = vehicle;
    public readonly float? Heading = heading;
}

[Serializable, NetSerializable]
public sealed partial class HardpointInstallDoAfterEvent : DoAfterEvent
{
    [DataField]
    public NetEntity Holder;

    [DataField]
    public string Slot = string.Empty;

    private HardpointInstallDoAfterEvent()
    {
    }

    public HardpointInstallDoAfterEvent(NetEntity holder, string slot)
    {
        Holder = holder;
        Slot = slot;
    }

    public override DoAfterEvent Clone() => this;
}

[Serializable, NetSerializable]
public sealed partial class HardpointRemoveDoAfterEvent : DoAfterEvent
{
    [DataField]
    public NetEntity Holder;

    [DataField]
    public string Slot = string.Empty;

    [DataField] public NetEntity Item; // SCM

    private HardpointRemoveDoAfterEvent()
    {
    }

    public HardpointRemoveDoAfterEvent(NetEntity holder, string slot, NetEntity item) // SCM
    {
        Holder = holder;
        Slot = slot;
        Item = item; // SCM
    }

    public override DoAfterEvent Clone() => this;
}

[Serializable, NetSerializable]
public sealed partial class VehicleAmmoLoadDoAfterEvent : DoAfterEvent
{
    // SCM-start
    [DataField] public NetEntity Weapon;

    public override DoAfterEvent Clone() => new VehicleAmmoLoadDoAfterEvent { Weapon = Weapon };
    // SCM-end
}

[Serializable, NetSerializable]
public sealed class VehicleTurretAimEvent(NetEntity vehicle, NetEntity parent, Vector2 offset) : EntityEventArgs // SCM
{
    public readonly NetEntity Vehicle = vehicle;
    public readonly NetEntity Parent = parent; // SCM
    public readonly Vector2 Offset = offset;
}

[Serializable, NetSerializable]
public sealed class VehicleSpeedLimitEvent(NetEntity vehicle, float limit) : EntityEventArgs
{
    public readonly NetEntity Vehicle = vehicle;
    public readonly float Limit = limit;
}

[ByRefEvent]
public record struct VehicleCanMoveEvent(bool Cancelled = false);

[ByRefEvent]
public readonly record struct VehicleCrashEvent(float Speed, System.Numerics.Vector2 Direction);

[ByRefEvent]
public record struct VehicleEngineStartAttemptEvent(EntityUid Driver, bool Cancelled = false);

// SCM-start
[ByRefEvent]
public readonly record struct VehicleWaterLiftChangedEvent;
// SCM-end

[ByRefEvent]
public record struct VehicleSeatsChangedEvent(EntityUid Occupant, VehicleSeatRole Role, bool Seated);

// SCM-start
[ByRefEvent]
public readonly record struct VehicleTurretControlChangedEvent(EntityUid User, bool Manned);
// SCM-end

[ByRefEvent]
public readonly record struct HardpointsChangedEvent;
