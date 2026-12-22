using Content.Shared._Mono.FireControl; // LuaM
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared.Shuttles.Events;

/// <summary>
/// Fires the selected ship weapons from a shuttle console.
/// </summary>
[Serializable, NetSerializable]
public sealed class ShuttleConsoleFireMessage : BoundUserInterfaceMessage
{
    public List<NetEntity> Selected;
    public NetCoordinates Coordinates;

    public ShuttleConsoleFireMessage(List<NetEntity> selected, NetCoordinates coordinates)
    {
        Selected = selected;
        Coordinates = coordinates;
    }
}

/// <summary>
/// Asks the server to refresh the fire control data shown in a shuttle console.
/// </summary>
[Serializable, NetSerializable]
public sealed class ShuttleConsoleRefreshFireControlMessage : BoundUserInterfaceMessage
{
}

// LuaM-start
[Serializable, NetSerializable]
public sealed class ShuttleConsoleWeaponsMessage(FireControllableEntry[]? weapons) : BoundUserInterfaceMessage
{
    public readonly FireControllableEntry[]? Weapons = weapons;
}
// LuaM-end
