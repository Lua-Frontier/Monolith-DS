using Content.Shared._Mono.ShipRepair.Components;
// SCM-start
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.ActionBlocker;
using Content.Shared.Charges.Components;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Interaction.Components;
using System.Diagnostics.CodeAnalysis;
// SCM-end
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using System.Numerics;

namespace Content.Shared._Mono.ShipRepair;

public abstract partial class SharedShipRepairSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!; // SCM

    private List<DoAfterId> _toRemoveIds = new();

    private void InitTool()
    {
        SubscribeLocalEvent<ShipRepairToolComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<ShipRepairToolComponent, ShipRepairDoAfterEvent>(OnRepairDoAfter);
        // SCM-start
        SubscribeLocalEvent<UnremoveableComponent, BeforeRangedInteractEvent>(OnControlClick,
            before: [typeof(SharedVirtualItemSystem)]);
        // SCM-end
    }

    // SCM-start
    // У водителя активной рукой может быть и руль, и рукоятка встроенной турели.
    private void OnControlClick(Entity<UnremoveableComponent> item, ref BeforeRangedInteractEvent args)
    {
        if (args.Handled || !TryComp<VirtualItemComponent>(item, out var grip) ||
            !TryComp<ShipRepairToolComponent>(grip.BlockingEntity, out var tool) ||
            !CanOperate(grip.BlockingEntity, args.User))
            return;

        args.Handled = true;
        RepairAt((grip.BlockingEntity, tool), args.User, args.ClickLocation, mounted: true);
    }

    private void OnAfterInteract(Entity<ShipRepairToolComponent> ent, ref AfterInteractEvent args)
    {
        if (!HasComp<VehicleTurretComponent>(ent))
            RepairAt(ent, args.User, args.ClickLocation, mounted: false);
    }

    private void RepairAt(Entity<ShipRepairToolComponent> ent, EntityUid user, EntityCoordinates clickPos, bool mounted)
    {
        var ourXform = Transform(ent);
        var world = _transform.ToMapCoordinates(clickPos);
        var clickWorld = world.Position;
        var origin = _transform.GetWorldPosition(mounted ? ent.Owner : user);
        if (world.MapId != ourXform.MapID || !(Vector2.Distance(origin, clickWorld) <= ent.Comp.MaxRepairDistance))
            return;

        Entity<MapGridComponent> targetGrid;
        if (mounted)
        {
            if (RepairGrid(clickPos, world) is not { } target)
            {
                _popup.PopupClient(Loc.GetString("ship-repair-tool-no-data"), ent, user, PopupType.MediumCaution);
                return;
            }

            targetGrid = target;
        }
        else if (ourXform.GridUid is { } ownGrid)
            targetGrid = (ownGrid, Comp<MapGridComponent>(ownGrid));
        else
        {
            var grids = new List<Entity<MapGridComponent>>();
            _map.FindGridsIntersecting(ourXform.MapID, Box2.CenteredAround(clickWorld, new Vector2(1.5f)), ref grids, false, false);
            if (grids.Count == 0)
                return;
            targetGrid = grids[0];
        }

        if (!AllowsTool(targetGrid, ent))
        {
            _popup.PopupClient(Loc.GetString("ship-repair-tool-fail-whitelist"), ent, user, PopupType.MediumCaution);
            return;
        }

        if (!TryComp<ShipRepairDataComponent>(targetGrid, out var repairData))
        {
            _popup.PopupClient(Loc.GetString("ship-repair-tool-no-data"), ent, user, PopupType.MediumCaution);
            return;
        }
        // SCM-end

        var gridIndices = _map.CoordinatesToTile(targetGrid, targetGrid.Comp, clickPos);

        if (!TryGetChunk(repairData, gridIndices, out var chunk))
            return;

        // first try repair tile if we can
        if (ent.Comp.EnableTileRepair)
        {
            var relativeIndices = GetRelativeIndices(gridIndices, repairData.ChunkSize);
            var index = relativeIndices.X + relativeIndices.Y * repairData.ChunkSize;

            var storedTile = chunk.Tiles[index];
            var currentTile = _map.GetTileRef(targetGrid, targetGrid.Comp, gridIndices).Tile;

            if (storedTile != currentTile.TypeId && (!mounted || storedTile != Tile.Empty.TypeId)) // SCM
            {
                StartRepair(ent, user, targetGrid, gridIndices, ent.Comp.TileRepairTime * ent.Comp.RepairTimeMultiplier, ent.Comp.TileRepairCost);
                return; // do not attempt anything else
            }
        }

        var alreadyExists = false;
        var notEnoughCharges = false;
        var mostCharges = 0;
        var totalCost = 0;
        var totalDelay = 0f;
        List<int> repairIds = [];
        // try entity repair if we haven't done tile repair
        if (ent.Comp.EnableEntityRepair)
        {
            foreach (var (id, spec) in chunk.Entities)
            {
                if (!TryGetRepairable(ent, repairData, spec, out var repairable)) // SCM
                    continue;

                var delay = repairable.RepairTime * ent.Comp.RepairTimeMultiplier;
                var cost = repairable.RepairCost;

                // only consider it if it's close enough to the clicked location, ignoring reach/visibility
//                 if ((spec.LocalPosition - clickPos.Position).Length() > ent.Comp.EntitySearchRadius) // Commented by SCM
// SCM-start:
                var entityWorldPos = _transform.ToWorldPosition(new EntityCoordinates(targetGrid, spec.LocalPosition));
                if ((entityWorldPos - clickWorld).Length() > ent.Comp.EntitySearchRadius)
// SCM-end.
                    continue;

                var needsRepair = true;
                var origUid = spec.OriginalEntity == null ? (EntityUid?)null : GetEntity(spec.OriginalEntity.Value);
                if (origUid != null && !TerminatingOrDeleted(origUid))
                {
                    var ev = new ShipRepairReinstateQueryEvent(true);
                    RaiseLocalEvent(origUid.Value, ref ev);

                    if (!ev.Handled)
                    {
                        // SCM: leave the original intact until the replacement succeeds.
                        var origXform = Transform(origUid.Value);
                        if (origXform.GridUid != null)
                        {
                            alreadyExists = true;
                            continue;
                        }
                    }
                    needsRepair = ev.Repairable;
                }

                // try repair another if we're already trying to repair this entity
                if (TryComp<DoAfterComponent>(user, out var doAfterComp))
                {
                    var hasIdentical = false;
                    _toRemoveIds.Clear();
                    foreach (var doAfterId in ent.Comp.DoAfters)
                    {
                        if (!doAfterComp.DoAfters.TryGetValue(doAfterId.Index, out var doAfter)
                            || doAfter.Args.Event is not ShipRepairDoAfterEvent repairEv)
                        {
                            _toRemoveIds.Add(doAfterId);
                            continue;
                        }

                        if (repairEv.RepairId is not { } repairList)
                            continue;

                        foreach (var repairId in repairList)
                        {
                            if (repairEv.TargetGridIndices == gridIndices && repairId == id)
                            {
                                hasIdentical = true;
                                break;
                            }
                        }

                        if (hasIdentical)
                            break;
                    }
                    foreach (var remove in _toRemoveIds)
                        ent.Comp.DoAfters.Remove(remove);

                    if (hasIdentical)
                        continue;
                }

                var enough = !_charges.HasInsufficientCharges(ent, cost);
                notEnoughCharges |= !enough;
                if (needsRepair && enough)
                {
                    totalCost += cost;
                    totalDelay += delay;
                    repairIds.Add(id);
                    continue;
                }

                if (cost > mostCharges)
                    mostCharges = cost;
            }
        }
        if (notEnoughCharges)
            _popup.PopupClient(Loc.GetString("ship-repair-tool-insufficient-ammo", ("cost", mostCharges)), ent, user);
        else if (alreadyExists && _net.IsServer && ent.Comp.CheckPreExistingEntities) // else we show it once or twice depending on whether it's in PVS
            _popup.PopupEntity(Loc.GetString("ship-repair-tool-entity-exists"), ent, user, PopupType.SmallCaution);

        if (repairIds.Count != 0)
        {
            totalDelay /= (float)Math.Pow(repairIds.Count, ent.Comp.MultiRepairPower);
            StartRepair(ent, user, targetGrid, gridIndices, totalDelay, totalCost, repairIds);
        }
    }

    private void StartRepair(Entity<ShipRepairToolComponent> tool, EntityUid user, Entity<MapGridComponent> grid, Vector2i tileIndices, float delay, int cost, List<int>? repairId = null)
    {
        var ev = new ShipRepairDoAfterEvent
        {
            TargetGridIndices = tileIndices,
            RepairId = repairId,
            Cost = cost,
            TargetGrid = grid
        };

        var args = new DoAfterArgs(EntityManager, user, delay, ev, tool)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            MovementThreshold = 0.5f,
            // only block if we're trying the exact same
            DuplicateCondition = DuplicateConditions.SameEvent
        };

        if (_doAfter.TryStartDoAfter(args, out var id))
        {
            tool.Comp.DoAfters.Add(id.Value);
            _audio.PlayPredicted(tool.Comp.RepairSound, tool, user);
            // we don't need to spawn it on server, however this makes serverside failures make the effect anyway
            if (_net.IsClient && _timing.IsFirstTimePredicted)
            {
                // needed so it doesn't fall off if in space
                var effect = Spawn(tool.Comp.ConstructEffect, new EntityCoordinates(grid, Vector2.Zero));
                _parent.SetForceParent(effect, new EntityCoordinates(grid, _map.TileCenterToVector(grid, tileIndices)));
            }
        }
    }

    private void OnRepairDoAfter(Entity<ShipRepairToolComponent> ent, ref ShipRepairDoAfterEvent args)
    {
        ent.Comp.DoAfters.Remove(args.DoAfter.Id);
        if (args.Cancelled || args.Handled)
            return;

        if (args.TargetGrid is not { } targetGrid || !TryComp<ShipRepairDataComponent>(targetGrid, out var repairData))
            return;

        // SCM-start
        var mounted = HasComp<VehicleTurretComponent>(ent);
        if (mounted && (!CanOperate(ent, args.User) || !AllowsTool(targetGrid, ent)))
            return;
        // SCM-end

        if (!TryGetChunk(repairData, args.TargetGridIndices, out var chunk))
            return;

        if (_charges.HasInsufficientCharges(ent, args.Cost))
        {
            _popup.PopupEntity(Loc.GetString("ship-repair-tool-insufficient-ammo", ("cost", args.Cost)), ent, args.User);
            return;
        }

        var cost = args.Cost; // SCM
        if (args.RepairId != null)
        {
            // SCM-start
            if (_net.IsClient || !TryComp<MapGridComponent>(targetGrid, out var grid))
                return;
            cost = 0;
            foreach (var id in args.RepairId)
            {
                if (!chunk.Entities.TryGetValue(id, out var spec) ||
                    !TryGetRepairable(ent, repairData, spec, out var repairable) ||
                    repairable.RepairCost > args.Cost - cost)
                    continue;

                var origUid = spec.OriginalEntity == null ? (EntityUid?)null : GetEntity(spec.OriginalEntity.Value);
                EntityUid? replace = null;
                if (origUid != null && !TerminatingOrDeleted(origUid.Value))
                {
                    var ev = new ShipRepairReinstateQueryEvent(true);
                    RaiseLocalEvent(origUid.Value, ref ev);
                    if (!ev.Repairable)
                        continue;
                    if (!ev.Handled)
                    {
                        if (Transform(origUid.Value).GridUid != null)
                            continue;
                        replace = origUid;
                    }
                }

                RestoreEntity((targetGrid, grid), repairData, spec);
                if (replace != null)
                    QueueDel(replace);
                cost += repairable.RepairCost;
                RaiseNetworkEvent(new RepairEntityMessage(GetNetEntity(targetGrid), args.TargetGridIndices, id, spec));
            }
            // SCM-end
        }
        else
        {
            TryRepairTileTile((targetGrid, repairData), args.TargetGridIndices);
        }

        _charges.UseCharges(ent, cost); // SCM
        args.Handled = true;
    }

    // SCM-start
    private bool TryGetRepairable(EntityUid tool, ShipRepairDataComponent data, ShipRepairEntitySpecifier spec,
        [NotNullWhen(true)] out ShipRepairableComponent? repairable)
    {
        repairable = null;
        return _proto.TryIndex(data.EntityPalette[spec.ProtoIndex], out var proto)
               && proto.TryComp(out repairable, Factory)
               && (!proto.TryComp<ShipRepairableRestrictComponent>(out var restriction, Factory)
                   || !_whitelist.IsWhitelistFail(restriction.ToolWhitelist, tool));
    }

    protected void CancelRepairs(Entity<ShipRepairToolComponent> ent)
    {
        // Отмена синхронно удаляет действие из списка УРК.
        foreach (var id in ent.Comp.DoAfters.ToArray())
            _doAfter.Cancel(id);
        ent.Comp.DoAfters.Clear();
    }

    private bool CanOperate(EntityUid tool, EntityUid user)
        => TryComp<VehicleTurretComponent>(tool, out var turret) && turret.Manned && turret.FixedState != null
           && TryComp<VehicleSeatsComponent>(tool, out var seats) && seats.Driver == user
           && TryComp<VehicleOccupantComponent>(user, out var occupant) && occupant.Vehicle == tool
           && TryComp<VehicleIntegrityComponent>(tool, out var hull) && !hull.Wrecked
           && HasComp<LimitedChargesComponent>(tool) && _actionBlocker.CanConsciouslyPerformAction(user);

    private bool AllowsTool(EntityUid grid, EntityUid tool)
        => !TryComp<ShipRepairRestrictComponent>(grid, out var restriction)
           || !_whitelist.IsWhitelistFail(restriction.ToolWhitelist, tool);

    private int StoredTile(ShipRepairDataComponent data, ShipRepairChunk chunk, Vector2i tile)
    {
        var index = GetRelativeIndices(tile, data.ChunkSize);
        return chunk.Tiles[index.X + index.Y * data.ChunkSize];
    }

    // Клик по пробоине в космосе приходит в координатах карты. Выбираем грид по его чертежу.
    private Entity<MapGridComponent>? RepairGrid(EntityCoordinates click, MapCoordinates world)
    {
        if (TryComp<MapGridComponent>(click.EntityId, out var direct) && HasComp<ShipRepairDataComponent>(click.EntityId))
            return (click.EntityId, direct);

        if (_map.TryFindGridAt(world, out var uid, out var grid) && HasComp<ShipRepairDataComponent>(uid))
            return (uid, grid);

        var nearby = new List<Entity<MapGridComponent>>();
        _map.FindGridsIntersecting(world.MapId, Box2.CenteredAround(world.Position, new Vector2(4f)), ref nearby, true, false);
        foreach (var other in nearby)
        {
            var tile = _map.CoordinatesToTile(other, other.Comp, world);
            if (TryComp<ShipRepairDataComponent>(other, out var data) && TryGetChunk(data, tile, out var chunk)
                && StoredTile(data, chunk, tile) != Tile.Empty.TypeId)
                return other;
        }
        return null;
    }
    // SCM-end
}
