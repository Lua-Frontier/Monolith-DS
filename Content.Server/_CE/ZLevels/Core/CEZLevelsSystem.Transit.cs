/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Server._CE.ZLevels.Core.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.LandingGuide; // LuaM
using Content.Shared._WG.PlanetCities; // LuaM
using Content.Shared._WG.Planets; // LuaM
using Content.Shared.Light.Components; // LuaM
using Robust.Server.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics; // LuaM
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Server._CE.ZLevels.Core;

public sealed partial class CEZLevelsSystem
{
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private DockingSystem _dockSystem = default!;
    [Dependency] private ShuttleConsoleSystem _console = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private PvsOverrideSystem _pvsOverride = default!;

    private void InitializeTransit()
    {
        SubscribeLocalEvent<GridAddEvent>(OnGridAdd);
        SubscribeLocalEvent<MapGridComponent, EntParentChangedMessage>(OnGridParentChanged);
        SubscribeLocalEvent<CEZTransitMapComponent, ComponentShutdown>(OnTransitMapShutdown);
        SubscribeLocalEvent<PostGridSplitEvent>(LuaMOnFallingDebrisSplit); // LuaM
    }

    /// <summary>
    /// A convoy layer map is going away: unlink its neighbours so the stack doesn't
    /// dangle, and promote a survivor to lead if the departing layer was driving.
    /// </summary>
    private void OnTransitMapShutdown(Entity<CEZTransitMapComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.TransitBelow is { } below && TryComp<CEZTransitMapComponent>(below, out var belowComp))
        {
            belowComp.TransitAbove = null;
            if (ent.Comp.ConvoyLead)
                belowComp.ConvoyLead = true;
            Dirty(below, belowComp);
        }

        if (ent.Comp.TransitAbove is { } above && TryComp<CEZTransitMapComponent>(above, out var aboveComp))
        {
            aboveComp.TransitBelow = null;
            if (ent.Comp.ConvoyLead && ent.Comp.TransitBelow == null)
                aboveComp.ConvoyLead = true;
            Dirty(above, aboveComp);
        }
    }

    private void OnGridAdd(GridAddEvent ev)
    {
        RefreshGridZPhysics(ev.EntityUid);
    }

    private void OnGridParentChanged(Entity<MapGridComponent> ent, ref EntParentChangedMessage args)
    {
        RefreshGridZPhysics(ent);
    }

    private void SweepMapGridsForZPhysics(EntityUid mapUid)
    {
        var children = Transform(mapUid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (HasComp<MapGridComponent>(child))
                RefreshGridZPhysics(child);
        }
    }

    private void RefreshGridZPhysics(EntityUid grid)
    {
        if (HasComp<MapComponent>(grid) || TerminatingOrDeleted(grid))
            return;

        var mapUid = Transform(grid).MapUid;
        var onZLevels = HasComp<CEZMapComponent>(mapUid) || HasComp<CEZTransitMapComponent>(mapUid);

        if (!onZLevels)
        {
            RemComp<CEZGridFallerComponent>(grid);
            return;
        }

        EnsureComp<CEZPhysicsComponent>(grid);
        WgRefreshOrbitParking(grid, mapUid); // WOLFGATE(Planets): a grid on a planet orbit layer holds its height instead of sinking.

        if (!HasComp<CEZGridFallerComponent>(grid))
        {
            var faller = AddComp<CEZGridFallerComponent>(grid);
            faller.GravityTime = _timing.CurTime + TimeSpan.FromSeconds(faller.GridGravityGraceSeconds);
        }
    }

    /// <inheritdoc/>
    protected override bool TryMoveGrid(Entity<MapGridComponent> grid,
        Entity<CEZMapComponent, MapComponent> targetMap,
        int offset)
    {
        if (WgRefusesLevelHop(grid, (targetMap.Owner, targetMap.Comp1))) // WOLFGATE(Planets): hulls leave orbit through transit and never hop below ground.
            return false;

        var movedGrids = CollectGridSet(grid);
        MoveGridSetToMap(movedGrids, targetMap.Owner, offset, targetMap.Comp1.Depth);

        return true;
    }

    /// <summary>
    /// Collects the grid and everything docked to it, dropping members that aren't on
    /// the same map (docked chains can span maps in degenerate cases).
    /// </summary>
    private HashSet<EntityUid> CollectGridSet(EntityUid grid)
    {
        var sourceMap = Transform(grid).MapUid;

        var movedGrids = new HashSet<EntityUid>();
        _shuttle.GetAllDockedShuttles(grid, movedGrids);
        movedGrids.Add(grid);
        movedGrids.RemoveWhere(uid => Transform(uid).MapUid != sourceMap);

        return movedGrids;
    }

    /// <summary>
    /// One z-level's worth of a convoy about to enter transit: the source map, its
    /// depth, the grid that will define the layer's transit map progress, and every
    /// grid moving with it.
    /// </summary>
    private readonly record struct CEConvoyEntryLayer(EntityUid SourceMap, int Depth, EntityUid Primary, HashSet<EntityUid> Grids);

    /// <summary>
    /// Groups the driving grid's z-network (plus every member's docked set) into
    /// layers by source z-level, ordered bottom-up. A grid without a network yields
    /// a single layer — identical to the old docked-set behaviour.
    /// </summary>
    private List<CEConvoyEntryLayer> CollectConvoyLayers(Entity<MapGridComponent> grid)
    {
        var layers = new Dictionary<EntityUid, CEConvoyEntryLayer>();

        void AddMember(EntityUid member)
        {
            if (Transform(member).MapUid is not { } map || !TryComp<CEZMapComponent>(map, out var zMap))
                return;

            if (!layers.TryGetValue(map, out var layer))
                layers[map] = layer = new CEConvoyEntryLayer(map, zMap.Depth, member, new HashSet<EntityUid>());

            layer.Grids.UnionWith(CollectGridSet(member));

            // The driving grid always fronts its own layer.
            if (member == grid.Owner)
                layers[map] = layer with { Primary = member };
        }

        if (TryGetGridNetwork(grid, out var network))
        {
            foreach (var member in network.Comp.Grids)
                AddMember(member);
        }

        // Ensures the driving grid's layer exists even without a network, and claims
        // layer-primary for it when it does have one.
        AddMember(grid);

        var result = new List<CEConvoyEntryLayer>(layers.Values);
        result.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        return result;
    }

    /// <summary>
    /// Every transit map in the convoy containing <paramref name="transitMap"/>,
    /// ordered bottom-up. A lone transit map yields a single-element list.
    /// </summary>
    private List<EntityUid> GetConvoyMaps(EntityUid transitMap)
    {
        var maps = new List<EntityUid> { transitMap };
        var seen = new HashSet<EntityUid> { transitMap };

        var cursor = transitMap;
        while (TryComp<CEZTransitMapComponent>(cursor, out var t)
               && t.TransitBelow is { } below
               && !TerminatingOrDeleted(below)
               && seen.Add(below))
        {
            maps.Insert(0, below);
            cursor = below;
        }

        cursor = transitMap;
        while (TryComp<CEZTransitMapComponent>(cursor, out var t)
               && t.TransitAbove is { } above
               && !TerminatingOrDeleted(above)
               && seen.Add(above))
        {
            maps.Add(above);
            cursor = above;
        }

        return maps;
    }

    /// <summary>Every grid currently on a map (a transit map hosts exactly one set).</summary>
    private HashSet<EntityUid> CollectGridsOnMap(EntityUid mapUid)
    {
        var grids = new HashSet<EntityUid>();
        var children = Transform(mapUid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (_mapGridQuery.HasComp(child))
                grids.Add(child);
        }

        return grids;
    }

    /// <summary>
    /// The full set a grid moves with: every grid on every layer of its transit
    /// convoy when in convoy transit, otherwise its same-map docked set.
    /// </summary>
    public HashSet<EntityUid> CollectTransitSet(EntityUid grid)
    {
        if (Transform(grid).MapUid is { } map
            && TryComp<CEZTransitMapComponent>(map, out var transit)
            && (transit.TransitAbove != null || transit.TransitBelow != null))
        {
            var set = new HashSet<EntityUid>();
            foreach (var convoyMap in GetConvoyMaps(map))
                set.UnionWith(CollectGridsOnMap(convoyMap));
            return set;
        }

        return CollectGridSet(grid);
    }

    /// <summary>
    /// Re-checks every transit convoy against current z-grid-network membership and splits
    /// any stack whose layers are no longer held together — a connector destroyed mid-flight,
    /// a hull tile blown out. Each severed fragment gets its own lead and falls independently
    /// from there (its followers already track the lead's velocity, so the split doesn't reset
    /// their speed). Called by <see cref="CEZGridConnectorSystem"/> after it reconciles networks.
    /// </summary>
    public void RevalidateTransitConvoys()
    {
        // 1. Sever the link between any two stacked transit layers whose grids no longer
        //    share a z-grid network — the connector that bridged them is gone.
        var query = EntityQueryEnumerator<CEZTransitMapComponent>();
        while (query.MoveNext(out var uid, out var transit))
        {
            if (transit.TransitBelow is not { } below ||
                TerminatingOrDeleted(below) ||
                !TryComp<CEZTransitMapComponent>(below, out var belowComp))
            {
                continue;
            }

            if (SameConvoyNetwork(uid, below))
                continue;

            transit.TransitBelow = null;
            belowComp.TransitAbove = null;
            Dirty(uid, transit);
            Dirty(below, belowComp);
        }

        // 2. Every resulting sub-stack needs exactly one lead to drive its fall.
        var leadQuery = EntityQueryEnumerator<CEZTransitMapComponent>();
        while (leadQuery.MoveNext(out var uid, out var transit))
        {
            // Walk each stack once, from its bottom (the layer with nothing linked below).
            if (transit.TransitBelow == null)
                EnsureConvoyLead(uid);
        }
    }

    /// <summary>Whether the grid layers on two transit maps are still in the same z-grid network.</summary>
    private bool SameConvoyNetwork(EntityUid mapA, EntityUid mapB)
    {
        if (!TryGetAnyGrid(mapA, out var gridA) || !TryGetAnyGrid(mapB, out var gridB))
            return false; // a layer with no grids can't hold the stack together

        return TryGetGridNetwork(gridA, out var netA)
               && TryGetGridNetwork(gridB, out var netB)
               && netA.Owner == netB.Owner;
    }

    private bool TryGetAnyGrid(EntityUid mapUid, out EntityUid grid)
    {
        var children = Transform(mapUid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (_mapGridQuery.HasComp(child))
            {
                grid = child;
                return true;
            }
        }

        grid = default;
        return false;
    }

    /// <summary>Ensures the transit sub-stack rooted at <paramref name="bottomMap"/> has exactly one lead.</summary>
    private void EnsureConvoyLead(EntityUid bottomMap)
    {
        var maps = GetConvoyMaps(bottomMap);

        var haveLead = false;
        foreach (var m in maps)
        {
            if (!TryComp<CEZTransitMapComponent>(m, out var t) || !t.ConvoyLead)
                continue;

            if (!haveLead)
            {
                haveLead = true; // keep the first
            }
            else
            {
                t.ConvoyLead = false; // a split can strand two leads in one stack — demote extras
                Dirty(m, t);
            }
        }

        if (haveLead || maps.Count == 0)
            return;

        // No lead survived in this fragment — promote its bottom layer to drive the fall.
        if (TryComp<CEZTransitMapComponent>(maps[0], out var lead))
        {
            lead.ConvoyLead = true;
            Dirty(maps[0], lead);
        }
    }

    /// <summary>
    /// Moves a set of grids to another map.
    /// </summary>
    private void MoveGridSetToMap(HashSet<EntityUid> movedGrids, EntityUid targetMap, int offset, int depth)
    {
        WgAdoptStanders(movedGrids); // WOLFGATE(Planets): crates and players the ground layer still owns ride the hull off the planet.

        foreach (var gridUid in movedGrids)
        {
            var beforeEv = new CEZLevelBeforeMapMoveEvent(offset, depth);
            RaiseLocalEvent(gridUid, ref beforeEv);
        }

        foreach (var gridUid in movedGrids)
        {
            var xform = Transform(gridUid);
            var worldPos = _transform.GetWorldPosition(xform);
            var worldRot = _transform.GetWorldRotation(xform);

            WgDestroyRiderContacts(gridUid); // WOLFGATE(Planets): riders' contacts with the old map must not survive the move.
            // The map change wipes joints and can reset momentum, so save and restore it.
            var linVel = Vector2.Zero;
            var angVel = 0f;
            TryComp<PhysicsComponent>(gridUid, out var body);
            if (body != null)
            {
                linVel = body.LinearVelocity;
                angVel = body.AngularVelocity;
            }

            _transform.SetCoordinates(gridUid, xform, new EntityCoordinates(targetMap, worldPos), rotation: worldRot);

            if (body != null)
            {
                _physics.SetLinearVelocity(gridUid, linVel, body: body);
                _physics.SetAngularVelocity(gridUid, angVel, body: body);
            }
        }

        var ev = new CEZLevelMapMoveEvent(offset, depth);
        foreach (var gridUid in movedGrids)
        {
            _dockSystem.RedockDocks(gridUid);
            _console.RefreshShuttleConsoles(gridUid);

            RaiseLocalEvent(gridUid, ref ev);
            RaiseZMoveEventOnPassengers(gridUid, ref ev);
        }
    }

    /// <summary>
    /// Notifies everything riding the grid about the z-level change so cached values
    /// like <see cref="CEZPhysicsComponent.CurrentZLevel"/> stay correct.
    /// </summary>
    private void RaiseZMoveEventOnPassengers(EntityUid uid, ref CEZLevelMapMoveEvent ev)
    {
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (ZPhysicsQuery.HasComp(child))
                RaiseLocalEvent(child, ref ev);

            RaiseZMoveEventOnPassengers(child, ref ev);
        }
    }

    // === WARNING: A severe amount of this system was written with the assistance of LLMs. Expect bugs, inconsistent behaviour, and potentially stupid mistakes. ===
    // === While this system was manually reviewed and tested, I have no way of knowing entirely if it will fully hold up without live usage. ===

    /// <summary>
    /// Moves a grid (and its docked set) into a fresh transit map.
    /// </summary>
    public bool TryEnterTransit(Entity<MapGridComponent> grid, float? startProgress = null, bool preferUpperGap = false)
    {
        var xform = Transform(grid);

        if (xform.MapUid is not { } currentMap)
            return false;

        if (!WgIsFlyableGrid(grid)) // WOLFGATE(Planets): planet ground is the map's own grid; moving it stops physics server-wide.
            return false;

        if (HasComp<CEZTransitMapComponent>(currentMap))
            return false; // Already in transit.

        if (!HasComp<CEZMapComponent>(currentMap))
            return false;

        var layers = CollectConvoyLayers(grid);
        if (layers.Count == 0)
            return false;

        // WOLFGATE(Planets) START: nothing in the convoy may be a map's own grid either.
        foreach (var layer in layers)
        {
            foreach (var member in layer.Grids)
            {
                if (!WgIsFlyableGrid(member))
                    return false;
            }
        }
        // WOLFGATE END

        // Direction is decided for the whole convoy: descending needs a level below
        // the BOTTOM layer, climbing needs one above the TOP layer. Every interior
        // layer's gap is bounded by its neighbours' source maps, so only the two
        // extremes can fail.
        var hasBelow = TryMapDown(layers[0].SourceMap, out var wgBelow) && !WgClosedToHulls(wgBelow); // WOLFGATE(Planets): hulls never descend below a planet's ground.
        var hasAbove = TryMapUp(layers[^1].SourceMap, out _);

        var goDown = hasBelow && !(preferUpperGap && hasAbove);
        if (!goDown && !hasAbove)
            return false;

        var defaultProgress = goDown ? 1f : 0f;

        // Resolve every layer's gap up front — all-or-nothing, nothing moves on failure.
        var plans = new List<(CEConvoyEntryLayer Layer, EntityUid LowerMap, EntityUid UpperMap, int Offset, int Depth)>();
        foreach (var layer in layers)
        {
            if (goDown)
            {
                if (!TryMapDown(layer.SourceMap, out var layerBelow))
                    return false; // Non-consecutive stack — shouldn't happen with connector-built networks.

                plans.Add((layer, layerBelow.Owner, layer.SourceMap, -1, layerBelow.Comp.Depth));
            }
            else
            {
                if (!TryMapUp(layer.SourceMap, out var layerAbove))
                    return false;

                plans.Add((layer, layer.SourceMap, layerAbove.Owner, 1, layerAbove.Comp.Depth));
            }
        }

        var progress = Math.Clamp(startProgress ?? defaultProgress, 0f, 1f);

        // Create + link the transit stack bottom-up, then move each layer into its map.
        EntityUid? prevTransit = null;
        foreach (var plan in plans)
        {
            var transitMap = CreateTransitMap(plan.LowerMap, plan.UpperMap, plan.Layer.Primary);
            var transit = Comp<CEZTransitMapComponent>(transitMap);

            if (prevTransit is { } belowTransit)
            {
                transit.TransitBelow = belowTransit;
                var belowComp = Comp<CEZTransitMapComponent>(belowTransit);
                belowComp.TransitAbove = transitMap;
                Dirty(belowTransit, belowComp);
            }

            // The layer that initiated transit drives the whole convoy.
            transit.ConvoyLead = plan.Layer.Grids.Contains(grid.Owner);
            Dirty(transitMap, transit);

            MoveGridSetToMap(plan.Layer.Grids, transitMap, plan.Offset, plan.Depth);

            foreach (var gridUid in plan.Layer.Grids)
            {
                var zPhys = EnsureComp<CEZPhysicsComponent>(gridUid);
                SetZPosition((gridUid, zPhys), progress);

                // Everyone gets to watch, not just PVS neighbours.
                _pvsOverride.AddGlobalOverride(gridUid); // LuaM: WOLFGATE(Performance) replaces this with its own force-send, which we don't port

                // In transit = airborne: engines are live regardless of direction. Grids mapped
                // in Static (station anchors and the like) need this to fly at all.
                _shuttle.Enable(gridUid);
            }

            prevTransit = transitMap;
        }

        return true;
    }

    /// <summary>
    /// Sets a transiting grid set's altitude in the z-network's depth coordinates.
    /// </summary>
    public bool SetTransitAltitude(Entity<MapGridComponent> grid, float altitude)
    {
        var xform = Transform(grid);

        if (xform.MapUid is not { } transitMapUid ||
            !TryComp<CEZTransitMapComponent>(transitMapUid, out var transit))
        {
            return false;
        }

        if (transit.LowerMap is not { } anchor ||
            !TryComp<CEZMapComponent>(anchor, out var anchorZ))
        {
            return false;
        }

        var progress = altitude - anchorZ.Depth;

        while (progress > 1f)
        {
            // The whole convoy hops together, so the TOP layer needs a level above
            // its gap; every interior layer's destination exists by construction.
            var convoy = GetConvoyMaps(transitMapUid);
            var topTransit = Comp<CEZTransitMapComponent>(convoy[^1]);

            if (topTransit.UpperMap is not { } topUpper)
            {
                progress = 1f;
                break;
            }

            // Terrain overhead is a solid ceiling from below: a ship rises through a hole in it
            // but never punches through the tiles themselves. Mirror of the descent rule (which
            // lands ON terrain, never past it). Clamp to the underside and stop.
            if (ConvoyBlockedByPlane(convoy[^1], topUpper))
            {
                progress = 1f;
                break;
            }

            if (!TryMapUp(topUpper, out _))
            {
                // WOLFGATE(Planets) START: a held climb pops out into a planet's orbit layer instead of pinning under it.
                // Orbit tops a planet stack and is somewhere to arrive, not a ceiling to hang under: a held
                // climb pops out into it instead of pinning the hull at the top of the last gap until the key is let
                // go.
                if (WgIsOrbitLayer(topUpper) && TryExitTransit(grid))
                    return true;
                // WOLFGATE END

                // Top of the network: give on-demand generation a chance to extend it
                // upward before clamping.
                RaiseExpandEvent(topUpper, up: true);

                if (!TryMapUp(topUpper, out _))
                {
                    progress = 1f;
                    break;
                }
            }

            if (!TryHopConvoyGap(convoy, ref transitMapUid, up: true))
            {
                progress = 1f;
                break;
            }

            progress -= 1f;
        }

        while (progress < 0f)
        {
            var convoy = GetConvoyMaps(transitMapUid);
            var bottomTransit = Comp<CEZTransitMapComponent>(convoy[0]);

            // LuaM-start: a city floor or roof on the level below stops the hull on that level, at any speed:
            // a fast descent crashes there instead of punching through to the floor beneath.
            var canCrash = TryComp<CEZGridFallerComponent>(grid, out var faller) && faller.Velocity >= faller.GridCrashVelocity;
            if (bottomTransit.LowerMap is { } cityLevel && LuaMConvoyHasCityLandingSurface(convoy[0], cityLevel))
                return LandTransitSet(grid);

            if (!canCrash && bottomTransit.LowerMap is { } builtOver && LuaMConvoyBlockedByGrids(convoy[0], builtOver))
            {
                LuaMRefuseDescent(grid);
                foreach (var hull in CollectGridsOnMap(convoy[0]))
                {
                    if (TryComp<CEZGridFallerComponent>(hull, out var held))
                        held.Velocity = 0f;
                }

                progress = CeilingClearance;
                break;
            }
            // LuaM-end

            // You can't fly below terrain — the convoy sets down on it instead.
            if (bottomTransit.LowerMap is not { } bottomLower || ConvoyBlockedByPlane(convoy[0], bottomLower))
                return LandTransitSet(grid);

            if (!TryMapDown(bottomLower, out _))
            {
                // Once again, give procgen a chance.
                RaiseExpandEvent(bottomLower, up: false);

                if (!TryMapDown(bottomLower, out _))
                    return LandTransitSet(grid);
            }

            if (!TryHopConvoyGap(convoy, ref transitMapUid, up: false))
                return LandTransitSet(grid);

            progress += 1f;
        }

        var convoyMaps = GetConvoyMaps(transitMapUid);

        // Hold a hair clear of a ceiling we're pinned under, so it keeps drawing overhead.
        // Applied here rather than inside the climb loop above because progress also creeps
        // into the top of the gap without ever exceeding 1f — clamping only on overshoot
        // would let the ship drift flush, then snap back down, once per overshoot.
        if (progress > 1f - CeilingClearance
            && Comp<CEZTransitMapComponent>(convoyMaps[^1]).UpperMap is { } ceiling
            && ConvoyBlockedByPlane(convoyMaps[^1], ceiling))
        {
            progress = 1f - CeilingClearance;
        }

        foreach (var convoyMap in convoyMaps)
        {
            foreach (var gridUid in CollectGridsOnMap(convoyMap))
            {
                if (ZPhysicsQuery.TryComp(gridUid, out var zPhys))
                    SetZPosition((gridUid, zPhys), progress);
            }
        }

        if (progress >= 0.75f) // LuaM
            LuaMCrashIntoFloors(convoyMaps); // LuaM
        return true;
    }

    /// <summary>
    /// If a transit map's grid is somehow wiped, delete the transit map.
    /// </summary>
    private void CleanupOrphanedTransitMaps()
    {
        var query = EntityQueryEnumerator<CEZTransitMapComponent>();
        while (query.MoveNext(out var uid, out var transit))
        {
            if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;

            if (transit.PrimaryGrid is { } primary &&
                !TerminatingOrDeleted(primary) &&
                Transform(primary).MapUid == uid)
            {
                continue;
            }

            QueueDel(uid);
            QueueAllViewerUpdates();
        }
    }

    /// <summary>
    /// Whether the z-level <paramref name="plane"/> stops the convoy's edge layer from passing
    /// through it: true if any of that layer's grids has solid terrain directly across its
    /// footprint. A footprint clear of terrain (open sky, or a hole punched through a platform)
    /// lets the convoy pass.
    ///
    /// Direction-agnostic — the same test decides whether a floor below catches a descent and
    /// whether a ceiling above halts a climb, so the two can never disagree about one plane.
    /// </summary>
    private bool ConvoyBlockedByPlane(EntityUid edgeTransitMap, EntityUid plane)
    {
        foreach (var grid in CollectGridsOnMap(edgeTransitMap))
        {
            if (TryComp<MapGridComponent>(grid, out var gridComp)
                && HasGroundUnderFootprint((grid, gridComp), plane))
            {
                return true;
            }
        }

        return false;
    }

    // LuaM-start: grids standing on a level (city floors, stations, other hulls) are as solid as its own tiles

    private static readonly TimeSpan LuaMCrashCooldown = TimeSpan.FromSeconds(3);

    private bool LuaMConvoyBlockedByGrids(EntityUid edgeTransitMap, EntityUid level)
    {
        foreach (var hull in CollectGridsOnMap(edgeTransitMap))
        {
            if (LuaMHullOverGrids(hull, level))
                return true;
        }

        return false;
    }

    private bool LuaMHasCityLandingSurface(EntityUid hull, EntityUid level)
    {
        return LuaMHullOverGrids(hull, level, cityFloorsOnly: true) || LuaMHasRoofBeneathHull(hull, level);
    }

    private bool LuaMConvoyHasCityLandingSurface(EntityUid edgeTransitMap, EntityUid level)
    {
        foreach (var hull in CollectGridsOnMap(edgeTransitMap))
        {
            if (LuaMHasCityLandingSurface(hull, level))
                return true;
        }

        return false;
    }

    private bool LuaMHasRoofBeneathHull(EntityUid hull, EntityUid level)
    {
        if (!HasComp<WGPlanetLayerComponent>(level) || !TryMapDown(level, out var below)
            || !TryComp<MapGridComponent>(hull, out var hullGrid))
            return false;

        foreach (var tile in _map.GetAllTiles(hull, hullGrid))
        {
            var at = _map.GridTileToWorldPos(hull, hullGrid, tile.GridIndices);
            if (RoofAt(below.Owner, at)
                || _map.TryFindGridAt(below.Owner, at, out var ground, out _)
                && ground != below.Owner && HasComp<WGPlanetCityGridComponent>(ground) && RoofAt(ground, at))
                return true;
        }

        return false;

        bool RoofAt(EntityUid grid, Vector2 at)
        {
            return TryComp<MapGridComponent>(grid, out var mapGrid) && TryComp<RoofComponent>(grid, out var roof)
                && _luamLandingRoofs.IsRooved((grid, mapGrid, roof), _map.WorldToTile(grid, mapGrid, at));
        }
    }

    private bool LuaMHullOverGrids(EntityUid hull, EntityUid level, bool cityFloorsOnly = false)
    {
        if (!TryComp<FixturesComponent>(hull, out var fixtures))
            return false;

        var transform = _physics.GetRelativePhysicsTransform(hull, level);
        var state = (Hit: false, Hull: hull, CityOnly: cityFloorsOnly, Cities: GetEntityQuery<WGPlanetCityGridComponent>());
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard)
                continue;

            _map.FindGridsIntersecting(level, fixture.Shape, transform, ref state,
                static (EntityUid candidate, MapGridComponent _, ref (bool Hit, EntityUid Hull, bool CityOnly, EntityQuery<WGPlanetCityGridComponent> Cities) match) =>
                {
                    if (candidate == match.Hull || match.CityOnly && !match.Cities.HasComp(candidate))
                        return true;

                    match.Hit = true;
                    return false;
                }, approx: false, includeMap: false);
            if (state.Hit)
                return true;
        }

        return false;
    }

    /// <summary>
    /// LuaM: between two levels a hull is inside whatever stands on the level above it, so a hull flown under a
    /// building's upper floor slams into the building, as one rising into it does.
    /// </summary>
    private void LuaMCrashIntoFloors(List<EntityUid> convoyMaps)
    {
        foreach (var convoyMap in convoyMaps)
        {
            if (!TryComp<CEZTransitMapComponent>(convoyMap, out var transit) || transit.UpperMap is not { } floor)
                continue;

            foreach (var hull in CollectGridsOnMap(convoyMap))
            {
                if (!TryComp<CEZGridFallerComponent>(hull, out var faller)
                    || _timing.CurTime < faller.NextFloorCrash
                    || faller.Velocity > 0f && faller.Velocity < faller.GridCrashVelocity
                    || !LuaMHullOverGrids(hull, floor))
                    continue;

                faller.NextFloorCrash = _timing.CurTime + LuaMCrashCooldown;
                _shuttle.Smimsh(hull, crushMap: floor, explodeGrids: true);
            }
        }
    }

    private void LuaMRefuseDescent(EntityUid grid)
    {
        if (_timing.CurTime < _wgNextLandingRefusal.GetValueOrDefault(grid))
            return;

        _wgNextLandingRefusal[grid] = _timing.CurTime + WGLandingRefusalCooldown;
        var transitSet = CollectTransitSet(grid);
        var pilots = EntityQueryEnumerator<Content.Shared.Shuttles.Components.PilotComponent>();
        while (pilots.MoveNext(out var pilotUid, out var pilot))
        {
            if (pilot.Console is { } console && !TerminatingOrDeleted(console)
                && transitSet.Contains(Transform(console).GridUid ?? EntityUid.Invalid))
                _popup.PopupEntity(Loc.GetString("wg-flight-landing-blocked"), console, pilotUid);
        }
    }
    // LuaM-end

    private bool LandTransitSet(Entity<MapGridComponent> grid)
    {
        if (Transform(grid).MapUid is { } transitMap && HasComp<CEZTransitMapComponent>(transitMap))
        {
            foreach (var convoyMap in GetConvoyMaps(transitMap))
            {
                foreach (var gridUid in CollectGridsOnMap(convoyMap))
                {
                    if (ZPhysicsQuery.TryComp(gridUid, out var zPhys))
                        SetZPosition((gridUid, zPhys), 0f);
                }
            }
        }

        return TryExitTransit(grid);
    }

    private void RaiseExpandEvent(EntityUid edgeMap, bool up)
    {
        if (!TryGetMapNetwork(edgeMap, out var network))
            return;

        var ev = new CEZNetworkExpandRequestEvent(network, edgeMap, up);
        RaiseLocalEvent(network.Owner, ref ev);
    }

    /// <summary>
    /// Hops every convoy layer one gap up or down, sweeping each hull through the
    /// level plane it crosses (FTL-style flattening) and relinking the new transit
    /// stack. All destination gaps are validated before anything moves.
    /// <paramref name="trackedMap"/> is rewritten to the new transit map of the layer
    /// it pointed at.
    /// </summary>
    private bool TryHopConvoyGap(List<EntityUid> convoy, ref EntityUid trackedMap, bool up)
    {
        var plans = new List<(EntityUid OldMap, EntityUid Lower, EntityUid Upper, int Offset, int Depth)>();

        foreach (var oldMap in convoy)
        {
            var old = Comp<CEZTransitMapComponent>(oldMap);

            if (up)
            {
                if (old.UpperMap is not { } newLower || !TryMapUp(newLower, out var above))
                    return false;

                plans.Add((oldMap, newLower, above.Owner, 1, above.Comp.Depth));
            }
            else
            {
                if (old.LowerMap is not { } newUpper || !TryMapDown(newUpper, out var below) || WgClosedToHulls(below)) // WOLFGATE(Planets): a descending convoy lands on the ground instead of hopping below it.
                    return false;

                plans.Add((oldMap, below.Owner, newUpper, -1, below.Comp.Depth));
            }
        }

        var tracked = trackedMap;
        EntityUid? prevNew = null;

        foreach (var (oldMap, lower, upper, offset, depth) in plans)
        {
            var old = Comp<CEZTransitMapComponent>(oldMap);
            var newTransitMap = CreateTransitMap(lower, upper, old.PrimaryGrid ?? EntityUid.Invalid);

            var newTransit = Comp<CEZTransitMapComponent>(newTransitMap);
            newTransit.ConvoyLead = old.ConvoyLead;

            if (prevNew is { } belowNew)
            {
                newTransit.TransitBelow = belowNew;
                var belowComp = Comp<CEZTransitMapComponent>(belowNew);
                belowComp.TransitAbove = newTransitMap;
                Dirty(belowNew, belowComp);
            }

            Dirty(newTransitMap, newTransit);

            var movedGrids = CollectGridsOnMap(oldMap);
            MoveGridSetToMap(movedGrids, newTransitMap, offset, depth);

            // Someone neglected to check for other ships.
            var crossedPlane = up ? lower : upper;
            foreach (var gridUid in movedGrids)
            {
                // LuaM-start: after a descent this plane is now the ceiling of the new gap.
                // Its impact is handled here, so the ceiling check must not hit it again immediately.
                if (!up && TryComp<CEZGridFallerComponent>(gridUid, out var faller) && LuaMHullOverGrids(gridUid, crossedPlane))
                    faller.NextFloorCrash = _timing.CurTime + LuaMCrashCooldown;
                // LuaM-end
                _shuttle.Smimsh(gridUid, crushMap: crossedPlane, explodeGrids: true);
            }

            if (oldMap == trackedMap)
                tracked = newTransitMap;

            old.TransitAbove = null;
            old.TransitBelow = null;
            old.ConvoyLead = false;

            QueueDel(oldMap);
            prevNew = newTransitMap;
        }

        QueueAllViewerUpdates();
        trackedMap = tracked;
        return true;
    }

    /// <summary>
    /// Land whatever's on this transit map to the closest normal layer.
    /// </summary>
    public bool TryExitTransit(Entity<MapGridComponent> grid)
    {
        var xform = Transform(grid);

        if (xform.MapUid is not { } transitMap)
            return false;

        if (!TryComp<CEZTransitMapComponent>(transitMap, out var transit))
            return false;

        var up = ZPhysicsQuery.TryComp(grid, out var gridZPhys) && gridZPhys.LocalPosition >= 0.5f;
        var gentleDescent = TryComp<CEZGridFallerComponent>(grid, out var descent) && !up
            && MathF.Abs(descent.Velocity) < descent.GridCrashVelocity; // LuaM

        // Validate every layer's arrival level first — the convoy lands all-or-nothing.
        var convoy = GetConvoyMaps(transitMap);
        var plans = new List<(EntityUid ConvoyMap, EntityUid Destination, int Depth, bool CityLanding)>(); // LuaM
        foreach (var convoyMap in convoy)
        {
            var layerTransit = Comp<CEZTransitMapComponent>(convoyMap);
            var arrivalMap = up ? layerTransit.UpperMap : layerTransit.LowerMap;
            if (arrivalMap is not { } destination ||
                !TryComp<CEZMapComponent>(destination, out var destZMap))
            {
                return false;
            }

            // LuaM-start
            var cityLanding = false;
            if (!up)
            {
                var hulls = CollectGridsOnMap(convoyMap);
                foreach (var hull in hulls)
                {
                    if (!LuaMHasCityLandingSurface(hull, destination))
                        continue;

                    cityLanding = true;
                    break;
                }

                if (cityLanding && gentleDescent)
                {
                    foreach (var hull in hulls)
                    {
                        if (!LuaMBlockedCityLanding(hull, destination))
                            continue;

                        if (descent != null)
                            descent.Velocity = 0f;
                        LuaMRefuseDescent(grid);
                        return false;
                    }
                }
            }
            // LuaM-end

            plans.Add((convoyMap, destination, destZMap.Depth, cityLanding)); // LuaM
        }

        foreach (var (convoyMap, destination, depth, cityLanding) in plans)
        {
            var movedGrids = CollectGridsOnMap(convoyMap);
            MoveGridSetToMap(movedGrids, destination, up ? 1 : -1, depth);

            foreach (var gridUid in movedGrids)
            {
                if (ZPhysicsQuery.TryComp(gridUid, out var zPhys))
                {
                    SetZPosition((gridUid, zPhys), 0f);
                    SetZVelocity((gridUid, zPhys), 0f);
                }

                _pvsOverride.RemoveGlobalOverride(gridUid); // LuaM

                // LuaM-start: без механик #4690 корабль на земле паркуется, как раньше
                if (!_luamGridNetworks && HasComp<CEZGroundLayerComponent>(destination))
                {
                    _shuttle.Disable(gridUid);
                    _console.RefreshShuttleConsoles(gridUid);
                }
                // LuaM-end

                // Landing on a grid causes an explosion. Don't do that.
                // LuaM-start
                if (!up && LuaMTryBreakFallingDebris(gridUid, destination))
                    continue;

                if (cityLanding)
                {
                    LuaMClearCityLanding(gridUid, destination, grownOnly: gentleDescent);
                    continue;
                }

                _shuttle.Smimsh(gridUid, explodeGrids: true, ignoredGrids: movedGrids);
                // LuaM-end
                WgClearLandingObstacles(gridUid, clearance: WGSetDownClearance, grownOnly: true); // WOLFGATE(Planets): a hull that sets down breaks the trees and rocks it would rest against
                WgBreakLandedContacts(gridUid); // WOLFGATE(Planets): whatever else the hull came down wedged on goes too, however it got there
            }

            // The set has left; a transit map only ever hosts one set.
            QueueDel(convoyMap);
        }

        QueueAllViewerUpdates();
        return true;
    }

    // LuaM-start
    /// <summary>
    /// A hull set down in a city keeps the floor and what people built on it, but the trees and rocks under its
    /// tiles break, on the ground and on the city grids, and the biome may not grow new ones inside it later.
    /// A hull coming down at crash speed breaks built walls and furniture under it too, never the floors.
    /// </summary>
    private void LuaMClearCityLanding(EntityUid hull, EntityUid map, bool grownOnly)
    {
        if (!TryComp<MapGridComponent>(hull, out var hullGrid))
            return;

        var bounds = _transform.GetWorldMatrix(hull).TransformBox(hullGrid.LocalAABB);
        if (TryComp<MapGridComponent>(map, out var mapGrid)
            && TryComp<Content.Shared.Parallax.Biomes.BiomeComponent>(map, out var biome))
        {
            // Ground under the hull is pinned so nothing grows into it later; holes (stairwells) stay holes.
            var ground = new List<Vector2i>();
            foreach (var tile in _map.GetTilesIntersecting(map, mapGrid, bounds))
                ground.Add(tile.GridIndices);
            _wgLandingBiome.WgPinTiles((map, biome), ground);
        }

        var grids = new List<Entity<MapGridComponent>>();
        _map.FindGridsIntersecting(map, bounds, ref grids, approx: false, includeMap: true);
        var broken = new HashSet<EntityUid>();
        foreach (var ground in grids)
        {
            if (ground.Owner == hull)
                continue;

            foreach (var obstacle in _map.GetAnchoredEntities(ground, ground.Comp, new Box2Rotated(bounds, Angle.Zero)))
            {
                if (TerminatingOrDeleted(obstacle) || broken.Contains(obstacle)
                    || HasComp<Content.Shared.Shuttles.Components.FTLSmashImmuneComponent>(obstacle)
                    || !TryComp<FixturesComponent>(obstacle, out var fixtures) || !WGLandingSurveySystem.IsSolid(fixtures)
                    || grownOnly && !LuaMIsGrownObstacle(ground, obstacle))
                    continue;

                var pos = _transform.GetWorldPosition(obstacle);
                var half = new Vector2(ground.Comp.TileSize * 0.5f + WGSetDownClearance);
                foreach (var tile in _map.GetTilesIntersecting(hull, hullGrid, new Box2(pos - half, pos + half)))
                {
                    if (tile.Tile.IsEmpty)
                        continue;

                    broken.Add(obstacle);
                    WgBreakLandingObstacle(hull, ground, obstacle, false);
                    break;
                }
            }
        }
    }

    private bool LuaMIsGrownObstacle(Entity<MapGridComponent> ground, EntityUid obstacle)
    {
        if (HasComp<Content.Shared._LuaM.Vehicles.Components.VehicleCrushableComponent>(obstacle))
            return true;

        return TryComp<Content.Shared.Parallax.Biomes.BiomeComponent>(ground, out var biome)
            && _wgLandingBiome.WgIsBiomeSpawned((ground, biome), obstacle,
                _map.WorldToTile(ground, ground.Comp, _transform.GetWorldPosition(obstacle)));
    }

    private bool LuaMBlockedCityLanding(EntityUid hull, EntityUid plane)
    {
        if (!TryComp<MapGridComponent>(hull, out var grid))
            return false;

        var bounds = _transform.GetWorldMatrix(hull).TransformBox(grid.LocalAABB);
        var contacts = new List<Entity<MapGridComponent>>();
        _map.FindGridsIntersecting(plane, bounds, ref contacts, approx: false, includeMap: true);
        foreach (var contact in contacts)
        {
            if (contact.Owner != plane && !HasComp<WGPlanetCityGridComponent>(contact.Owner))
                return true;

            if (_wgLandingSurvey.ObstacleUnder((hull, grid), contact))
                return true;
        }

        return false;
    }
    // LuaM-end

    private EntityUid CreateTransitMap(EntityUid lowerMap, EntityUid upperMap, EntityUid primaryGrid)
    {
        var mapUid = _map.CreateMap(out _);

        var transit = AddComp<CEZTransitMapComponent>(mapUid);
        transit.LowerMap = lowerMap;
        transit.UpperMap = upperMap;
        transit.PrimaryGrid = primaryGrid;
        Dirty(mapUid, transit);

        // Same environment as the network's z-levels (eg. atmosphere); this should really become configurable with real planets.
        if (TryGetMapNetwork(lowerMap, out var network) && network.Comp.Components.Count > 0)
            EntityManager.AddComponents(mapUid, network.Comp.Components, removeExisting: false);

        // Copy the lighting from the upper level (or lower if there isn't any above) so you can see.
        var light = EnsureComp<MapLightComponent>(mapUid);
        if (TryComp<MapLightComponent>(upperMap, out var upperLight))
            light.AmbientLightColor = upperLight.AmbientLightColor;
        else if (TryComp<MapLightComponent>(lowerMap, out var lowerLight))
            light.AmbientLightColor = lowerLight.AmbientLightColor;
        Dirty(mapUid, light);

        _meta.SetEntityName(mapUid, $"Z-Transit above {MetaData(lowerMap).EntityName}");

        QueueAllViewerUpdates();

        return mapUid;
    }
}

[ByRefEvent]
public record struct CEZNetworkExpandRequestEvent(
    Entity<CEZMapNetworkComponent> Network,
    EntityUid EdgeMap,
    bool Up);
