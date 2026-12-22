/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared.Doors.Components;
using Content.Shared.Physics;
using Content.Shared.Tag;
using Robust.Shared.Physics.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared._LuaM.Shuttles;

/// <summary>Use the same hull mask for rendering and remote examination.</summary>
public sealed partial class ShuttleHullSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;

    [Dependency] private TagSystem _tags = default!;
    private static readonly Vector2i[] Sides = { Vector2i.Up, Vector2i.Down, Vector2i.Left, Vector2i.Right };
    private readonly Dictionary<EntityUid, Dictionary<Vector2i, Cell>> _cells = new();

    private enum Cell : byte
    {
        Space,
        Deck,
        Barrier,
    }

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

    private void Forget(GridRemovalEvent ev) => InvalidateGrid(ev.EntityUid);

    // A single wall can change visibility along an entire row or column.
    private void InvalidateGrid(EntityUid uid)
    {
        _cells.Remove(uid);
        _plates.Remove(uid);
    }

    private void InvalidateTiles(ref TileChangedEvent args) => InvalidateGrid(args.Entity);

    private void InvalidateAnchor(ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is { } uid && _cells.ContainsKey(uid) && IsBarrier(args.Entity))
            InvalidateGrid(uid);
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
        if (!_cells.TryGetValue(grid.Owner, out var cells))
            _cells[grid.Owner] = cells = new();

        var kind = GetCell(index);
        if (kind == Cell.Space)
            return false;

        // Any exterior deck is visible up to and including the first structural barrier.
        // Never flood around corners into a room through a single breach.
        foreach (var side in Sides)
        {
            if (FacesSpace(index, side))
                return false;
        }

        if (kind == Cell.Deck)
            return true;

        var anchored = _maps.GetAnchoredEntities(grid, grid.Comp, index);
        while (anchored.MoveNext(out var uid))
        {
            if (uid is not { } entity)
                continue;

            if (_tags.HasTag(entity, "Diagonal") &&
                (GetCell(index + new Vector2i(-1, -1)) == Cell.Space ||
                 GetCell(index + new Vector2i(1, -1)) == Cell.Space ||
                 GetCell(index + new Vector2i(-1, 1)) == Cell.Space ||
                 GetCell(index + new Vector2i(1, 1)) == Cell.Space))
                return false;

            if (_tags.HasTag(entity, "Wall") &&
                (BehindArmor(Vector2i.Up) || BehindArmor(Vector2i.Down) ||
                 BehindArmor(Vector2i.Left) || BehindArmor(Vector2i.Right)))
                return false;
        }

        return true;

        bool FacesSpace(Vector2i start, Vector2i side)
        {
            var next = start + side;
            while (GetCell(next) == Cell.Deck)
                next += side;
            return GetCell(next) == Cell.Space;
        }

        Cell GetCell(Vector2i at)
        {
            if (cells.TryGetValue(at, out var value))
                return value;

            if (!_maps.TryGetTileRef(grid, grid.Comp, at, out var tile) || tile.Tile.IsEmpty)
                return cells[at] = Cell.Space;

            var fixtures = _maps.GetAnchoredEntities(grid, grid.Comp, at);
            while (fixtures.MoveNext(out var candidate))
            {
                if (candidate is { } obstacle && IsBarrier(obstacle))
                    return cells[at] = Cell.Barrier;
            }

            return cells[at] = Cell.Deck;
        }

        bool BehindArmor(Vector2i outward)
        {
            var mount = index + outward;
            if (GetCell(mount) != Cell.Barrier || !FacesSpace(mount, outward))
                return false;

            var mounts = _maps.GetAnchoredEntities(grid, grid.Comp, mount);
            while (mounts.MoveNext(out var candidate))
            {
                if (candidate is not { } armor || !_tags.HasTag(armor, "LuaMHullArmor"))
                    continue;

                // The armor sprite projects along local +Y.
                var facing = Transform(armor).LocalRotation.RotateVec(Vector2.UnitY);
                if (Vector2.Dot(facing, (Vector2) outward) > 0.99f)
                    return true;
            }

            return false;
        }
    }

    private bool IsBarrier(EntityUid uid)
    {
        if (HasComp<OccluderComponent>(uid) || HasComp<DoorComponent>(uid) ||
            HasComp<GunComponent>(uid) || HasComp(uid, _thruster) || _tags.HasTag(uid, "LuaMHullArmor"))
            return true;

        const int glass = (int) CollisionGroup.DiagonalGlassLayer;
        return TryComp<PhysicsComponent>(uid, out var body) && body.Hard &&
               (body.CollisionLayer & (glass | (int) CollisionGroup.Opaque)) == glass;
    }

    public bool Covered(EntityUid target, MapCoordinates position)
    {
        if (Transform(target).GridUid is not { } uid || !TryComp<MapGridComponent>(uid, out var grid))
            return false;

        return Covered((uid, grid), _maps.TileIndicesFor(uid, grid, position));
    }
}
