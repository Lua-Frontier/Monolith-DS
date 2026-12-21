using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.Planets;
using Robust.Shared.Map.Components;

namespace Content.Client.Viewport;

public sealed partial class ScalingViewport
{
    /// <summary>
    /// Whether a planet's air layer below the observer has nothing in view, no grid and no loose entity, so its pass
    /// can be skipped: each pass is a whole render, and from orbit most of the layers are empty sky.
    /// </summary>
    public static bool WgNothingInView(IEntityManager entities, EntityUid map, Box2 view) // LuaM
    {
        if (!entities.HasComponent<WGPlanetLayerComponent>(map)
            || entities.HasComponent<CEZGroundLayerComponent>(map)
            || entities.HasComponent<CEZCloudLayerComponent>(map)
            || !entities.TryGetComponent(map, out MapComponent? mapComp))
            return false;

        // LuaM-start: the city storey is a sparse grid on the map itself, present even
        // far from the city. Keep independent hulls and loose objects in the pass.
        var maps = entities.System<SharedMapSystem>();
        var hull = false;
        maps.FindGridsIntersecting(map, view, ref hull,
            static (EntityUid _, MapGridComponent _, ref bool found) =>
            {
                found = true;
                return false;
            }, approx: true, includeMap: false);
        if (hull)
            return false;

        if (entities.TryGetComponent<MapGridComponent>(map, out var grid))
        {
            // Map grids have no collision AABB. Reject empty chunks before scanning tiles.
            var min = maps.GridTileToChunkIndices(grid, view.BottomLeft.Floored());
            var max = maps.GridTileToChunkIndices(grid, view.TopRight.Floored());
            var hasChunk = false;
            for (var x = min.X; x <= max.X && !hasChunk; x++)
            for (var y = min.Y; y <= max.Y && !hasChunk; y++)
                hasChunk = grid.HasChunk(new Vector2i(x, y));

            if (hasChunk && maps.GetTilesIntersecting(map, grid, view).MoveNext())
                return false;
        }

        return !entities.System<EntityLookupSystem>().AnyEntitiesIntersecting(mapComp.MapId, view);
        // LuaM-end
    }
}
