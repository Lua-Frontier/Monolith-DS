/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared.Doors.Components;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Shared._LuaM.Shuttles;

/// <summary>Use the same hull mask for rendering and remote examination.</summary>
public sealed partial class ShuttleHullSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private ITileDefinitionManager _tiles = default!;

    private Type _thruster = default!;

    // Rendering reuses the mask. Examination always checks the current tile.
    private readonly Dictionary<EntityUid, Dictionary<Vector2i, bool>> _plates = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TileChangedEvent>(InvalidateTiles);
        SubscribeLocalEvent<AnchorStateChangedEvent>(InvalidateAnchor);
        SubscribeLocalEvent<GridRemovalEvent>(Forget);
        // Thruster has separate client and server types with one network registration.
        _thruster = EntityManager.ComponentFactory.GetRegistration("Thruster").Type;
    }

    private void Forget(GridRemovalEvent ev) => _plates.Remove(ev.EntityUid);

    private void InvalidateTiles(ref TileChangedEvent args)
    {
        if (!_plates.TryGetValue(args.Entity, out var cells))
            return;

        foreach (var change in args.Changes)
        {
            var tile = change.GridIndices;
            cells.Remove(tile);
            cells.Remove(tile + Vector2i.Up);
            cells.Remove(tile + Vector2i.Down);
            cells.Remove(tile + Vector2i.Left);
            cells.Remove(tile + Vector2i.Right);
        }
    }

    private void InvalidateAnchor(ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is { } uid && _plates.TryGetValue(uid, out var cells) &&
            TryComp<MapGridComponent>(uid, out var grid))
            cells.Remove(_maps.LocalToTile(uid, grid, args.Transform.Coordinates));
    }

    public bool CachedPlate(Entity<MapGridComponent> grid, Vector2i index)
    {
        if (!_plates.TryGetValue(grid.Owner, out var cells))
            _plates[grid.Owner] = cells = new();

        if (!cells.TryGetValue(index, out var covered))
            cells[index] = covered = Covered(grid, index);

        return covered;
    }

    private bool Covered(Entity<MapGridComponent> grid, Vector2i index)
    {
        if (!_maps.TryGetTileRef(grid, grid.Comp, index, out var tile) || tile.Tile.IsEmpty ||
            _tiles[tile.Tile.TypeId] is ContentTileDefinition { MapAtmosphere: true })
            return false;

        // Preserve the silhouette at the rim, but plate over partitions, airlocks
        // and their wall-mounted devices inside the hull.
        var structure = false;
        var anchored = _maps.GetAnchoredEntities(grid, grid.Comp, index);
        while (anchored.MoveNext(out var uid))
        {
            if (HasComp<GunComponent>(uid) || HasComp(uid, _thruster))
                return false;

            structure |= HasComp<DoorComponent>(uid) ||
                         TryComp<PhysicsComponent>(uid, out var body) && body.Hard &&
                         (body.CollisionLayer & (int) CollisionGroup.Impassable) != 0;
        }

        return !structure || Solid(index + Vector2i.Up) && Solid(index + Vector2i.Down) &&
               Solid(index + Vector2i.Left) && Solid(index + Vector2i.Right);

        bool Solid(Vector2i at) => _maps.TryGetTileRef(grid, grid.Comp, at, out var other) &&
            !other.Tile.IsEmpty && _tiles[other.Tile.TypeId] is not ContentTileDefinition { MapAtmosphere: true };
    }

    public bool Covered(EntityUid target, MapCoordinates position)
    {
        if (Transform(target).GridUid is not { } uid || !TryComp<MapGridComponent>(uid, out var grid))
            return false;

        return Covered((uid, grid), _maps.TileIndicesFor(uid, grid, position));
    }
}
