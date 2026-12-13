using Content.Shared.NPC;

namespace Content.Server.NPC.Pathfinding;

public sealed class GridPathfindingChunk
{
    // TODO: Make this a 1d array
    [ViewVariables]
    public readonly PathfindingBreadcrumb[,] Points = new PathfindingBreadcrumb[
        (SharedPathfindingSystem.ChunkSize) * SharedPathfindingSystem.SubStep,
        (SharedPathfindingSystem.ChunkSize) * SharedPathfindingSystem.SubStep];

    [ViewVariables]
    public Vector2i Origin;

    [ViewVariables]
    public readonly List<PathPoly>[] Polygons = new List<PathPoly>[SharedPathfindingSystem.ChunkSize * SharedPathfindingSystem.ChunkSize];

    /// <summary>
    /// Store the recalculated polygons to know what needs changing.
    /// </summary>
    // LuaM-start: built in tile index order. Keep value data until we know which tiles changed.
    internal readonly List<(byte Tile, Box2 Box, PathfindingData Data)> BufferPolygons =
        new(SharedPathfindingSystem.ChunkSize * SharedPathfindingSystem.ChunkSize);
    // LuaM-end

    /// <summary>
    /// The relevant polygon for this chunk's portals
    /// </summary>
    [ViewVariables]
    public readonly Dictionary<PathPortal, PathPoly> PortalPolys = new();

    /// <summary>
    /// This chunk's portals.
    /// </summary>
    [ViewVariables]
    public readonly List<PathPortal> Portals = new();

    public GridPathfindingChunk()
    {
        for (var x = 0; x < Polygons.Length; x++)
        {
            Polygons[x] = new List<PathPoly>();
        }
    }
}
