using System.Linq;
using Content.Shared._Mono.Weapons.Hitscan.Components;
using Content.Shared._SCM.Mibosi; // SCM
using Content.Shared.Administration.Logs;
using Content.Shared.Damage.Components;
using Content.Shared.Database;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Containers;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Utility;

namespace Content.Shared._Mono.Weapons.Hitscan.Systems;

public sealed partial class HitscanMultiRaycastSystem : EntitySystem
{
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ISharedAdminLogManager _log = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MibosiParrySystem _parry = default!; // SCM

    [Dependency] private EntityQuery<PhysicsComponent> _physicQuery = default!;
    private HashSet<EntityUid> _hitEntities = [];

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HitscanMultiRaycastComponent, HitscanTraceEvent>(OnHitscanFired);
    }

    private void OnHitscanFired(Entity<HitscanMultiRaycastComponent> ent, ref HitscanTraceEvent args)
    {
        var shooter = args.Shooter ?? args.Gun;
        var mapCords = _transform.ToMapCoordinates(args.FromCoordinates);
        var ray = new CollisionRay(mapCords.Position, args.ShotDirection, (int) ent.Comp.CollisionMask);
        var rayCastResults = _physics.IntersectRay(mapCords.MapId, ray, ent.Comp.MaxDistance, shooter, false);
        var hitCount = 0;
        var latestDistance = ent.Comp.MaxDistance;
        // SCM-start
        // A reflected trace can re-enter this handler before the first hit list is consumed.
        var hits = _hitEntities.Count == 0 ? _hitEntities : new HashSet<EntityUid>();
        EntityUid? defender = null;
        // SCM-end

        foreach (var result in rayCastResults)
        {
            if (!_physicQuery.TryComp(result.HitEntity, out var phys))
                continue;

            // SCM-start
            latestDistance = result.Distance;
            if (_parry.Covers(result.HitEntity, args.ShotDirection))
            {
                defender = result.HitEntity;
                break;
            }

            hits.Add(result.HitEntity);
            // SCM-end

            hitCount++;

            if (hitCount > ent.Comp.MaxPierce)
                break;

            if ((phys.CollisionLayer & (int) ent.Comp.PierceCollisionMask) != 0x0)
                break;

            _log.Add(LogType.HitScanHit,
                $"{ToPrettyString(shooter):user} hit {ToPrettyString(result.HitEntity):target}"
                + $" using {ToPrettyString(args.Gun):entity}.");
        }

        var trace = new HitscanRaycastFiredEvent
        {
            FromCoordinates = args.FromCoordinates,
            ShotDirection = args.ShotDirection,
            Gun = args.Gun,
            Shooter = args.Shooter,
            HitEntities = hits, // SCM
            DistanceTried = latestDistance,
        };

        RaiseLocalEvent(ent, ref trace);
        // SCM-start
        hits.Clear();
        if (!trace.Canceled && defender is { } user)
            _parry.ParryHitscan(ent.Owner, user, args);
        // SCM-end
    }
}
