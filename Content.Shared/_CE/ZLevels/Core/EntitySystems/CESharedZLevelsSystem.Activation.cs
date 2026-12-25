/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Shared._CE.ZLevels.Core.Components;
using JetBrains.Annotations;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Events;

namespace Content.Shared._CE.ZLevels.Core.EntitySystems;

public abstract partial class CESharedZLevelsSystem
{
    private readonly List<EntityUid> _activeBodies = new();

    /// <summary>
    /// LuaM: the same bodies as <see cref="_activeBodies"/> for membership checks. Every item, structure and mob has z-physics,
    /// and a map load or a crowd of moving mobs made the list scans quadratic.
    /// </summary>
    private readonly HashSet<EntityUid> _activeBodiesSet = new();
    private readonly HashSet<EntityUid> _luamSpawnGroundChecks = new(); // LuaM

    public IReadOnlyList<EntityUid> ActiveBodies => _activeBodies;

    private void InitializeActivation()
    {
        SubscribeLocalEvent<CEZPhysicsComponent, MapInitEvent>(OnMapInit);
        if (_net.IsServer) // LuaM
            SubscribeLocalEvent<CEZPhysicsComponent, ComponentStartup>(LuaMOnBodyStartup); // LuaM
        SubscribeLocalEvent<CEZPhysicsComponent, ComponentShutdown>(OnShutdown);

        SubscribeLocalEvent<CEZPhysicsComponent, AnchorStateChangedEvent>(OnAnchorStateChanged);
        SubscribeLocalEvent<CEZPhysicsComponent, PhysicsBodyTypeChangedEvent>(OnPhysicsBodyTypeChanged);

        SubscribeLocalEvent<CEZPhysicsComponent, EntParentChangedMessage>(OnParentChanged);
    }

    private void OnMapInit(Entity<CEZPhysicsComponent> entity, ref MapInitEvent args)
    {
        RefreshBody(entity);

        var mapUid = Transform(entity).MapUid;
        if (!_zMapQuery.TryComp(mapUid, out var zLevel))
            return;

        if (entity.Comp.CurrentZLevel == zLevel.Depth)
            return;

        entity.Comp.CurrentZLevel = zLevel.Depth;
        DirtyField(entity, entity.Comp, nameof(CEZPhysicsComponent.CurrentZLevel));
    }

    // LuaM-start
    private void LuaMOnBodyStartup(Entity<CEZPhysicsComponent> entity, ref ComponentStartup args)
    {
        if (_net.IsServer && _zMapQuery.HasComp(Transform(entity).MapUid))
            _luamSpawnGroundChecks.Add(entity);
    }

    private void LuaMCheckSpawnGround()
    {
        foreach (var uid in _luamSpawnGroundChecks)
        {
            if (TerminatingOrDeleted(uid)
                || !ZPhysicsQuery.TryComp(uid, out var zPhysics)
                || !_transformQuery.TryComp(uid, out var xform)
                || !_zMapQuery.HasComp(xform.MapUid)
                || _gridQuery.HasComp(uid)
                || xform.Anchored
                || xform.ParentUid != xform.MapUid && xform.ParentUid != xform.GridUid)
                continue;

            RequestCacheMovement((uid, zPhysics));
            if (zPhysics is { Fallable: true, VelocityGravity: true, GravityMultiplier: > 0f, CachedGroundHeight: < 0f }
                && TryMapDown(xform.MapUid!.Value, out _)
                && _physicsQuery.TryComp(uid, out var body) && body.BodyType == BodyType.Static)
            {
                _physicsSystem.SetBodyType(uid, BodyType.Dynamic, body: body, xform: xform);
            }

            RefreshBody((uid, zPhysics));
        }

        _luamSpawnGroundChecks.Clear();
    }
    // LuaM-end

    private void OnShutdown(Entity<CEZPhysicsComponent> entity, ref ComponentShutdown args)
    {
        WGRaised.Remove(entity); // WOLFGATE(Performance): a deleted entity leaves the sprite passes
        _wgOnSlope.Remove(entity); // WOLFGATE(Performance): a deleted body leaves the slope set
        SleepBody((entity, entity));
    }

    private void OnAnchorStateChanged(Entity<CEZPhysicsComponent> entity, ref AnchorStateChangedEvent args)
    {
        RefreshBody(entity);
    }

    private void OnPhysicsBodyTypeChanged(Entity<CEZPhysicsComponent> entity, ref PhysicsBodyTypeChangedEvent args)
    {
        RefreshBody(entity);
    }

    private void OnParentChanged(Entity<CEZPhysicsComponent> entity, ref EntParentChangedMessage args)
    {
        RefreshBody(entity);
        SnapOutOfTransitMap(entity);

        // LuaM-start: a reparent can preserve both local XY coordinates.
        entity.Comp.CachedTile = null;
        if (!Transform(entity).Anchored)
            LuaMQueueMovement(entity);
        // LuaM-end

        // Drop leftover altitude that can no longer resolve to the ground here, before the
        // eye offset, sprite lift, and depth blur latch onto a height this map can't shed:
        //  - the entity left the z-network for an ordinary map (a warp, or the z/transit map
        //    was deleted under it); or
        //  - it is weightless (velocityGravity off — only ghosts/observers carry that), so
        //    no gravity will ever bring it back down. A ghost leaving a transit map hits
        //    this: SnapOutOfTransitMap hands it the gap's height on the way out and, with no
        //    fall to spend it, it would otherwise read as a permanent level up, fog and all.
        // SnapOutOfTransitMap already re-homes anything that landed ON a transit map, so a
        // non-z, non-transit map here is a genuine exit.
        var landedMap = Transform(entity).MapUid;
        var leftZNetwork = !_zMapQuery.HasComp(landedMap) && !HasComp<CEZTransitMapComponent>(landedMap);

        if (entity.Comp.LocalPosition != 0f && (leftZNetwork || !entity.Comp.VelocityGravity))
        {
            entity.Comp.Velocity = 0f;
            entity.Comp.LocalPosition = 0f;
            DirtyField(entity, entity.Comp, nameof(CEZPhysicsComponent.Velocity));
            DirtyField(entity, entity.Comp, nameof(CEZPhysicsComponent.LocalPosition));
        }
    }

    /// <summary>
    /// If an entity falls off of a transit map, put it back onto a normal one.
    /// </summary>
    private void SnapOutOfTransitMap(Entity<CEZPhysicsComponent> entity)
    {
        // Grids don't count. We don't talk about grids.
        if (_gridQuery.HasComp(entity) || _mapQuery.HasComp(entity))
            return;

        var xform = Transform(entity);

        // Not on the map itself. Don't touch it.
        if (xform.ParentUid != xform.MapUid)
            return;

        if (!TryComp<CEZTransitMapComponent>(xform.MapUid, out var transit))
            return;

        if (ZPhysicsQuery.TryComp(transit.PrimaryGrid, out var primaryPhysics))
            SetZPosition((entity, entity), primaryPhysics.LocalPosition);

        if (TryMove(entity, -1))
            WakeBody((entity, entity));
    }

    [PublicAPI]
    public void WakeBody(Entity<CEZPhysicsComponent?> entity)
    {
        if (!Resolve(entity, ref entity.Comp, false))
            return;

        if (_activeBodiesSet.Contains(entity)) // LuaM: set instead of list scan
            return;

        entity.Comp.Sleeping = false;
        entity.Comp.SleepTimer = 0f;

        _activeBodies.Add(entity);
        _activeBodiesSet.Add(entity); // LuaM
    }

    [PublicAPI]
    public void SleepBody(Entity<CEZPhysicsComponent?> entity)
    {
        if (!Resolve(entity, ref entity.Comp, false))
            return;

        entity.Comp.Sleeping = true;
        entity.Comp.SleepTimer = 0f;

        if (_activeBodiesSet.Remove(entity)) // LuaM: most bodies put to sleep were never active, don't scan the list for them
            _activeBodies.Remove(entity);
    }

    [PublicAPI]
    public void RefreshBody(Entity<CEZPhysicsComponent> entity)
    {
        if (TerminatingOrDeleted(entity))
        {
            SleepBody((entity, entity));
            return;
        }

        var transform = Transform(entity);
        var parent = transform.ParentUid;

        var onMap = parent == transform.GridUid || parent == transform.MapUid;

        if (!onMap
            || transform.Anchored
            || _physicsQuery.TryComp(entity, out var physics)
            && physics.BodyType == BodyType.Static)
        {
            SleepBody((entity, entity));
            return;
        }

        WakeBody((entity, entity));
    }
}
