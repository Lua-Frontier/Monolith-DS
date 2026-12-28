using System.Linq;
using System.Threading.Tasks;
using Content.Server.NodeContainer;
using Content.Shared.NodeContainer;
using Content.Shared.Procedural;
using Content.Shared.Procedural.PostGeneration;
using Robust.Shared.Random;
using Content.Shared._SCM.Rng; // SCM

namespace Content.Server.Procedural.DungeonJob;

public sealed partial class DungeonJob
{
    /// <summary>
    /// <see cref="AutoCablingDunGen"/>
    /// </summary>
    private async Task PostGen(AutoCablingDunGen gen, DungeonData data, Dungeon dungeon, HashSet<Vector2i> reservedTiles, Random random)
    {
        if (!data.Entities.TryGetValue(DungeonDataKey.Cabling, out var ent))
        {
            LogDataError(typeof(AutoCablingDunGen));
            return;
        }

        // There's a lot of ways you could do this.
        // For now we'll just connect every LV cable in the dungeon.
        var cableTiles = new HashSet<Vector2i>();
        // SCM-start
        var allTiles = new HashSet<Vector2i>(dungeon.CorridorTiles.Count + dungeon.RoomTiles.Count +
                                             dungeon.RoomExteriorTiles.Count + dungeon.CorridorExteriorTiles.Count);
        allTiles.UnionWith(dungeon.CorridorTiles);
        // SCM-end
        allTiles.UnionWith(dungeon.RoomTiles);
        allTiles.UnionWith(dungeon.RoomExteriorTiles);
        allTiles.UnionWith(dungeon.CorridorExteriorTiles);
        var nodeQuery = _entManager.GetEntityQuery<NodeContainerComponent>();

        // Gather existing nodes
        var visited = 0; // SCM
        foreach (var tile in allTiles)
        {
            // SCM-start
            if (_expedition && ++visited % 128 == 0)
                await SuspendDungeon();
            // SCM-end

            var anchored = _maps.GetAnchoredEntities(_gridUid, _grid, tile);

            while (anchored.MoveNext(out var anc))
            {
                if (!nodeQuery.TryGetComponent(anc, out var nodeContainer) ||
                   !nodeContainer.Nodes.ContainsKey("power"))
                {
                    continue;
                }

                cableTiles.Add(tile);
                break;
            }
        }

        // Iterating them all might be expensive.
        await SuspendDungeon();

        if (!ValidateResume())
            return;

        if (cableTiles.Count <= 0) // Frontier: empty check
            return; // Frontier: empty check

        var startNodes = new List<Vector2i>(cableTiles);
        SeededRandom.Shuffle(random, startNodes); // SCM
        var start = startNodes[0];
        var remaining = new HashSet<Vector2i>(startNodes);
        var frontier = new PriorityQueue<Vector2i, float>();
        frontier.Enqueue(start, 0f);
        // SCM-start
        // A root has no incoming direction. Keep the route and cost in one entry per tile.
        var paths = new Dictionary<Vector2i, (Vector2i From, float Cost, Direction Direction)>(allTiles.Count)
        {
            [start] = (default, 0f, Direction.Invalid),
        };
        // SCM-end

        while (remaining.Count > 0)
        {
            // SCM-start
            if (_expedition && ++visited % 128 == 0)
                await SuspendDungeon();
            // SCM-end

            if (frontier.Count == 0)
            {
                var newStart = remaining.First();
                frontier.Enqueue(newStart, 0f);
                paths[newStart] = (default, 0f, Direction.Invalid); // SCM
            }

            var node = frontier.Dequeue();
            var path = paths[node]; // SCM

            if (remaining.Remove(node))
            {
                var weh = node;

                while (paths.TryGetValue(weh, out var link) && link.Direction != Direction.Invalid) // SCM
                {
                    cableTiles.Add(weh);
                    weh = link.From; // SCM

                    if (weh == start)
                        break;
                }
            }

            if (!_maps.TryGetTileRef(_gridUid, _grid, node, out var tileRef) || tileRef.Tile.IsEmpty)
            {
                continue;
            }

            for (var i = 0; i < 4; i++)
            {
                var dir = (Direction) (i * 2);

                var neighbor = node + dir.ToIntVec();
                // SCM-start
                if (_expeditionDepth == 0 && dungeon.StairLandings.Contains(neighbor))
                    continue;
                // SCM-end
                var tileCost = 1f;

                // Prefer straight lines.
                if (path.Direction != dir) // SCM
                {
                    tileCost *= 1.1f;
                }

                if (cableTiles.Contains(neighbor))
                {
                    tileCost *= 0.1f;
                }

                // Prefer tiles without walls on them
                if (HasWall(neighbor))
                {
                    tileCost *= 20f;
                }

                // SCM-start
                var gScore = path.Cost + tileCost;

                if (paths.TryGetValue(neighbor, out var next) && gScore >= next.Cost)
                {
                    continue;
                }

                paths[neighbor] = (node, gScore, dir);
                // SCM-end
                frontier.Enqueue(neighbor, gScore);
            }
        }

        var spawned = 0; // SCM
        foreach (var tile in cableTiles)
        {
            if (reservedTiles.Contains(tile))
                continue;

            var anchored = _maps.GetAnchoredEntities(_gridUid, _grid, tile);
            var found = false;

            while (anchored.MoveNext(out var anc))
            {
                if (!nodeQuery.TryGetComponent(anc, out var nodeContainer) ||
                    !nodeContainer.Nodes.ContainsKey("power"))
                {
                    continue;
                }

                found = true;
                break;
            }

            if (found)
                continue;

            _entManager.SpawnEntity(ent, _maps.GridTileToLocal(_gridUid, _grid, tile));
            // SCM-start
            if (_expedition && ++spawned % 8 == 0)
                await SuspendDungeon();
            // SCM-end
        }
    }
}
