/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using System.Numerics;
using Content.Shared._LuaM.Shuttles;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Administration;

[Serializable, NetSerializable]
public sealed class AdminNoFlyZoneRequest : EntityEventArgs;

[Serializable, NetSerializable]
public sealed class AdminNoFlyZoneChange(MapId map, NetEntity? zone, Vector2 center, int radius, bool delete, int minutes, string caption, Color color)
    : EntityEventArgs
{
    public const int MinRadius = 250;
    public const int MaxRadius = 2000;
    public const int MaxCaption = 48;

    public readonly int Minutes = minutes;
    public readonly string Caption = caption;
    public readonly Color Color = color;

    public static bool ValidCaption(string caption) =>
        !string.IsNullOrWhiteSpace(caption) && caption.Length <= MaxCaption &&
        !caption.Any(c => char.IsControl(c) || c is '[' or ']');

    public readonly MapId Map = map;
    public readonly NetEntity? Zone = zone;
    public readonly Vector2 Center = center;
    public readonly int Radius = radius;
    public readonly bool Delete = delete;
}

[Serializable, NetSerializable]
public readonly record struct AdminNoFlyZoneEntry(NetEntity Zone, Vector2 Center, int Radius,
    NoFlyFaction Faction, string? Caption, Color Color, TimeSpan EndsAt);

[Serializable, NetSerializable]
public sealed class AdminNoFlyZoneState(MapId map, List<AdminNoFlyZoneEntry> zones, NetEntity? selected, bool failed)
    : EntityEventArgs
{
    public readonly MapId Map = map;
    public readonly List<AdminNoFlyZoneEntry> Zones = zones;
    public readonly NetEntity? Selected = selected;
    public readonly bool Failed = failed;
}
