/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Planets;

/// <summary>Several stations can occupy different parts of a single planetary layer.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, UnsavedComponent]
public sealed partial class LuaMCityStationAreasComponent : Component
{
    [AutoNetworkedField]
    public Dictionary<EntityUid, LuaMCityStationArea> Areas = new();

    public EntityUid? StationAt(Vector2i tile)
    {
        foreach (var (station, area) in Areas)
        {
            if (area.Contains(tile))
                return station;
        }

        return null;
    }
}

/// <summary>One bit per authored tile within the floor's bounds. Gaps remain unclaimed.</summary>
[Serializable, NetSerializable]
public readonly record struct LuaMCityStationArea(Box2i Bounds, byte[] Mask, int TileCount)
{
    public bool Contains(Vector2i tile)
    {
        var x = tile.X - Bounds.Left;
        var y = tile.Y - Bounds.Bottom;
        if ((uint) x >= Bounds.Width || (uint) y >= Bounds.Height)
            return false;

        var index = y * Bounds.Width + x;
        return (Mask[index / 8] & (1 << (index % 8))) != 0;
    }

    public static LuaMCityStationArea Create(Box2i bounds, HashSet<Vector2i> tiles)
    {
        var mask = new byte[checked((bounds.Width * bounds.Height + 7) / 8)];
        foreach (var tile in tiles)
        {
            var x = tile.X - bounds.Left;
            var y = tile.Y - bounds.Bottom;
            if ((uint) x >= bounds.Width || (uint) y >= bounds.Height)
                throw new ArgumentOutOfRangeException(nameof(tiles), $"City tile {tile} outside {bounds}.");

            var index = y * bounds.Width + x;
            mask[index / 8] |= (byte) (1 << (index % 8));
        }

        return new LuaMCityStationArea(bounds, mask, tiles.Count);
    }
}
