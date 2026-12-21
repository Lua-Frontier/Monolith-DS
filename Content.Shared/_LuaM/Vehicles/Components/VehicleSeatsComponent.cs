/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared.Actions;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Vehicles.Components;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class VehicleSeatsComponent : Component
{
    // LuaM-start
    // Индексы в StrapSlots. Остальные места пассажирские.
    [DataField]
    public int DriverSeat;

    [DataField]
    public int GunnerSeat = -1;

    public VehicleSeatRole RoleAt(int index)
    {
        if (index == DriverSeat)
            return VehicleSeatRole.Driver;

        return !DriverIsGunner && index >= 0 && index == GunnerSeat
            ? VehicleSeatRole.Gunner
            : VehicleSeatRole.Passenger;
    }
    // LuaM-end

    [DataField, AutoNetworkedField]
    public EntityUid? Driver;

    [DataField]
    public Vector2 Zoom = new(1.5f, 1.5f);

    [DataField, AutoNetworkedField]
    public EntityUid? Gunner;

    [DataField]
    public bool DriverIsGunner;

    [DataField]
    public bool BlockAllHands;

    [DataField]
    public List<EntProtoId> DriverActions = new();

    [DataField]
    public List<EntProtoId> GunnerActions = new();

    // -- Водитель и стрелок блокируют двери: выйти можно, сесть снаружи нельзя никому
    [DataField]
    public bool Lockable = true;

    [DataField, AutoNetworkedField]
    public bool Locked;

    [DataField]
    public EntProtoId LockAction = "ActionLuaMVehicleLock";

    [DataField]
    public EntProtoId SteeringAction = "ActionLuaMVehicleCursorSteering";

    [DataField, AutoNetworkedField]
    public bool CursorSteering;

    [DataField]
    public SoundSpecifier? LockSound = new SoundPathSpecifier("/Audio/Machines/door_lock_on.ogg");

    [DataField]
    public SoundSpecifier? UnlockSound = new SoundPathSpecifier("/Audio/Machines/door_lock_off.ogg");
}

// LuaM-start
// При переигрывании ввода нужен курс на подтверждённом тике. Его получает только водитель.
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleCursorInputComponent : Component
{
    public override bool SendOnlyToOwner => true;

    [AutoNetworkedField]
    public Angle? Heading;

    [AutoNetworkedField]
    public TimeSpan Expires;
}

// Курс относительно корпуса знает только водитель. При высадке выбор сбрасывается.
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleStartHeadingComponent : Component
{
    public override bool SendOnlyToOwner => true;

    [AutoNetworkedField]
    public float OffsetDegrees;
}
// LuaM-end

[Serializable, NetSerializable]
public enum VehicleSeatRole : byte
{
    Driver,
    Passenger,
    Gunner,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleOccupantComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid Vehicle;

    [DataField, AutoNetworkedField]
    public VehicleSeatRole Role;

    [DataField, AutoNetworkedField]
    public int Seat;

    [DataField, AutoNetworkedField]
    public bool HandsBlocked;

    [DataField]
    public Vector2? PreviousMaxZoom;
}
