using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Server._WG.PlanetCities;
using Content.Server.Parallax;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.PlanetCities;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Light.Components;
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

    private const int TilesPerTick = 64;
    private readonly record struct SupportLoss(EntityUid Map, Vector2 Position, ProtoId<WGFixedCityPrototype>? City, bool Roof);
    private readonly Queue<SupportLoss> _pending = new();
    private readonly HashSet<SupportLoss> _queued = new();
    private readonly Dictionary<EntityUid, List<(Vector2i, Tile)>> _collapse = new();
    private readonly List<List<(Vector2i, Tile)>> _batches = new();
    private readonly HashSet<(EntityUid Grid, Vector2i Tile)> _scheduled = new();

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
            || Transform(grid).MapUid is not { } map || !_levels.TryMapUp(map, out _))
            return;

        TryComp<BiomeComponent>(grid, out var biome);
        foreach (var change in args.Changes)
        {
            if (!change.NewTile.IsEmpty || change.OldTile.IsEmpty
                || biome != null && !_biomes.WgIsPinned((grid, biome), change.GridIndices))
                continue;

            QueueCollapse(new SupportLoss(map, _map.GridTileToWorld(grid, gridComp, change.GridIndices).Position, city?.City, false));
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
        if (_pending.Count == 0)
            return;

        if (!PlanetCVars.NetworksEnabled(_cfg))
        {
            _pending.Clear();
            _queued.Clear();
            return;
        }

        var budget = Math.Min(_pending.Count, TilesPerTick);
        for (var i = 0; i < budget; i++)
        {
            var entry = _pending.Dequeue();
            _queued.Remove(entry);
            CollectCollapse(entry);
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

    private void CollectCollapse(SupportLoss entry)
    {
        if (TerminatingOrDeleted(entry.Map) || !_levels.TryMapUp(entry.Map, out var above))
            return;

        var position = entry.Position;
        if (!entry.Roof && _map.TryFindGridAt(entry.Map, position, out var support, out var supportGrid)
            && !_map.GetTileRef(support, supportGrid, _map.WorldToTile(support, supportGrid, position)).Tile.IsEmpty)
            return;

        if (!_map.TryFindGridAt(above.Owner, position, out var upper, out var upperGrid)
            || !IsCityFloor(upper, out var city)
            || entry.City is { } lowerCity && city.City != lowerCity)
            return;

        var upperTile = _map.WorldToTile(upper, upperGrid, position);
        if (_scheduled.Add((upper, upperTile)))
            GetBatch(upper).Add((upperTile, Tile.Empty));
    }

    private bool IsCityFloor(EntityUid grid, [NotNullWhen(true)] out WGPlanetCityGridComponent? city)
    {
        return TryComp(grid, out city) && !string.IsNullOrEmpty(city.City.Id);
    }
}
