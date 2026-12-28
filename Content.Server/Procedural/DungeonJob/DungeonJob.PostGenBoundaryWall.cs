using System.Threading.Tasks;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Content.Shared.Procedural.PostGeneration;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    // SCM-start
    // Include corners so that removing an interior partition cannot expose the void.
    private bool IsBasementBoundary(Dungeon dungeon, Vector2i tile)
    {
        if (_expeditionDepth != -1)
            return false;

        for (var x = -1; x <= 1; x++)
        {
            for (var y = -1; y <= 1; y++)
            {
                if (!dungeon.AllTiles.Contains(tile + new Vector2i(x, y)))
                    return true;
            }
        }

        return false;
    }
    // SCM-end

    /// <summary>
    /// <see cref="BoundaryWallDunGen"/>
    /// </summary>
    private async Task PostGen(BoundaryWallDunGen gen, DungeonData data, Dungeon dungeon, HashSet<Vector2i> reservedTiles, Random random)
    {
        if (!data.Tiles.TryGetValue(DungeonDataKey.FallbackTile, out var protoTileDef) ||
            !data.Entities.TryGetValue(DungeonDataKey.Walls, out var wall))
        {
            _sawmill.Error($"Error finding dungeon data for {nameof(gen)}");
            return;
        }

        var tileDef = _tileDefManager[protoTileDef];
        var tiles = new List<(Vector2i Index, Tile Tile)>(dungeon.RoomExteriorTiles.Count + dungeon.CorridorExteriorTiles.Count); // SCM

        if (!data.Entities.TryGetValue(DungeonDataKey.CornerWalls, out var cornerWall))
        {
            cornerWall = wall;
        }

        if (cornerWall == default)
        {
            cornerWall = wall;
        }

        // Spawn wall outline
        // - Tiles first
        foreach (var neighbor in dungeon.RoomExteriorTiles)
        {
            DebugTools.Assert(!dungeon.RoomTiles.Contains(neighbor));

            if (dungeon.Entrances.Contains(neighbor) || _expedition && dungeon.ExternalEntrances.Contains(neighbor)) // SCM
                continue;

            if (!_anchorable.TileFree((_gridUid, _grid), neighbor, DungeonSystem.CollisionLayer, DungeonSystem.CollisionMask))
                continue;

            tiles.Add((neighbor, _tile.GetVariantTile((ContentTileDefinition) tileDef, random)));
        }

        foreach (var index in dungeon.CorridorExteriorTiles)
        {
            if (dungeon.RoomTiles.Contains(index) || _expedition && dungeon.ExternalEntrances.Contains(index)) // SCM
                continue;

            if (!_anchorable.TileFree((_gridUid, _grid), index, DungeonSystem.CollisionLayer, DungeonSystem.CollisionMask))
                continue;

            tiles.Add((index, _tile.GetVariantTile((ContentTileDefinition)tileDef, random)));
        }

        // SCM-start
        HashSet<Vector2i>? perimeter = null;
        if (_expeditionDepth == -1)
        {
            perimeter = new HashSet<Vector2i>();
            var bedrock = new Tile(_tileDefManager["WGCavernFloorBedrock"].TileId);
            for (var i = 0; i < tiles.Count; i++)
            {
                var tile = tiles[i].Index;
                if (!IsBasementBoundary(dungeon, tile))
                    continue;

                perimeter.Add(tile);
                tiles[i] = (tile, bedrock);
            }
        }
        // SCM-end

        _maps.SetTiles(_gridUid, _grid, tiles);

        // SCM-start
        // Only use a wall created here. Windows, doors, random posters and lights keep their places.
        HashSet<Vector2i>? signs = null;
        if (_expeditionDepth != null && _gen.ExpeditionInterior != null)
        {
            signs = new();
            foreach (var room in dungeon.Rooms)
            {
                var b = room.Bounds;
                var center = b.Left + (b.Right - b.Left) / 2;
                for (var dx = 0; dx <= b.Right - b.Left; dx++)
                {
                    var x = center + (dx % 2 == 0 ? -dx / 2 : (dx + 1) / 2);
                    var tile = new Vector2i(x, b.Top + 1);
                    if (!room.Exterior.Contains(tile) || !room.Tiles.Contains(tile + Vector2i.Down) ||
                        dungeon.Entrances.Contains(tile) || dungeon.ExternalEntrances.Contains(tile) ||
                        _lookup.GetEntitiesIntersecting(_gridUid, new Box2(tile, tile + Vector2i.One).Enlarged(-0.1f)).Count != 0)
                        continue;

                    signs.Add(tile);
                    break;
                }
            }
        }
        // SCM-end

        // Double iteration coz we bulk set tiles for speed.
        for (var i = 0; i < tiles.Count; i++)
        {
            var index = tiles[i];

            if (!_anchorable.TileFree((_gridUid, _grid), index.Index, DungeonSystem.CollisionLayer, DungeonSystem.CollisionMask))
                continue;

            // If no cardinal neighbors in dungeon then we're a corner.
            var isCorner = true;

            for (var x = -1; x <= 1; x++)
            {
                for (var y = -1; y <= 1; y++)
                {
                    if (x != 0 && y != 0)
                    {
                        continue;
                    }

                    var neighbor = new Vector2i(index.Index.X + x, index.Index.Y + y);

                    if (dungeon.RoomTiles.Contains(neighbor) || dungeon.CorridorTiles.Contains(neighbor))
                    {
                        isCorner = false;
                        break;
                    }
                }

                if (!isCorner)
                    break;
            }

            // SCM-start
            var prototype = isCorner ? cornerWall : wall;
            if (perimeter?.Contains(index.Index) == true)
                prototype = "WallConcreteIndestructible";

            _entManager.SpawnEntity(prototype, _maps.GridTileToLocal(_gridUid, _grid, index.Index));
            if (signs?.Remove(index.Index) == true)
                _entManager.SpawnEntity(_gen.ExpeditionInterior!.Sign, _maps.GridTileToLocal(_gridUid, _grid, index.Index));
            // SCM-end

            if (i % 20 == 0)
            {
                await SuspendDungeon();

                if (!ValidateResume())
                    return;
            }
        }
    }
}
