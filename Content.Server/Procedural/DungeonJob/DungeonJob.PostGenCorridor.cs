using System.Numerics;
using System.Threading.Tasks;
using Content.Shared.Decals; // SCM
using Content.Shared.Maps;
using Content.Shared.Physics; // SCM
using Content.Shared.Procedural;
using Content.Shared.Procedural.PostGeneration;
using Robust.Shared.Map;
using Robust.Shared.Prototypes; // SCM

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    // SCM-start
    // The central 17x17 pack has a closed bypass. The outer packs start at tile 18.
    private const int RingRadius = 13;
    private HashSet<Vector2i>? _expeditionPaths;

    private async Task BuildExpeditionCorridors(DungeonData data, Dungeon dungeon, bool cave, Random random)
    {
        if (dungeon.StairLandings.Count != 2)
            return;

        var center = (dungeon.StairLandings[0] + dungeon.StairLandings[1]) / 2;
        var route = new HashSet<Vector2i>(8 * RingRadius);
        for (var x = -RingRadius; x <= RingRadius; x++)
        {
            for (var y = -RingRadius; y <= RingRadius; y++)
            {
                var radius = Math.Max(Math.Abs(x), Math.Abs(y));
                var diagonal = Math.Abs(x) + Math.Abs(y);
                if (radius == RingRadius && diagonal < 23 || diagonal is 23 or 24)
                    route.Add(center + new Vector2i(x, y));
            }
        }

        // Search from the free doorways of each room to the nearest existing path.
        // Reusing the queue and predecessors avoids a separate pathfinder per pair of rooms.
        var frontier = new Queue<Vector2i>();
        var previous = new Dictionary<Vector2i, Vector2i>();
        var free = new HashSet<Vector2i>();
        var firstArea = new HashSet<Vector2i>();
        var secondArea = new HashSet<Vector2i>();
        _entManager.EnsureComponent<DecalGridComponent>(_gridUid);
        var roomNumber = 0;
        foreach (var room in dungeon.Rooms)
        {
            var interior = GetAccessibleInterior(room, frontier, free, firstArea, secondArea);
            previous.Clear();
            foreach (var door in room.Exterior)
            {
                for (var i = 0; i < 4; i++)
                {
                    var step = ((Direction) (2 * i)).ToIntVec();
                    var inside = door - step;
                    var outside = door + step;
                    if (!interior.Contains(inside) || dungeon.RoomExteriorTiles.Contains(outside) ||
                        dungeon.RoomTiles.Contains(outside))
                        continue;

                    if (previous.TryAdd(outside, door))
                        frontier.Enqueue(outside);
                }
            }

            if (frontier.Count == 0)
            {
                // Some legacy rooms have furniture on every perimeter tile.
                SetDungeonEntrance(dungeon, room, [], random);
                var door = room.Entrances[0];
                var step = (door + _grid.TileSizeHalfVector - room.Center).ToWorldAngle().GetCardinalDir().ToIntVec();
                previous.Add(door + step, door);
                frontier.Enqueue(door + step);
                room.Entrances.Clear();
            }

            var visited = 0;
            while (frontier.TryDequeue(out var current))
            {
                if (route.Contains(current))
                {
                    while (previous.TryGetValue(current, out var from))
                    {
                        route.Add(current);
                        current = from;
                    }

                    room.Entrances.Add(current);
                    dungeon.Entrances.Add(current);
                    break;
                }

                if (++visited % 128 == 0)
                    await SuspendDungeon();

                for (var i = 0; i < 4; i++)
                {
                    var next = current + ((Direction) (2 * i)).ToIntVec();
                    var delta = next - center;
                    if (Math.Abs(delta.X) > 38 || Math.Abs(delta.Y) > 38 ||
                        dungeon.RoomTiles.Contains(next) || dungeon.RoomExteriorTiles.Contains(next) ||
                        !previous.TryAdd(next, current))
                        continue;

                    frontier.Enqueue(next);
                }
            }

            if (room.Entrances.Count == 0)
                throw new InvalidOperationException($"No corridor to expedition room at {room.Center} (seed {_seed}).");

            DecorateExpeditionRoom(dungeon, room, ++roomNumber, interior, frontier, previous);
            await SuspendDungeon();
        }

        _expeditionPaths = new HashSet<Vector2i>(route);
        WidenCorridor(dungeon, 3, route, _expeditionPaths);
        foreach (var landing in dungeon.StairLandings)
        {
            for (var x = -2; x <= 2; x++)
            {
                for (var y = -3; y <= 3; y++)
                {
                    var tile = landing + new Vector2i(x, y);
                    route.Add(tile);
                    _expeditionPaths.Add(tile);
                }
            }
        }

        if (cave)
        {
            route.UnionWith(dungeon.Entrances);
            _expeditionPaths.UnionWith(dungeon.Entrances);
        }

        var floor = _prototype.Index(data.Tiles[DungeonDataKey.FallbackTile]);
        var tiles = new List<(Vector2i, Tile)>(route.Count);
        foreach (var tile in route)
            tiles.Add((tile, _tile.GetVariantTile(floor, random)));

        _maps.SetTiles(_gridUid, _grid, tiles);
        dungeon.CorridorTiles.UnionWith(route);
        BuildCorridorExterior(dungeon);
        dungeon.RefreshAllTiles();
        if (cave && _expeditionDepth == 0)
        {
            // Mine entrances are open tunnels, without airlocks or power cables.
            foreach (var opening in SurfaceEntrances(dungeon))
            {
                dungeon.ExternalEntrances.Add(opening);
                dungeon.CorridorExteriorTiles.Remove(opening);
                dungeon.CorridorTiles.Add(opening);
                _expeditionPaths.Add(opening);
                ProtectEntranceApproach(dungeon, opening);
                _maps.SetTile(_gridUid, _grid, opening, _tile.GetVariantTile(floor, random));
                if (dungeon.ExternalEntrances.Count == 2)
                    break;
            }
        }

        await MarkExpeditionRoutes(dungeon);
    }

    // An empty tile behind a cabinet is not a suitable entrance. Keep the largest
    // connected area with at least one free edge tile, including the approach.
    private HashSet<Vector2i> GetAccessibleInterior(DungeonRoom room, Queue<Vector2i> frontier,
        HashSet<Vector2i> free, HashSet<Vector2i> best, HashSet<Vector2i> area)
    {
        free.Clear();
        best.Clear();
        foreach (var tile in room.Tiles)
        {
            if (_anchorable.TileFree((_gridUid, _grid), tile, (int) CollisionGroup.MobLayer, (int) CollisionGroup.MobMask) &&
                _maps.TryGetTileRef(_gridUid, _grid, tile, out var floor) && !_turf.IsSpace(floor))
                free.Add(tile);
        }

        frontier.Clear();
        foreach (var seed in room.Tiles)
        {
            if (!free.Remove(seed))
                continue;

            var edge = false;
            area.Clear();
            frontier.Enqueue(seed);
            while (frontier.TryDequeue(out var tile))
            {
                area.Add(tile);
                for (var i = 0; i < 4; i++)
                {
                    var next = tile + ((Direction) (2 * i)).ToIntVec();
                    edge |= room.Exterior.Contains(next);
                    if (free.Remove(next))
                        frontier.Enqueue(next);
                }
            }

            if (edge && area.Count > best.Count)
                (area, best) = (best, area);
        }

        return best;
    }

    private void Mark(Vector2i tile, string id, Color? color = null, Angle? rotation = null, int zIndex = 0)
    {
        _decals.TryAddDecal(id, new EntityCoordinates(_gridUid, tile), out _, color, rotation, zIndex);
    }

    // Entries from the atlas include spawners which may already have deleted themselves.
    // Keep their cells reserved even when a particular loot roll came up empty.
    private Dictionary<Vector2i, EntityUid>? _roomContents;

    internal void RememberRoomContents(Vector2i tile, EntityUid entity, string? id)
    {
        if (_expeditionDepth == null || _gen.ExpeditionInterior == null ||
            id is "CableApcExtension" or "CableMV" or "CableHV")
            return;

        _roomContents ??= new();
        var seat = id is "ChairOfficeDark" or "ChairOfficeLight" or "Chair" or "ComfyChair" or "ChairWood" or "Stool" or "StoolBar";
        _roomContents[tile] = seat && !_roomContents.ContainsKey(tile) ? entity : EntityUid.Invalid;
    }

    private void DecorateExpeditionRoom(Dungeon dungeon, DungeonRoom room, int number, HashSet<Vector2i> interior,
        Queue<Vector2i> frontier, Dictionary<Vector2i, Vector2i> previous)
    {
        if (_gen.ExpeditionInterior is not { Furnishings.Count: > 0 } theme)
            return;

        var door = room.Entrances[0];
        var b = room.Bounds;
        var inside = new Vector2i(Math.Clamp(door.X, b.Left, b.Right), Math.Clamp(door.Y, b.Bottom, b.Top));
        if (!interior.Contains(inside))
            return;

        // Vary the three rooms in a pack without consuming the mission or loot RNG.
        var index = (int) (((uint) _seed + number - 1 + (_expeditionDepth == -1 ? 1 : 0)) % theme.Furnishings.Count);
        var setting = theme.Furnishings[index];
        var contents = _roomContents ??= new();

        // Leave an existing 3x3 boss position intact, preferably towards the middle.
        Vector2i? reserve = null;
        var nearest = float.MaxValue;
        foreach (var tile in interior)
        {
            var distance = Vector2.DistanceSquared(tile, room.Center);
            if (distance < nearest && OpenSquare(interior, tile))
            {
                nearest = distance;
                reserve = tile;
            }
        }

        bool Vacant(Vector2i t) => interior.Contains(t) && !contents.ContainsKey(t) &&
            (t - inside).LengthSquared > 1 && (reserve is not { } center ||
                Math.Abs(t.X - center.X) > 1 || Math.Abs(t.Y - center.Y) > 1);

        // Orient the row along a wall, leaving its working side open to the room.
        Vector2i? feature = null;
        var front = Vector2i.Zero;
        var side = Vector2i.Zero;
        var best = float.MinValue;
        foreach (var tile in room.Tiles)
        {
            if (!Vacant(tile))
                continue;

            for (var i = 0; i < 4; i++)
            {
                var face = ((Direction) (2 * i)).ToIntVec();
                // A freestanding counter can also back onto a row of existing machinery.
                var wall = room.Exterior.Contains(tile - face);
                if ((!wall && interior.Contains(tile - face)) || !interior.Contains(tile + face))
                    continue;

                var along = new Vector2i(face.Y, -face.X);
                if (!Vacant(tile + along) || !interior.Contains(tile + along + face))
                    along = -along;

                var hasSide = setting.Beside != null && Vacant(tile + along) &&
                    interior.Contains(tile + along + face);
                var score = (wall ? 10 : 0) + (hasSide ? 20 : 0) +
                            (setting.Seat != null && Vacant(tile + face) ? 18 : 0) +
                            (face.Y < 0 ? 4 : 0) + Math.Min(12, (tile - inside).LengthSquared);
                if (score <= best || !CanFurnish(room, interior, tile, null, inside, frontier, previous))
                    continue;

                feature = tile;
                side = hasSide ? along : Vector2i.Zero;
                front = face;
                best = score;
            }
        }

        var station = inside;
        if (feature is { } anchor)
        {
            var reserved = dungeon.ExpeditionFurniture ??= new();
            reserved.Add(anchor);
            station = anchor + front;
            if (setting.Beside is { } beside && side != Vector2i.Zero &&
                CanFurnish(room, interior, anchor, anchor + side, inside, frontier, previous))
            {
                _entManager.SpawnEntity(beside, _maps.GridTileToLocal(_gridUid, _grid, anchor + side));
                reserved.Add(anchor + side);
                interior.Remove(anchor + side);
            }
            else
                side = Vector2i.Zero;

            _entManager.SpawnEntity(setting.Feature, _maps.GridTileToLocal(_gridUid, _grid, anchor));
            interior.Remove(anchor);

            if (setting.Seat is { } seat && Vacant(station))
            {
                PlaceExpeditionSeat(interior, station, -front, seat);
                reserved.Add(station);
            }

            if (theme.Floor is { } floor)
                LayWorkFloor(room, anchor, front, side, new Tile(_tileDefManager[floor].TileId));
        }
        else
        {
            // In a packed room keep the original bench and mark its accessible side.
            var distance = float.MaxValue;
            foreach (var tile in interior)
            {
                var score = Vector2.DistanceSquared(tile, room.Center);
                if (score >= distance || (tile - inside).LengthSquared <= 1 || contents.ContainsKey(tile))
                    continue;

                station = tile;
                distance = score;
            }

            if (theme.Floor is { } floor && station != inside)
                LayWorkFloor(room, station, Vector2i.Up, Vector2i.Zero, new Tile(_tileDefManager[floor].TileId));
        }

        var accent = theme.Accent;
        // Keep the lighting on the grid when a player takes the furniture.
        var unit = _entManager.SpawnEntity(null, _maps.GridTileToLocal(_gridUid, _grid, station));
        _transform.AnchorEntity((unit, _xformQuery.GetComponent(unit)), (_gridUid, _grid));
        var lights = _entManager.System<SharedPointLightSystem>();
        var light = lights.EnsureLight(unit);
        lights.SetColor(unit, accent, light);
        lights.SetCastShadows(unit, false, light);
        lights.SetRadius(unit, 4.5f, light);
        lights.SetEnergy(unit, feature != null ? 0.85f : 0.7f, light);
        lights.SetEnabled(unit, true, light);

        if (station != inside)
        {
            var symbol = feature != null && interior.Contains(station + front) && station + front != inside
                ? station + front : station;
            Mark(symbol, theme.Emblem.Id, accent, zIndex: 2);
            if (setting.Detail is { } detail)
            {
                for (var i = 0; i < 4; i++)
                {
                    var tile = station + ((Direction) (2 * i)).ToIntVec();
                    if (tile == inside || tile == symbol || !interior.Contains(tile) || contents.ContainsKey(tile))
                        continue;

                    Mark(tile, detail.Id, zIndex: 1);
                    break;
                }
            }

            // Inlaid strip from the doorway to the workstation. No decal under the equipment.
            FloodInterior(interior, inside, frontier, previous);
            for (var t = previous[station]; t != inside; t = previous[t])
                Mark(t, "MonoOverlay", accent.WithAlpha(0.35f), zIndex: 0);
        }

        var paint = _expeditionDepth == 0 ? Color.FromHex("#FFE9C7") : Color.FromHex("#B2E7FF");
        Mark(inside, "BoxGreyscale", accent, zIndex: 3);
        Mark(inside, number.ToString(), paint, zIndex: 4);
    }

    private static bool OpenSquare(HashSet<Vector2i> interior, Vector2i tile)
    {
        for (var x = -1; x <= 1; x++)
        for (var y = -1; y <= 1; y++)
        {
            if (!interior.Contains(tile + new Vector2i(x, y)))
                return false;
        }

        return true;
    }

    private static void FloodInterior(HashSet<Vector2i> interior, Vector2i start,
        Queue<Vector2i> frontier, Dictionary<Vector2i, Vector2i> previous)
    {
        frontier.Clear();
        previous.Clear();
        frontier.Enqueue(start);
        previous.Add(start, start);
        while (frontier.TryDequeue(out var tile))
        {
            for (var i = 0; i < 4; i++)
            {
                var next = tile + ((Direction) (2 * i)).ToIntVec();
                if (interior.Contains(next) && previous.TryAdd(next, tile))
                    frontier.Enqueue(next);
            }
        }
    }

    private static bool CanFurnish(DungeonRoom room, HashSet<Vector2i> interior, Vector2i first,
        Vector2i? second, Vector2i inside, Queue<Vector2i> frontier, Dictionary<Vector2i, Vector2i> previous)
    {
        // Test the footprint before spawning. Preserve access to adjacent counters and lockers.
        interior.Remove(first);
        if (second is { } end)
            interior.Remove(end);

        FloodInterior(interior, inside, frontier, previous);
        var valid = previous.Count == interior.Count && HasAccess(first) && (second == null || HasAccess(second.Value));
        interior.Add(first);
        if (second is { } last)
            interior.Add(last);
        return valid;

        bool HasAccess(Vector2i at)
        {
            for (var i = 0; i < 4; i++)
            {
                var next = at + ((Direction) (2 * i)).ToIntVec();
                if (!room.Tiles.Contains(next) || next == first || next == second || interior.Contains(next))
                    continue;

                if (!interior.Contains(next + Vector2i.Right) && !interior.Contains(next + Vector2i.Left) &&
                    !interior.Contains(next + Vector2i.Up) && !interior.Contains(next + Vector2i.Down))
                    return false;
            }
            return true;
        }
    }

    private void PlaceExpeditionSeat(HashSet<Vector2i> interior, Vector2i at, Vector2i facing, EntProtoId prototype)
    {
        var position = _maps.GridTileToLocal(_gridUid, _grid, at);
        EntityUid chair = default;
        foreach (var tile in interior)
        {
            if (!_roomContents!.TryGetValue(tile, out var existing) || !existing.IsValid() ||
                _roomContents.ContainsKey(tile + Vector2i.Left) || _roomContents.ContainsKey(tile + Vector2i.Right) ||
                _roomContents.ContainsKey(tile + Vector2i.Up) || _roomContents.ContainsKey(tile + Vector2i.Down) ||
                !_xformQuery.TryComp(existing, out var transform) || transform.ParentUid != _gridUid)
                continue;

            var anchored = transform.Anchored;
            if (anchored)
                _transform.Unanchor(existing, transform);
            _transform.SetCoordinates(existing, position);
            if (anchored)
                _transform.AnchorEntity((existing, transform), (_gridUid, _grid));
            chair = existing;
            break;
        }

        if (!chair.IsValid())
            chair = _entManager.SpawnEntity(prototype, position);
        _transform.SetLocalRotation(chair, ((Vector2) facing).ToWorldAngle());
    }

    private void LayWorkFloor(DungeonRoom room, Vector2i anchor, Vector2i front, Vector2i side, Tile floor)
    {
        var along = side == Vector2i.Zero ? new Vector2i(front.Y, -front.X) : side;
        var patch = new List<(Vector2i, Tile)>(8);
        for (var x = -1; x <= (side == Vector2i.Zero ? 1 : 2); x++)
        for (var y = 0; y <= 1; y++)
        {
            var tile = anchor + along * x + front * y;
            if (!room.Tiles.Contains(tile) || !_maps.TryGetTileDef(_grid, tile, out var original))
                continue;

            // Leave service tiles, catwalks, lava, conveyors and reinforced flooring intact.
            if (original.ID is "FloorSteel" or "FloorDark" or "FloorWhite" or "FloorSteelMini" or
                "FloorDarkMini" or "FloorWhiteMini" or "FloorSteelDiagonalMini" or "FloorDarkDiagonalMini" or
                "FloorWhiteDiagonalMini" or "FloorSteelMono" or "FloorDarkMono" or "FloorWhiteMono")
                patch.Add((tile, floor));
        }

        _maps.SetTiles(_gridUid, _grid, patch);
    }

    private async Task MarkExpeditionRoutes(Dungeon dungeon)
    {
        // The same colours identify each end of a staircase on both maps.
        for (var i = 0; i < dungeon.StairLandings.Count; i++)
        {
            var landing = dungeon.StairLandings[i];
            var stripe = i == 0 ? Color.FromHex("#FFD073E6") : Color.FromHex("#64E4E7E6");
            Mark(landing + new Vector2i(-1, 1), "WarnCornerGreyscaleNW", stripe);
            Mark(landing + new Vector2i(1, 1), "WarnCornerGreyscaleNE", stripe);
            Mark(landing + new Vector2i(-1, -1), "WarnCornerGreyscaleSW", stripe);
            Mark(landing + new Vector2i(1, -1), "WarnCornerGreyscaleSE", stripe);
            Mark(landing + new Vector2i(-1, 0), "WarnLineGreyscaleW", stripe);
            Mark(landing + new Vector2i(1, 0), "WarnLineGreyscaleE", stripe);
            Mark(landing + new Vector2i(0, 2), "ArrowsGreyscale", stripe);
            Mark(landing + new Vector2i(0, -2), "ArrowsGreyscale", stripe, new Angle(Math.PI));
            await SuspendDungeon();
        }
    }
    // SCM-end

    /// <summary>
    /// <see cref="CorridorDunGen"/>
    /// </summary>
    private async Task PostGen(CorridorDunGen gen, DungeonData data, Dungeon dungeon, HashSet<Vector2i> reservedTiles, Random random)
    {
        if (!data.Tiles.TryGetValue(DungeonDataKey.FallbackTile, out var tileProto))
        {
            LogDataError(typeof(CorridorDunGen));
            return;
        }

        var entrances = new List<Vector2i>(dungeon.Rooms.Count);

        // Grab entrances
        foreach (var room in dungeon.Rooms)
        {
            entrances.AddRange(room.Entrances);
        }

        var edges = _dungeon.MinimumSpanningTree(entrances, random);
        await SuspendDungeon();

        if (!ValidateResume())
            return;

        // TODO: Add in say 1/3 of edges back in to add some cyclic to it.

        var expansion = gen.Width - 2;
        // Okay so tl;dr is that we don't want to cut close to rooms as it might go from 3 width to 2 width suddenly
        // So we will add a buffer range around each room to deter pathfinding there unless necessary
        var deterredTiles = new HashSet<Vector2i>();

        if (expansion >= 1)
        {
            foreach (var tile in dungeon.RoomExteriorTiles)
            {
                for (var x = -expansion; x <= expansion; x++)
                {
                    for (var y = -expansion; y <= expansion; y++)
                    {
                        var neighbor = new Vector2(tile.X + x, tile.Y + y).Floored();

                        if (dungeon.RoomTiles.Contains(neighbor) ||
                            dungeon.RoomExteriorTiles.Contains(neighbor) ||
                            dungeon.Entrances.Contains(neighbor)) // SCM
                        {
                            continue;
                        }

                        deterredTiles.Add(neighbor);
                    }
                }
            }
        }

        foreach (var room in dungeon.Rooms)
        {
            foreach (var entrance in room.Entrances)
            {
                // Just so we can still actually get in to the entrance we won't deter from a tile away from it.
                var normal = (entrance + _grid.TileSizeHalfVector - room.Center).ToWorldAngle().GetCardinalDir().ToIntVec();
                deterredTiles.Remove(entrance + normal);
            }
        }

        var excludedTiles = new HashSet<Vector2i>(dungeon.RoomExteriorTiles);
        excludedTiles.UnionWith(dungeon.RoomTiles);
        var corridorTiles = new HashSet<Vector2i>();

        await _dungeon.GetCorridorNodes(corridorTiles, edges, gen.PathLimit, excludedTiles, tile => // SCM
        {
            var mod = 1f;

            if (corridorTiles.Contains(tile))
            {
                mod *= 0.1f;
            }

            if (deterredTiles.Contains(tile))
            {
                mod *= 2f;
            }

            return mod;
        // SCM-start
        }, _expedition ? this : null);

        if (!ValidateResume())
            return;
        // SCM-end

        WidenCorridor(dungeon, gen.Width, corridorTiles);

        var setTiles = new List<(Vector2i, Tile)>();
        var tileDef = (ContentTileDefinition) _tileDefManager[tileProto];

        foreach (var tile in corridorTiles)
        {
            if (reservedTiles.Contains(tile))
                continue;

            setTiles.Add((tile, _tile.GetVariantTile(tileDef, random)));
        }

        _maps.SetTiles(_gridUid, _grid, setTiles);
        dungeon.CorridorTiles.UnionWith(corridorTiles);
        dungeon.RefreshAllTiles();
        BuildCorridorExterior(dungeon);
    }
}
