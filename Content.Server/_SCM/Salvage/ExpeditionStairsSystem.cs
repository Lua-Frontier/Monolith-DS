using Content.Server.Destructible;
using Content.Server.Parallax;
using Content.Server.Salvage.Expeditions;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.Construction.EntitySystems;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._SCM.Salvage;

/// <summary>Installs the two permanent stairways after both expedition floors have been generated.</summary>
public sealed partial class ExpeditionStairsSystem : EntitySystem
{
    [Dependency] private AnchorableSystem _anchorable = default!;
    [Dependency] private BiomeSystem _biome = default!;
    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedRoofSystem _roof = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;

    public bool Install(EntityUid surface, EntityUid basement, IReadOnlyList<Vector2i> landings)
    {
        if (landings.Count != 2 || landings[0] == landings[1] ||
            !TryComp<SalvageExpeditionComponent>(surface, out var expedition) || expedition.Basement != basement ||
            !TryComp<SalvageExpeditionBasementComponent>(basement, out var lower) || lower.Surface != surface ||
            lower.StairOpenings.Count != 0 || !_levels.TryMapDown(surface, out var below) || below.Owner != basement ||
            !TryComp<MapGridComponent>(surface, out var ground) || !TryComp<MapGridComponent>(basement, out var floor))
            return false;

        var reserved = new List<Vector2i>(50);
        foreach (var center in landings)
        {
            for (var x = -2; x <= 2; x++)
            for (var y = -2; y <= 2; y++)
            {
                var tile = center + new Vector2i(x, y);
                if (!Clear((surface, ground), tile) || !Clear((basement, floor), tile))
                    return false;

                reserved.Add(tile);
            }
        }

        if (TryComp<BiomeComponent>(surface, out var biome))
            _biome.WgPinTiles((surface, biome), reserved);

        var bedrock = new Tile(_tiles["WGCavernFloorBedrock"].TileId);
        foreach (var center in landings)
        {
            // Both the steps and their foundation must survive damage, or the party can be stranded below.
            _map.SetTile(basement, floor, center, bedrock);
            var stairs = Spawn("MonoCEZLevelLadderRMCFull", _map.GridTileToLocal(basement, floor, center));
            RemComp<DestructibleComponent>(stairs);
            lower.StairOpenings.Add(center);
            _map.SetTile(surface, ground, center, Tile.Empty);
            _roof.SetRoof((surface, ground, null), center, false);
            _roof.SetRoof((basement, floor, null), center, false);
        }

        return true;
    }

    private bool Clear(Entity<MapGridComponent> grid, Vector2i tile)
    {
        return _map.TryGetTileRef(grid, grid.Comp, tile, out var floor) && !floor.Tile.IsEmpty &&
               _anchorable.TileFree(grid, tile, (int) CollisionGroup.MobLayer, (int) CollisionGroup.MobMask);
    }
}
