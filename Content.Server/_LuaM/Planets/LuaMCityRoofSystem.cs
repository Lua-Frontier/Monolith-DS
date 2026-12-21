/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using System.Numerics;
using Content.Server._WG.PlanetPois;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._LuaM.Planets;
using Content.Shared._WG.Caverns;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.Planets;
using Content.Shared.Doors.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Content.Shared.Tag;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._LuaM.Planets;

// -- Крыша этажа города — это непрозрачные тайлы этажей выше, и только они. Пол верхнего этажа держат стены, двери и окна
// -- этажа под ним в пределах SupportReach тайлов: снятая опора роняет только то, что держала она одна
public sealed partial class LuaMCityRoofSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedRoofSystem _roof = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private ITileDefinitionManager _tileDefs = default!;
    [Dependency] private TagSystem _tags = default!;

    private const int SupportReach = 3;
    // -- Взрыв или выгрузка чанка снимает десятки опор за тик: разбираются понемногу
    private const int LossesPerTick = 8;
    private static readonly ProtoId<TagPrototype> WallTag = "Wall";
    private static readonly ProtoId<TagPrototype> WindowTag = "Window";

    private readonly Queue<(EntityUid Map, Vector2 Position)> _losses = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private readonly List<Vector2> _supports = new();
    private readonly Dictionary<EntityUid, List<(Vector2i, Tile)>> _falling = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged);
        SubscribeLocalEvent<AnchorStateChangedEvent>(OnAnchorChanged);
    }

    private void OnTileChanged(ref TileChangedEvent args)
    {
        var grid = args.Entity;
        // LuaM-start: wrecks also carry the city marker. They are separate grids
        // with their own roofs and never project terrain onto the levels below.
        if (!HasComp<WGPlanetCityGridComponent>(grid) || Transform(grid).MapUid is not { } map
            || grid.Owner != map || !PlanetCVars.NetworksEnabled(_cfg))
        // LuaM-end
            return;

        foreach (var change in args.Changes)
        {
            if (Opaque(change.NewTile) != Opaque(change.OldTile))
                RefreshBelow(map, _map.GridTileToWorldPos(grid, grid.Comp, change.GridIndices));
        }
    }

    // -- Город собран: крыша каждого этажа заново по тому, что реально встало выше (этажей в файле карты больше, чем слоёв у планеты)
    public void RecalculateCity(IEnumerable<(int Depth, EntityUid Grid, HashSet<Vector2i> Tiles, HashSet<Vector2i> Indoor)> floors)
    {
        var covered = new HashSet<Vector2i>();
        var opaque = new List<Vector2i>();
        foreach (var level in floors.GroupBy(floor => floor.Depth).OrderByDescending(level => level.Key))
        {
            opaque.Clear();
            foreach (var (_, uid, tiles, indoor) in level)
            {
                if (!TryComp<MapGridComponent>(uid, out var grid) || !TryComp<RoofComponent>(uid, out var roof))
                    continue;

                // LuaM-start: the roof bits written here are for light only.
                // The actual support on an upper storey is its own floor tile.
                EnsureComp<LuaMPhysicalRoofComponent>(uid);
                // LuaM-end
                indoor.Clear();
                foreach (var index in tiles)
                {
                    var world = WorldTile(uid, grid, index);
                    var roofed = covered.Contains(world);
                    _roof.SetRoof((uid, grid, roof), index, roofed);
                    if (roofed)
                        indoor.Add(index);
                    if (_map.TryGetTile(grid, index, out var tile) && Opaque(tile))
                        opaque.Add(world);
                }

                foreach (var world in covered)
                    _roof.SetRoof((uid, grid, roof), _map.WorldToTile(uid, grid, world + new Vector2(0.5f)), true);

                // -- Проём лестницы посреди крытой комнаты — тоже под крышей, и шахта под ним тоже: иначе по столбу пустых
                // -- клеток до неба на каждый этаж падает дневной свет, как бы темно ни было вокруг
                foreach (var hole in EnclosedHoles(uid, grid, tiles, indoor, covered))
                {
                    _roof.SetRoof((uid, grid, roof), hole, true);
                    opaque.Add(WorldTile(uid, grid, hole));
                }
            }

            covered.UnionWith(opaque);
        }
    }

    // LuaM-start
    /// <summary>
    /// Only city footprints receive projected shadows during generation. Outside
    /// these reservations retain all authored roofs, including the rock over tunnels.
    /// </summary>
    public void RegisterSiteRoofs(EntityUid ground, WGPlanetPoiComponent record)
    {
        if (!TryComp<LuaMPhysicalRoofComponent>(ground, out var physical) ||
            !TryComp<RoofComponent>(ground, out var roof))
            return;

        const int size = RoofComponent.ChunkSize;
        var cities = record.Sites.Where(site => site.City).Select(site => site.Bounds).ToArray();
        physical.Chunks.Clear();
        foreach (var (chunk, bits) in roof.Data)
        {
            var solid = bits;
            var origin = chunk * size;
            foreach (var bounds in cities)
            {
                if (bounds.Contains(Box2i.FromDimensions(origin, new Vector2i(size, size))))
                {
                    solid = 0;
                    break;
                }

                for (var remaining = solid; remaining != 0; remaining &= remaining - 1)
                {
                    var bit = BitOperations.TrailingZeroCount(remaining);
                    if (bounds.ContainsTile(origin + new Vector2i(bit % size, bit / size)))
                        solid &= ~(1UL << bit);
                }
            }

            if (solid != 0)
                physical.Chunks[chunk] = solid;
        }

        Dirty(ground, physical);
    }
    // LuaM-end

    private const int MaxShaftCells = 64;
    private static readonly Vector2i[] Sides = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

    // -- Пустые клетки этажа без потолка над ними, каждая группа которых со всех сторон обнесена крытыми клетками этажа
    private List<Vector2i> EnclosedHoles(EntityUid uid, MapGridComponent grid, HashSet<Vector2i> tiles, HashSet<Vector2i> indoor,
        HashSet<Vector2i> covered)
    {
        var result = new List<Vector2i>();
        var seen = new HashSet<Vector2i>();
        var group = new List<Vector2i>();
        var queue = new Queue<Vector2i>();
        foreach (var room in indoor)
        {
            foreach (var side in Sides)
            {
                var start = room + side;
                if (tiles.Contains(start) || !seen.Add(start) || covered.Contains(WorldTile(uid, grid, start)))
                    continue;

                group.Clear();
                queue.Clear();
                queue.Enqueue(start);
                var enclosed = true;
                while (queue.TryDequeue(out var cell))
                {
                    group.Add(cell);
                    if (group.Count > MaxShaftCells)
                    {
                        enclosed = false;
                        break;
                    }

                    foreach (var next in Sides)
                    {
                        var neighbour = cell + next;
                        if (tiles.Contains(neighbour))
                        {
                            enclosed &= indoor.Contains(neighbour);
                            continue;
                        }

                        if (!covered.Contains(WorldTile(uid, grid, neighbour)) && seen.Add(neighbour))
                            queue.Enqueue(neighbour);
                    }
                }

                if (enclosed)
                    result.AddRange(group);
            }
        }

        return result;
    }

    private Vector2i WorldTile(EntityUid uid, MapGridComponent grid, Vector2i index)
    {
        var world = _map.GridTileToWorldPos(uid, grid, index);
        return new Vector2i((int) MathF.Floor(world.X), (int) MathF.Floor(world.Y));
    }

    private void OnAnchorChanged(ref AnchorStateChangedEvent args)
    {
        if (args.Anchored || args.Transform.GridUid is not { } grid || args.Transform.MapUid is not { } map
            || TerminatingOrDeleted(map) || TerminatingOrDeleted(grid) || !IsRoofGrid(grid, map)
            || !PlanetCVars.NetworksEnabled(_cfg)) // LuaM: ladders are not load-bearing walls.
            return;

        var position = _transform.ToMapCoordinates(args.Transform.Coordinates).Position;
        if (HasComp<IsRoofComponent>(args.Entity) || HasComp<CEZLevelHighGroundComponent>(args.Entity)) // LuaM
            _levels.LuaMCheckSupportAbove(map, position); // LuaM

        if (IsSupport(args.Entity) && HasCoverNear(map, position)) // LuaM
            _losses.Enqueue((map, position));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_losses.Count == 0)
            return;

        for (var i = Math.Min(_losses.Count, LossesPerTick); i > 0; i--)
        {
            var (map, position) = _losses.Dequeue();
            if (!TerminatingOrDeleted(map))
                CollapseAround(map, position);
        }

        foreach (var (grid, tiles) in _falling)
        {
            if (!TerminatingOrDeleted(grid) && TryComp<MapGridComponent>(grid, out var gridComp))
                _map.SetTiles(grid, gridComp, tiles);
        }

        _falling.Clear();
    }

    private void CollapseAround(EntityUid map, Vector2 position)
    {
        CollectSupports(map, position);
        var area = Box2.CenteredAround(position, new Vector2(SupportReach * 2 + 1));

        if (_levels.TryMapUp(map, out var above) && IsSurface(above))
        {
            FindRoofGrids(above, area);
            foreach (var grid in _grids)
            {
                if (!HasComp<WGPlanetCityGridComponent>(grid))
                    continue;

                var tiles = _map.GetTilesIntersecting(grid, grid.Comp, area);
                while (tiles.MoveNext(out var tile))
                {
                    if (Supported(_map.GridTileToWorldPos(grid, grid.Comp, tile.GridIndices)))
                        continue;

                    if (!_falling.TryGetValue(grid, out var falling))
                        _falling[grid] = falling = new List<(Vector2i, Tile)>();
                    falling.Add((tile.GridIndices, Tile.Empty));
                }
            }
        }

        // -- Крыша без этажа над ней (дома-точки интереса) лежит битами на самом этаже
        FindRoofGrids(map, area);
        var grids = _grids.ToArray();
        foreach (var grid in grids)
        {
            if (!TryComp<RoofComponent>(grid, out var roof))
                continue;

            var tiles = _map.GetTilesIntersecting(grid, grid.Comp, area, ignoreEmpty: false);
            while (tiles.MoveNext(out var tile))
            {
                var center = _map.GridTileToWorldPos(grid, grid.Comp, tile.GridIndices);
                // LuaM-start: losing a real roof can leave the light blocked by a higher floor.
                var index = tile.GridIndices;
                if (Supported(center) || !_roof.IsRooved((grid, grid.Comp, roof), index))
                    continue;

                if (TryComp<LuaMPhysicalRoofComponent>(grid, out var physical))
                {
                    if (!physical.Contains(index))
                        continue;

                    var chunk = SharedMapSystem.GetChunkIndices(index, RoofComponent.ChunkSize);
                    physical.Chunks[chunk] &= ~LuaMPhysicalRoofComponent.Bit(index);
                    if (physical.Chunks[chunk] == 0)
                        physical.Chunks.Remove(chunk);
                    Dirty(grid, physical);
                }

                if (!CoveredAbove(map, center))
                    _roof.SetRoof((grid, grid.Comp, roof), index, false);

                _levels.LuaMCheckSupportAbove(map, center);
                // LuaM-end
            }
        }
    }

    private void CollectSupports(EntityUid map, Vector2 position)
    {
        _supports.Clear();
        var area = Box2.CenteredAround(position, new Vector2(SupportReach * 4 + 1));
        FindRoofGrids(map, area);
        foreach (var grid in _grids)
        {
            var tiles = _map.GetTilesIntersecting(grid, grid.Comp, area);
            while (tiles.MoveNext(out var tile))
            {
                var anchored = _map.GetAnchoredEntities((grid, grid.Comp), tile.GridIndices);
                foreach (var ent in anchored)
                {
                    if (!TerminatingOrDeleted(ent) && IsSupport(ent))
                    {
                        _supports.Add(_map.GridTileToWorldPos(grid, grid.Comp, tile.GridIndices));
                        break;
                    }
                }
            }
        }
    }

    private bool Supported(Vector2 tile)
    {
        foreach (var support in _supports)
        {
            if (MathF.Max(MathF.Abs(support.X - tile.X), MathF.Abs(support.Y - tile.Y)) <= SupportReach + 0.01f)
                return true;
        }

        return false;
    }

    // -- Есть ли рядом что ронять: пол города этажом выше или биты крыши на этом этаже. Скалы в чистом поле пропускаются
    private bool HasCoverNear(EntityUid map, Vector2 position)
    {
        var area = Box2.CenteredAround(position, new Vector2(SupportReach * 2 + 1));
        if (_levels.TryMapUp(map, out var above) && IsSurface(above))
        {
            FindRoofGrids(above, area);
            foreach (var grid in _grids)
            {
                if (HasComp<WGPlanetCityGridComponent>(grid))
                    return true;
            }
        }

        FindRoofGrids(map, area);
        foreach (var grid in _grids)
        {
            if (!TryComp<RoofComponent>(grid, out var roof))
                continue;

            var min = _map.WorldToTile(grid, grid.Comp, area.BottomLeft);
            var max = _map.WorldToTile(grid, grid.Comp, area.TopRight);
            var minChunk = SharedMapSystem.GetChunkIndices(Vector2i.ComponentMin(min, max), RoofComponent.ChunkSize);
            var maxChunk = SharedMapSystem.GetChunkIndices(Vector2i.ComponentMax(min, max), RoofComponent.ChunkSize);
            for (var x = minChunk.X; x <= maxChunk.X; x++)
            {
                for (var y = minChunk.Y; y <= maxChunk.Y; y++)
                {
                    if (roof.Data.TryGetValue(new Vector2i(x, y), out var bits) && bits != 0)
                        return true;
                }
            }
        }

        return false;
    }

    private void RefreshBelow(EntityUid map, Vector2 position)
    {
        var covered = CoveredAbove(map, position);
        var level = map;
        while (_levels.TryMapDown(level, out var below) && IsSurface(below))
        {
            covered |= OpaqueAt(level, position);
            FindRoofGrids(below, Box2.CenteredAround(position, new Vector2(0.5f)));
            foreach (var grid in _grids)
            {
                // LuaM-start: a new floor above a workshop must not erase its real roof on removal.
                if (!TryComp<RoofComponent>(grid, out var roof))
                    continue;

                var tile = _map.WorldToTile(grid, grid.Comp, position);
                var solid = TryComp<LuaMPhysicalRoofComponent>(grid, out var physical) && physical.Contains(tile);
                _roof.SetRoof((grid, grid.Comp, roof), tile, covered || solid);
                // LuaM-end
            }

            level = below;
        }
    }

    private bool CoveredAbove(EntityUid map, Vector2 position)
    {
        var level = map;
        while (_levels.TryMapUp(level, out var above))
        {
            if (OpaqueAt(above, position))
                return true;
            level = above;
        }

        return false;
    }

    private bool OpaqueAt(EntityUid map, Vector2 position)
    {
        FindRoofGrids(map, Box2.CenteredAround(position, new Vector2(0.5f)));
        foreach (var grid in _grids)
        {
            if (_map.TryGetTile(grid.Comp, _map.WorldToTile(grid, grid.Comp, position), out var tile) && Opaque(tile))
                return true;
        }

        return false;
    }

    private void FindRoofGrids(EntityUid map, Box2 area)
    {
        _grids.Clear();
        if (!TryComp<MapComponent>(map, out var mapComp))
            return;

        _map.FindGridsIntersecting(mapComp.MapId, area, ref _grids, approx: true, includeMap: true);
        _grids.RemoveAll(grid => !IsRoofGrid(grid, map));
    }

    private bool Opaque(Tile tile) =>
        !tile.IsEmpty && _tileDefs[tile.TypeId] is ContentTileDefinition { Transparent: false, MapAtmosphere: false };

    private bool IsSurface(EntityUid map) => HasComp<WGPlanetLayerComponent>(map) && !HasComp<WGCavernLayerComponent>(map);

    private bool IsRoofGrid(EntityUid grid, EntityUid map) =>
        IsSurface(map) && grid == map; // LuaM: the wreck marker does not make a hull a city floor.

    private bool IsSupport(EntityUid uid) =>
        HasComp<DoorComponent>(uid) || _tags.HasTag(uid, WallTag) || _tags.HasTag(uid, WindowTag);
}
