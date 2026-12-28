using System.Threading.Tasks;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Content.Shared.Procedural.PostGeneration;
using Content.Shared.Storage;
using Robust.Shared.Collections;
using Robust.Shared.Map;

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    /// <summary>
    /// <see cref="EntranceFlankDunGen"/>
    /// </summary>
    private async Task PostGen(EntranceFlankDunGen gen, DungeonData data, Dungeon dungeon, HashSet<Vector2i> reservedTiles, Random random)
    {
        if (!data.Tiles.TryGetValue(DungeonDataKey.FallbackTile, out var tileProto) ||
            !data.SpawnGroups.TryGetValue(DungeonDataKey.EntranceFlank, out var flankProto))
        {
            _sawmill.Error($"Unable to get dungeon data for {nameof(gen)}");
            return;
        }

        var tiles = new List<(Vector2i Index, Tile)>();
        var tileDef = _tileDefManager[tileProto];
        var spawnPositions = new ValueList<Vector2i>(dungeon.Rooms.Count);

        foreach (var room in dungeon.Rooms)
        {
            foreach (var entrance in room.Entrances)
            {
                for (var i = 0; i < 8; i++)
                {
                    var dir = (Direction) i;
                    var neighbor = entrance + dir.ToIntVec();

                    if (!dungeon.RoomExteriorTiles.Contains(neighbor))
                        continue;

                    if (reservedTiles.Contains(neighbor))
                        continue;

                    // SCM-start
                    if (IsBasementBoundary(dungeon, neighbor) || _expeditionPaths?.Contains(neighbor) == true)
                        continue;
                    // SCM-end

                    tiles.Add((neighbor, _tile.GetVariantTile((ContentTileDefinition) tileDef, random)));
                    spawnPositions.Add(neighbor);
                }
            }
        }

        // SCM-start
        if (OpenMinePassages && _expeditionDepth == 0)
        {
            foreach (var opening in dungeon.ExternalEntrances)
            {
                for (var i = 0; i < 4; i++)
                {
                    var side = opening + ((Direction) (2 * i)).ToIntVec();
                    if (!dungeon.CorridorExteriorTiles.Contains(side))
                        continue;

                    tiles.Add((side, _tile.GetVariantTile((ContentTileDefinition) tileDef, random)));
                    spawnPositions.Add(side);
                }
            }
        }
        // SCM-end

        _maps.SetTiles(_gridUid, _grid, tiles);
        var entGroup = _prototype.Index(flankProto);

        foreach (var entrance in spawnPositions)
        {
            // SCM-start
            await SuspendDungeon();
            if (!ValidateResume())
                return;
            // SCM-end

            _entManager.SpawnEntities(_maps.GridTileToLocal(_gridUid, _grid, entrance), EntitySpawnCollection.GetSpawns(entGroup.Entries, random));
        }
    }
}
