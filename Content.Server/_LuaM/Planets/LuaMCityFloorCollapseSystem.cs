using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Server._WG.PlanetCities;
using Content.Server.Parallax;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.PlanetCities;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._LuaM.Planets;

public sealed partial class LuaMCityFloorCollapseSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private BiomeSystem _biomes = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private ITileDefinitionManager _tileDefs = default!;
    [Dependency] private SharedRoofSystem _roof = default!;

    private const int TilesPerTick = 64;
    private const int MaxLooseIsland = 8;
    private static readonly Vector2i[] Sides = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
    private readonly record struct SupportLoss(EntityUid Map, Vector2 Position, ProtoId<WGFixedCityPrototype>? City, bool Roof);
    private readonly Queue<SupportLoss> _pending = new();
    private readonly HashSet<SupportLoss> _queued = new();
    private readonly Dictionary<EntityUid, List<(Vector2i, Tile)>> _collapse = new();
    private readonly List<List<(Vector2i, Tile)>> _batches = new();
    private readonly HashSet<(EntityUid Grid, Vector2i Tile)> _scheduled = new();
    private readonly Queue<(EntityUid Grid, EntityUid Map, Vector2i Hole)> _holes = new();
    private readonly List<Vector2i> _island = new(MaxLooseIsland + 1);

    private List<(Vector2i, Tile)> GetBatch(EntityUid grid)
    {
        if (_collapse.TryGetValue(grid, out var batch))
            return batch;

        if (_collapse.Count == _batches.Count)
            _batches.Add(new List<(Vector2i, Tile)>());
        batch = _batches[_collapse.Count];
        _collapse.Add(grid, batch);
        return batch;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged);
    }

    private void OnTileChanged(ref TileChangedEvent args)
    {
        var grid = args.Entity.Owner;
        if (!IsCityFloor(grid, out var city) && !HasComp<WGPlanetCitiesComponent>(grid))
            return;

        if (!PlanetCVars.NetworksEnabled(_cfg) || !TryComp<MapGridComponent>(grid, out var gridComp)
            || Transform(grid).MapUid is not { } map)
            return;

        TryComp<BiomeComponent>(grid, out var biome);
        foreach (var change in args.Changes)
        {
            if (IsSupportTile(change.NewTile) || !IsSupportTile(change.OldTile)
                || biome != null && !_biomes.WgIsPinned((grid, biome), change.GridIndices))
                continue;

            var position = _map.GridTileToWorldPos(grid, gridComp, change.GridIndices);
            if (city != null)
            {
                if (_levels.TryMapDown(map, out var below)
                    && _map.TryFindGridAt(below.Owner, position, out var under, out var underGrid)
                    && TryComp<RoofComponent>(under, out var roof))
                {
                    _roof.SetRoof((under, underGrid, roof), _map.WorldToTile(under, underGrid, position), false);
                }

                _holes.Enqueue((grid, map, change.GridIndices));
            }

            if (_levels.TryMapUp(map, out _))
                QueueCollapse(new SupportLoss(map, position, city?.City, false));
        }
    }

    public void OnRoofCollapsed(Entity<MapGridComponent, RoofComponent> grid, Vector2i tile)
    {
        if ((!IsCityFloor(grid, out var city) && !HasComp<WGPlanetCitiesComponent>(grid))
            || Transform(grid).MapUid is not { } map || !_levels.TryMapUp(map, out _))
            return;

        QueueCollapse(new SupportLoss(map, _map.GridTileToWorld(grid, grid.Comp1, tile).Position, city?.City, true));
    }

    private void QueueCollapse(SupportLoss entry)
    {
        if (_queued.Add(entry))
            _pending.Enqueue(entry);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_pending.Count == 0 && _holes.Count == 0)
            return;

        if (!PlanetCVars.NetworksEnabled(_cfg))
        {
            _pending.Clear();
            _queued.Clear();
            _holes.Clear();
            return;
        }

        var budget = Math.Min(_pending.Count, TilesPerTick);
        for (var i = 0; i < budget; i++)
        {
            var entry = _pending.Dequeue();
            _queued.Remove(entry);
            CollectCollapse(entry);
        }

        var holeBudget = Math.Min(_holes.Count, Math.Max(TilesPerTick - budget, 8));
        for (var i = 0; i < holeBudget; i++)
        {
            var (grid, map, hole) = _holes.Dequeue();
            if (TerminatingOrDeleted(grid) || !TryComp<MapGridComponent>(grid, out var gridComp)
                || !_levels.TryMapDown(map, out var below))
                continue;

            CollectLooseIsland(grid, gridComp, below.Owner, hole);
            foreach (var side in Sides)
                CollectLooseIsland(grid, gridComp, below.Owner, hole + side);
        }

        try
        {
            foreach (var (grid, tiles) in _collapse)
            {
                if (!TerminatingOrDeleted(grid) && TryComp<MapGridComponent>(grid, out var gridComp))
                    _map.SetTiles(grid, gridComp, tiles);
            }
        }
        finally
        {
            foreach (var batch in _collapse.Values)
                batch.Clear();
            _collapse.Clear();
            _scheduled.Clear();
        }
    }

    private void CollectLooseIsland(EntityUid uid, MapGridComponent grid, EntityUid below, Vector2i start)
    {
        if (_scheduled.Contains((uid, start)) || !_map.TryGetTile(grid, start, out var first) || first.IsEmpty)
            return;

        _island.Clear();
        _island.Add(start);
        for (var i = 0; i < _island.Count; i++)
        {
            var tile = _island[i];
            var position = _map.GridTileToWorldPos(uid, grid, tile);
            if (_map.TryFindGridAt(below, position, out var support, out var supportGrid)
                && IsSupportTile(_map.GetTileRef(support, supportGrid, _map.WorldToTile(support, supportGrid, position)).Tile))
                return;

            foreach (var side in Sides)
            {
                var next = tile + side;
                if (_island.Contains(next) || !_map.TryGetTile(grid, next, out var adjacent) || adjacent.IsEmpty)
                    continue;

                if (_island.Count >= MaxLooseIsland)
                    return;

                _island.Add(next);
            }
        }

        foreach (var tile in _island)
        {
            if (_scheduled.Add((uid, tile)))
                GetBatch(uid).Add((tile, Tile.Empty));
        }
    }

    private void CollectCollapse(SupportLoss entry)
    {
        if (TerminatingOrDeleted(entry.Map) || !_levels.TryMapUp(entry.Map, out var above))
            return;

        var position = entry.Position;
        if (!entry.Roof && _map.TryFindGridAt(entry.Map, position, out var support, out var supportGrid)
            && IsSupportTile(_map.GetTileRef(support, supportGrid, _map.WorldToTile(support, supportGrid, position)).Tile))
            return;

        if (!_map.TryFindGridAt(above.Owner, position, out var upper, out var upperGrid)
            || !IsCityFloor(upper, out var city)
            || entry.City is { } lowerCity && city.City != lowerCity)
            return;

        var upperTile = _map.WorldToTile(upper, upperGrid, position);
        if (_scheduled.Add((upper, upperTile)))
            GetBatch(upper).Add((upperTile, Tile.Empty));
    }

    private bool IsSupportTile(Tile tile) =>
        !tile.IsEmpty && _tileDefs[tile.TypeId] is not ContentTileDefinition { MapAtmosphere: true };

    private bool IsCityFloor(EntityUid grid, [NotNullWhen(true)] out WGPlanetCityGridComponent? city)
    {
        return TryComp(grid, out city) && !string.IsNullOrEmpty(city.City.Id);
    }
}
