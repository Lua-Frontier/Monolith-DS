using System.Numerics;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.EntitySystems; // SCM
using Content.Shared.Standing;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Content.Shared._Goobstation.Weapons.SmartGun;

public abstract partial class SharedLaserPointerSystem : EntitySystem
{
    [Dependency] protected IGameTiming Timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedHandsSystem _sharedHands = default!; // SCM

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<LaserPointerComponent, ItemWieldedEvent>(OnWield);
        SubscribeLocalEvent<LaserPointerComponent, ItemUnwieldedEvent>(OnUnwield);
        SubscribeLocalEvent<LaserPointerComponent, ComponentShutdown>(OnShutdown); // SCM
        SubscribeAllEvent<LaserPointerEntityHoveredEvent>(OnHovered);
    }

    private void OnHovered(LaserPointerEntityHoveredEvent msg, EntitySessionEventArgs args)
    {
        var pointer = GetEntity(msg.LaserPointerEntity);

        // SCM-start
        if (args.SenderSession.AttachedEntity is not { } user ||
            !TryComp(pointer, out LaserPointerComponent? laser) ||
            !TryComp(pointer, out WieldableComponent? wieldable) || !wieldable.Wielded ||
            !_sharedHands.IsHolding(user, pointer) ||
            msg.Dir is { } dir && !float.IsFinite(dir.LengthSquared()))
            return;

        laser.LastNetworkEventTime = Timing.CurTime;
        // SCM-end

        var hovered = GetEntity(msg.Hovered);

        if (hovered == args.SenderSession.AttachedEntity)
            hovered = null;

        AddOrRemoveLine(msg.LaserPointerEntity, laser, wieldable, Transform(pointer), msg.Dir, hovered);
    }

    public void AddLine(NetEntity laserPointer, Color color, Vector2 start, Vector2 end)
    {
        var query = EntityQueryEnumerator<LaserPointerManagerComponent>();
        Entity<LaserPointerManagerComponent>? manager = null;
        while (query.MoveNext(out var uid, out var managerComp))
        {
            manager = (uid, managerComp);
            break;
        }

        if (_net.IsClient && manager == null)
            return;

        if (manager == null)
        {
            var managerUid = Spawn();
            manager = (managerUid, AddComp<LaserPointerManagerComponent>(managerUid));
            PvsOverride(managerUid);
        }

        var comp = manager.Value.Comp;

        if (!comp.Data.TryGetValue(laserPointer, out var value))
        {
            value = new LaserPointerData(color, start, end);
            comp.Data.Add(laserPointer, value);
        }
        else
        {
            // SCM-start
            if (value.Color == color && value.Start == start && value.End == end)
                return;
            // SCM-end

            value.Color = color;
            value.Start = start;
            value.End = end;
        }

        Dirty(manager.Value);
    }

    public void RemoveLine(NetEntity laserPointer)
    {
        var query = EntityQueryEnumerator<LaserPointerManagerComponent>();
        while (query.MoveNext(out var uid, out var manager))
        {
            if (manager.Data.Remove(laserPointer))
                Dirty(uid, manager);
        }
    }

    public void AddOrRemoveLine(NetEntity laserPointer,
        LaserPointerComponent comp,
        WieldableComponent wieldable,
        TransformComponent xform,
        Vector2? direction,
        EntityUid? targetedEntity)
    {
        if (!wieldable.Wielded)
        {
            RemoveLine(laserPointer);
            return;
        }

        if (!TryComp(xform.ParentUid, out TransformComponent? parentXform))
        {
            if (_net.IsServer)
                RemoveLine(laserPointer);
            return;
        }

        var rayLength = 15f;

        // Lying people hit every object even if they are not aiming at it.
        var lying = TryComp(xform.ParentUid, out StandingStateComponent? standingState) &&
                    standingState.CurrentState != StandingState.Standing;

        var (pos, rot) = _transform.GetWorldPositionRotation(parentXform);
        var dir = direction ?? rot.ToWorldVec();

        if (dir.LengthSquared() < 0.0001f)
        {
            RemoveLine(laserPointer);
            return;
        }

        var normalized = dir.Normalized();

        var requiresTargetQuery = GetEntityQuery<RequireProjectileTargetComponent>();

        var ray = new CollisionRay(pos, normalized, comp.CollisionMask);
        // SCM-start
        // IntersectRay already returns hits in distance order.
        foreach (var hit in _physics.IntersectRay(xform.MapID, ray, rayLength, xform.ParentUid, false))
        {
            if (hit.HitEntity != targetedEntity && !lying &&
                requiresTargetQuery.TryComp(hit.HitEntity, out var requiresTarget) && requiresTarget.Active)
                continue;

            rayLength = hit.Distance;
            break;
        }
        // SCM-end

        var end = pos + normalized * rayLength;

        AddLine(laserPointer, targetedEntity == null ? comp.DefaultColor : comp.TargetedColor, pos, end);
    }

    // SCM-start
    private void OnShutdown(Entity<LaserPointerComponent> ent, ref ComponentShutdown args)
    {
        // Client PVS eviction must not erase a stationary beam when the weapon comes back.
        if (_net.IsServer && TryGetNetEntity(ent.Owner, out var pointer))
            RemoveLine(pointer.Value);
    }
    // SCM-end

    private void OnUnwield(Entity<LaserPointerComponent> ent, ref ItemUnwieldedEvent args)
    {
        RemoveLine(GetNetEntity(ent.Owner));
    }

    private void OnWield(Entity<LaserPointerComponent> ent, ref ItemWieldedEvent args)
    {
        _audio.PlayPredicted(ent.Comp.Sound, ent, args.User);
    }

    protected virtual void PvsOverride(EntityUid entity) { }
}

[Serializable, NetSerializable]
public sealed class LaserPointerEntityHoveredEvent(NetEntity? hovered, Vector2? dir, NetEntity pointer)
    : EntityEventArgs
{
    public NetEntity? Hovered = hovered;

    public Vector2? Dir = dir;

    public NetEntity LaserPointerEntity = pointer;
}
