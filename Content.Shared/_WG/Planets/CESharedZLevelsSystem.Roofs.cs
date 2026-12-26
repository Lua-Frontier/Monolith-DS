using Content.Shared._SCM.Planets; // SCM
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.Planets;
using Content.Shared.Light.Components;

namespace Content.Shared._CE.ZLevels.Core.EntitySystems;

public abstract partial class CESharedZLevelsSystem
{
    /// <summary>
    /// Whether a tile one layer down is roofed over, so a body above it stands on the roof instead of dropping through:
    /// a roofed tile on a planet layer, or any tile of a vessel there, which is always under cover.
    /// </summary>
    private bool WgRoofedBelow(EntityUid grid, Vector2i tile, bool roofEntity) // SCM
    {
        var map = Transform(grid).MapUid;
        if (!HasComp<WGPlanetLayerComponent>(map))
            return false;

        // SCM-start: a shadow may come from several floors up. Wrecks have the city
        // marker too, but are separate grids with their own real roofs.
        if (roofEntity || grid != map && !HasComp<WGPlanetCityGridComponent>(grid))
            return true;

        if (grid == map && TryComp<SCMPhysicalRoofComponent>(grid, out var physical))
            return physical.Contains(tile);

        return TryComp<RoofComponent>(grid, out var roof) && SCMPhysicalRoofComponent.Contains(roof.Data, tile);
        // SCM-end
    }
}
