/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server._CE.ZLevels.Core;
using Content.Server.Shuttles.Components;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Server._LuaM.Planets;

// Adapted from Wolfgate #1100.
public sealed partial class LuaMHoverWarningSystem : EntitySystem
{
    [Dependency] private CEZLevelsSystem _levels = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    private static readonly Vector2i[] Sides = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DoorComponent, DoorStateChangedEvent>(OnDoorStateChanged);
    }

    public void OnHelmLeft(EntityUid pilot, EntityUid console)
    {
        if (TerminatingOrDeleted(pilot) || TerminatingOrDeleted(console)
            || Transform(console).GridUid is not { } grid || !_levels.LuaMHoversOverGround(grid))
            return;

        _popup.PopupEntity(Loc.GetString("luam-flight-hover-helm"), console, pilot, PopupType.LargeCaution);
    }

    private void OnDoorStateChanged(Entity<DoorComponent> door, ref DoorStateChangedEvent args)
    {
        if (args.State == DoorState.Opening && OpensOntoDrop(door))
            _popup.PopupEntity(Loc.GetString("luam-flight-hover-door"), door, PopupType.LargeCaution);
    }

    private bool OpensOntoDrop(EntityUid door)
    {
        var xform = Transform(door);
        if (!xform.Anchored || xform.GridUid is not { } grid || !_levels.LuaMHoversOverGround(grid)
            || !TryComp<MapGridComponent>(grid, out var mapGrid)
            || TryComp<DockingComponent>(door, out var dock) && dock.Docked)
            return false;

        // Opening a shutter over an intact wall or window does not expose the deck.
        var index = _map.TileIndicesFor(grid, mapGrid, xform.Coordinates);
        foreach (var other in _map.GetAnchoredEntities(grid, mapGrid, index))
        {
            if (other != door && !HasComp<DoorComponent>(other)
                && TryComp<PhysicsComponent>(other, out var body) && body.CanCollide && body.Hard
                && (body.CollisionLayer & (int) CollisionGroup.Impassable) != 0)
                return false;
        }

        foreach (var side in Sides)
        {
            if (_map.GetTileRef(grid, mapGrid, index + side).Tile.IsEmpty)
                return true;
        }

        return false;
    }
}
