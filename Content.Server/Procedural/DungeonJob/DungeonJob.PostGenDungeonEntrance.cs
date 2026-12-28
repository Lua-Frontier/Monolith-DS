using System.Numerics; // SCM
using System.Threading.Tasks;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Content.Shared.Procedural.PostGeneration;
using Content.Shared.Storage;
using Robust.Shared.Random;
using Content.Shared._SCM.Rng; // SCM

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    // SCM-start
    // An empty tile between the central rooms and the ring may be a sealed courtyard.
    // Require a straight approach from outside the entire footprint.
    private List<Vector2i> SurfaceEntrances(Dungeon dungeon)
    {
        var candidates = new List<Vector2i>();
        var towardShuttle = _dungeon.GetDungeonRotation(_seed).RotateVec(-Vector2.UnitY);
        foreach (var tile in dungeon.CorridorExteriorTiles)
        {
            if ((tile - dungeon.StairLandings[0]).LengthSquared < 25 ||
                (tile - dungeon.StairLandings[1]).LengthSquared < 25)
                continue;

            for (var i = 0; i < 4; i++)
            {
                var outward = ((Direction) (2 * i)).ToIntVec();
                var side = new Vector2i(outward.Y, -outward.X);
                if (!dungeon.CorridorTiles.Contains(tile - outward) ||
                    !dungeon.CorridorExteriorTiles.Contains(tile + side) ||
                    !dungeon.CorridorExteriorTiles.Contains(tile - side) ||
                    _expeditionPaths?.Contains(tile - outward * 2) != true)
                    continue;

                var clear = true;
                for (var distance = 1; distance <= 80; distance++)
                {
                    if (!dungeon.AllTiles.Contains(tile + outward * distance))
                        continue;

                    clear = false;
                    break;
                }

                if (!clear)
                    continue;

                candidates.Add(tile);
                var last = candidates.Count - 1;
                if (Vector2.Dot(tile - candidates[0], towardShuttle) > 0)
                    (candidates[0], candidates[last]) = (tile, candidates[0]);
                break;
            }
        }

        if (candidates.Count >= 2)
        {
            var first = candidates[0];
            candidates.Sort(1, candidates.Count - 1, Comparer<Vector2i>.Create((a, b) =>
                (b - first).LengthSquared.CompareTo((a - first).LengthSquared)));
        }

        return candidates;
    }

    private void ProtectEntranceApproach(Dungeon dungeon, Vector2i door)
    {
        for (var i = 0; i < 4; i++)
        {
            var adjacent = door + ((Direction) (2 * i)).ToIntVec();
            if (dungeon.CorridorTiles.Contains(adjacent))
                _expeditionPaths?.Add(adjacent);
        }
    }
    // SCM-end

    /// <summary>
    /// <see cref="DungeonEntranceDunGen"/>
    /// </summary>
    private async Task PostGen(DungeonEntranceDunGen gen, DungeonData data, Dungeon dungeon, HashSet<Vector2i> reservedTiles, Random random)
    {
        if (!data.Tiles.TryGetValue(DungeonDataKey.FallbackTile, out var tileProto) ||
            !data.SpawnGroups.TryGetValue(DungeonDataKey.Entrance, out var entrance))
        {
            LogDataError(typeof(DungeonEntranceDunGen));
            return;
        }

        var rooms = new List<DungeonRoom>(dungeon.Rooms);
        var roomTiles = new List<Vector2i>();
        var tileDef = (ContentTileDefinition) _tileDefManager[tileProto];

        // SCM-start
        var surface = _expeditionDepth == 0;
        var interior = surface ? dungeon.CorridorTiles : dungeon.RoomTiles;
        var remaining = gen.Count;
        while (rooms.Count > 0 && remaining > 0)
        {
            await SuspendDungeon();
            if (!ValidateResume())
                return;

            if (surface)
            {
                rooms.Clear();
                roomTiles = SurfaceEntrances(dungeon);
            }
            else
            {
                var roomIndex = random.Next(rooms.Count);
                roomTiles.AddRange(rooms[roomIndex].Exterior);
                SeededRandom.Shuffle(random, roomTiles);
                if (_expedition)
                    rooms.RemoveAt(roomIndex);
                else
                    remaining--;
            }
            // SCM-end

            foreach (var tile in roomTiles)
            {
                // SCM-start
                if (_expedition && (dungeon.Entrances.Contains(tile) || dungeon.ExternalEntrances.Contains(tile)))
                    continue;
                // SCM-end

                var isValid = false;

                // Check if one side is dungeon and the other side is nothing.
                for (var j = 0; j < 4; j++)
                {
                    var dir = (Direction) (j * 2);
                    var oppositeDir = dir.GetOpposite();
                    var dirVec = tile + dir.ToIntVec();
                    var oppositeDirVec = tile + oppositeDir.ToIntVec();

                    if (!interior.Contains(dirVec)) // SCM
                    {
                        continue;
                    }

                    if (dungeon.RoomTiles.Contains(oppositeDirVec) ||
                        dungeon.RoomExteriorTiles.Contains(oppositeDirVec) ||
                        dungeon.CorridorExteriorTiles.Contains(oppositeDirVec) ||
                        dungeon.CorridorTiles.Contains(oppositeDirVec))
                    {
                        continue;
                    }

                    // Check if exterior spot free.
                    if (!_anchorable.TileFree((_gridUid, _grid), tile, DungeonSystem.CollisionLayer, DungeonSystem.CollisionMask))
                    {
                        continue;
                    }

                    // Check if interior spot free (no guarantees on exterior but ClearDoor should handle it)
                    if (!_anchorable.TileFree((_gridUid, _grid), dirVec, DungeonSystem.CollisionLayer, DungeonSystem.CollisionMask))
                    {
                        continue;
                    }

                    // Valid pick!
                    isValid = true;

                    // Entrance wew
                    _maps.SetTile(_gridUid, _grid, tile, _tile.GetVariantTile(tileDef, random));
                    // SCM-start
                    if (!surface)
                        ClearDoor(dungeon, _grid, tile);
                    // SCM-end
                    var gridCoords = _maps.GridTileToLocal(_gridUid, _grid, tile);
                    // Need to offset the spawn to avoid spawning in the room.

                    // SCM-start
                    if (!OpenMinePassages)
                    {
                        foreach (var ent in EntitySpawnCollection.GetSpawns(_prototype.Index(entrance).Entries, random))
                            _entManager.SpawnAtPosition(ent, gridCoords);
                    }

                    dungeon.ExternalEntrances.Add(tile);
                    if (surface)
                        ProtectEntranceApproach(dungeon, tile);
                    if (_expedition)
                        remaining--;
                    // SCM-end

                    // Clear out any biome tiles nearby to avoid blocking it
                    foreach (var nearTile in _maps.GetLocalTilesIntersecting(_gridUid, _grid, new Circle(gridCoords.Position, 1.5f), false))
                    {
                        if (dungeon.RoomTiles.Contains(nearTile.GridIndices) ||
                            dungeon.RoomExteriorTiles.Contains(nearTile.GridIndices) ||
                            dungeon.CorridorTiles.Contains(nearTile.GridIndices) ||
                            dungeon.CorridorExteriorTiles.Contains(nearTile.GridIndices))
                        {
                            continue;
                        }

                        _maps.SetTile(_gridUid, _grid, nearTile.GridIndices, _tile.GetVariantTile(tileDef, random));
                    }

                    break;
                }

                if (isValid && (!surface || remaining == 0)) // SCM
                    break;
            }

            roomTiles.Clear();
        }
    }
}
