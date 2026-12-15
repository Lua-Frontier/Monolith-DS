using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Administration;

[Serializable, NetSerializable]
public sealed class AdminSafeZoneRequest : EntityEventArgs;

[Serializable, NetSerializable]
public sealed class AdminSafeZoneChange(MapId map, NetEntity? zone, Vector2 center, int radius, bool delete)
    : EntityEventArgs
{
    public const int MinRadius = 250;
    public const int MaxRadius = 1000;

    public readonly MapId Map = map;
    public readonly NetEntity? Zone = zone;
    public readonly Vector2 Center = center;
    public readonly int Radius = radius;
    public readonly bool Delete = delete;
}

[Serializable, NetSerializable]
public readonly record struct AdminSafeZoneEntry(NetEntity Zone, Vector2 Center, int Radius);

[Serializable, NetSerializable]
public sealed class AdminSafeZoneState(MapId map, List<AdminSafeZoneEntry> zones, NetEntity? selected, bool failed)
    : EntityEventArgs
{
    public readonly MapId Map = map;
    public readonly List<AdminSafeZoneEntry> Zones = zones;
    public readonly NetEntity? Selected = selected;
    public readonly bool Failed = failed;
}
