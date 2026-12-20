/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Shuttles;

[RegisterComponent, NetworkedComponent]
public sealed partial class NoFlyConsoleComponent : Component
{
    [DataField(required: true)]
    public NoFlyFaction Faction;
}

[Serializable, NetSerializable]
public enum NoFlyFaction : byte
{
    Tsf,
    Nordfall,
    Admin, // LuaM
}

// Remains after the circle expires so rebuilding a console cannot reset the faction timer.
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class NoFlyZoneComponent : Component
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(1);
    public const int MinRadius = 1000;
    public const int MaxRadius = 2000;
    public const int RadiusStep = 100;
    public const int VaultRadius = 1000;
    public const int MinMinutes = 10;
    public const int MaxMinutes = 40;

    [DataField, AutoNetworkedField] public NoFlyFaction Faction;
    [AutoNetworkedField] public string? Caption; // LuaM
    [AutoNetworkedField] public TimeSpan EndsAt;
    [AutoNetworkedField] public TimeSpan ReadyAt;
}

[Serializable, NetSerializable]
public enum NoFlyConsoleUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class DeclareNoFlyZoneMessage(MapCoordinates center, int minutes, int radius) : BoundUserInterfaceMessage
{
    public readonly MapCoordinates Center = center;
    public readonly int Minutes = minutes;
    public readonly int Radius = radius;
}

// LuaM
[Serializable, NetSerializable]
public sealed class CancelNoFlyZoneMessage(NetEntity zone) : BoundUserInterfaceMessage
{
    public readonly NetEntity Zone = zone;
}
