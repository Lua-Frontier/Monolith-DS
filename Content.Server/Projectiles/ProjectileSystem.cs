// SCM-start
using System.Numerics;
using Content.Server._SCM.Weapons;
using Content.Shared.Tag;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
// SCM-end
using Content.Server.Destructible;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs.Components;
using Content.Shared.Projectiles;
using Content.Shared._Mono.ArmorPiercing; // SCM
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics; // Mono;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;

namespace Content.Server.Projectiles;

public sealed partial class ProjectileSystem : SharedProjectileSystem
{
    [Dependency] private DestructibleSystem _destructibleSystem = default!;

    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transformSystem = default!;

    // <Mono>
    private EntityQuery<PhysicsComponent> _physQuery;
    private EntityQuery<FixturesComponent> _fixQuery;

    // SCM-start
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private IRobustRandom _random = default!;
    private static readonly ProtoId<TagPrototype> WallTag = "Wall";
    private EntityQuery<ShellFragmentComponent> _fragmentQuery;
    // SCM-end

    public override void Initialize()
    {
        base.Initialize();

        // Mono
        _physQuery = GetEntityQuery<PhysicsComponent>();
        _fixQuery = GetEntityQuery<FixturesComponent>();
        _fragmentQuery = GetEntityQuery<ShellFragmentComponent>(); // SCM
        // Mono
        UpdatesBefore.Add(typeof(SharedPhysicsSystem));
        InitializeFreeFlight(); // SCM
    }

    public override DamageSpecifier? ProjectileCollide(Entity<ProjectileComponent, PhysicsComponent> projectile, EntityUid target, MapCoordinates? collisionCoordinates, bool predicted = false)
    {
        var (uid, component, ourBody) = projectile;
        // Check if projectile is already spent (server-specific check)
        if (component.ProjectileSpent)
            return null;

        // SCM-start
        var fragment = _fragmentQuery.CompOrNull(uid);
        if (fragment?.LastWall == target)
            return null;

        // Multiple fixtures on the same target must not multiply a fragment's damage.
        if (fragment is { PierceAll: true } && !(fragment.Pierced ??= new()).Add(target))
            return null;

        var limitedPenetration = component.PenetrateMobs || component.PenetrateMaxThickness != null;
        if (limitedPenetration && (target == component.PiercedStructure ||
                                   target == component.FirstPiercedMob ||
                                   target == component.SecondPiercedMob))
            return null;

        // Parry before NoDamageDelete can consume a reflected projectile.
        if (Parry.TryParryProjectile(projectile, target))
            return null;

        var isMob = limitedPenetration && HasComp<MobStateComponent>(target);
        // SCM-end
        // Get damage required for destructible before base applies damage
        var damageRequired = FixedPoint2.Zero;
        if (TryComp<DamageableComponent>(target, out var damageableComponent))
        {
            damageRequired = _destructibleSystem.DestroyedAt(target);
            damageRequired -= damageableComponent.TotalDamage;
            damageRequired = FixedPoint2.Max(damageRequired, FixedPoint2.Zero);
        }
        // var deleted = Deleted(target); // Mono: Unused

        // Call base implementation to handle damage application and other effects
        var modifiedDamage = base.ProjectileCollide(projectile, target, collisionCoordinates, predicted);

        if (modifiedDamage == null)
        {
            // mono start
            if (!component.NoDamageDelete)
                return null;

            var spEv = new ProjectileSpentEvent();
            RaiseLocalEvent(uid, spEv);
            // mono end

            component.ProjectileSpent = true;
            if (component.DeleteOnCollide)
                QueueDel(uid);
            return null;
        }

        // SCM-start
        if (fragment is { PierceAll: true })
            return modifiedDamage;

        if (fragment is { RicochetsLeft: > 0 } && TryRicochet(projectile, target, fragment))
            return modifiedDamage;

        if (limitedPenetration && (isMob ? component.SecondPiercedMob != null : component.PiercedStructure != null))
            component.ProjectileSpent = true;
        else if (component.PenetrateMobs && isMob
            || component.PenetrateMaxThickness is { } maxThickness && CanPassThrough(target, maxThickness))
            damageRequired = FixedPoint2.Min(damageRequired, modifiedDamage.GetTotal());
        // SCM-end

        // Server-specific logic: penetration
        if (component.PenetrationThreshold != 0)
        {
            // If a damage type is required, stop the bullet if the hit entity doesn't have that type.
            if (component.PenetrationDamageTypeRequirement != null)
            {
                var stopPenetration = false;
                foreach (var requiredDamageType in component.PenetrationDamageTypeRequirement)
                {
                    if (!modifiedDamage.DamageDict.Keys.Contains(requiredDamageType))
                    {
                        stopPenetration = true;
                        break;
                    }
                }

                if (stopPenetration)
                    component.ProjectileSpent = true;
            }

            // If the object won't be destroyed, it "tanks" the penetration hit.
            if (modifiedDamage.GetTotal() < damageRequired)
            {
                component.ProjectileSpent = true;
            }

            if (!component.ProjectileSpent)
            {
                component.PenetrationAmount += damageRequired;
                // The projectile has dealt enough damage to be spent.
                if (component.PenetrationAmount >= component.PenetrationThreshold)
                {
                    component.ProjectileSpent = true;
                }
            }
        }
        else
        {
            component.ProjectileSpent = true;
        }

        // SCM-start
        if (limitedPenetration && !component.ProjectileSpent)
        {
            if (!isMob)
                component.PiercedStructure = target;
            else if (component.FirstPiercedMob == null)
                component.FirstPiercedMob = target;
            else
                component.SecondPiercedMob = target;

            component.Damage *= 0.5f;
        }
        // SCM-end

        // Mono
        if (component.ProjectileSpent)
        {
            var spEv = new ProjectileSpentEvent();
            RaiseLocalEvent(uid, spEv);
            if (component.DeleteOnCollide)
                QueueDel(uid);
        }

        return modifiedDamage;
    }

    // SCM-start
    private bool TryRicochet(Entity<ProjectileComponent, PhysicsComponent> projectile, EntityUid target, ShellFragmentComponent fragment)
    {
        if (!_tags.HasTag(target, WallTag) || !_fixQuery.TryComp(target, out var fixtures)
            || !_random.Prob(fragment.WallRicochetChance))
            return false;

        // A sensor contact has no manifold. Use the closest face in wall space, including diagonal walls.
        var (uid, component, body) = projectile;
        var (origin, rotation) = _transformSystem.GetWorldPositionRotation(target);
        var position = (-rotation).RotateVec(_transformSystem.GetWorldPosition(uid) - origin);
        var worldVelocity = _physics.GetMapLinearVelocity(uid, body);
        var wallVelocity = _physics.GetMapLinearVelocity(target);
        var incoming = (component.RaycastResetVelocity ?? worldVelocity) - wallVelocity;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard || fixture.Shape is not PolygonShape polygon)
                continue;

            var distance = float.NegativeInfinity;
            var normal = Vector2.Zero;
            for (var i = 0; i < polygon.VertexCount; i++)
            {
                var separation = Vector2.Dot(position - polygon.Vertices[i], polygon.Normals[i]);
                if (separation <= distance)
                    continue;

                distance = separation;
                normal = polygon.Normals[i];
            }

            normal = rotation.RotateVec(normal);
            if (Vector2.Dot(incoming, normal) >= 0f)
                continue;

            var reflected = Vector2.Reflect(incoming, normal);
            component.RaycastResetVelocity = null;
            _physics.SetLinearVelocity(uid, body.LinearVelocity + reflected + wallVelocity - worldVelocity, body: body);
            _transformSystem.SetWorldRotation(uid, reflected.ToWorldAngle() + component.Angle);
            fragment.RicochetsLeft--;
            fragment.LastWall = target;
            return true;
        }

        return false;
    }

    private bool CanPassThrough(EntityUid target, int maxThickness)
    {
        if (!TryComp<ArmorThicknessComponent>(target, out var armor))
            return true;

        return armor.CanBePierced && armor.Thickness <= maxThickness;
    }
    // SCM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _rayCount = 0; // SCM
        var query = EntityQueryEnumerator<ProjectileComponent, PhysicsComponent>();
        while (query.MoveNext(out var uid, out var projectileComp, out var physicsComp))
        {
            EndFreeFlight((uid, projectileComp)); // SCM: the solver moves it this tick unless its path is clear

            if (projectileComp.ProjectileSpent || TerminatingOrDeleted(uid))
            {
                projectileComp.RaycastResetVelocity = null; // Mono
                continue;
            }

// SCM-start:
            if (projectileComp is { Weapon: null, OnlyCollideWhenShot: true })
                continue;
// SCM-end.

            var xform = Transform(uid);
            var parentVel = _physics.GetMapLinearVelocity(uid, physicsComp, xform) - physicsComp.LinearVelocity; // Mono
            var currentVelocity = projectileComp.RaycastResetVelocity - parentVel ?? physicsComp.LinearVelocity;
            var velLen = currentVelocity.Length();
            if (!projectileComp.AlwaysRaycast && !ShouldRaycastProjectile(velLen) && projectileComp.RaycastResetVelocity == null) // SCM
                continue;

            var lastMap = _transformSystem.GetMapCoordinates(xform);
            var rayDirection = currentVelocity / velLen;
            // Ensure rayDistance is not zero to prevent issues with IntersectRay if frametime or velocity is zero.
            var rayDistance = velLen * frameTime;
            if (rayDistance <= 0f)
                continue;

            if (!_fixQuery.TryComp(uid, out var fix) || !fix.Fixtures.TryGetValue(ProjectileFixture, out var projFix))
                continue;

            // SCM-start: collect the rays here, cast them together, handle the hits after that
            if (xform.MapUid is not { } mapUid)
                continue;

            var ray = NextRay();
            ray.Uid = uid;
            ray.Projectile = projectileComp;
            ray.Body = physicsComp;
            ray.Xform = xform;
            ray.Fixture = projFix;
            ray.MapUid = mapUid;
            ray.Start = lastMap;
            ray.Velocity = currentVelocity;
            ray.ParentVelocity = parentVel;
            ray.Direction = rayDirection;
            ray.Length = rayDistance;
            ray.Reach = GetReach(projFix);
        }

        CastRays();

        for (var i = 0; i < _rayCount; i++)
        {
            var ray = _rays[i];
            var (uid, projectileComp, physicsComp, xform) = (ray.Uid, ray.Projectile, ray.Body, ray.Xform);
            if (projectileComp.ProjectileSpent || TerminatingOrDeleted(uid))
                continue;

            var (currentVelocity, parentVel, rayDirection) = (ray.Velocity, ray.ParentVelocity, ray.Direction);
            var (lastMap, projFix) = (ray.Start, ray.Fixture);
            // SCM-end

            // do not process other grid velocity if we are gridded
            // SCM-start
            if (!ProcessHits(ray.Hits))
            {
                if (projectileComp.RaycastResetVelocity != null)
                {
                    _physics.SetLinearVelocity(uid, currentVelocity, body: physicsComp);
                    projectileComp.RaycastResetVelocity = null;
                }

                if (!ray.Near)
                    TryFreeFlight(uid, projectileComp, physicsComp, xform, frameTime);
            }
            // SCM-end

            bool ProcessHits(List<(EntityUid Entity, float Distance)> hits) // SCM: IEnumerable<RayCastResults>
            {
                // Process the closest hit
                // IntersectRay results are not guaranteed to be sorted by distance, so we go through them all.
                (EntityUid? Uid, float Distance) minHit = (null, float.MaxValue);
                foreach (var hit in hits)
                {
                    var hitEnt = hit.Entity; // SCM

                    if (!_physQuery.TryComp(hitEnt, out var otherBody) || !_fixQuery.TryComp(hitEnt, out var otherFix))
                        continue;

                    Fixture? hitFix = null;
                    foreach (var kv in otherFix.Fixtures)
                    {
                        if (kv.Value.Hard)
                        {
                            hitFix = kv.Value;
                            break;
                        }
                    }
                    if (hitFix == null)
                        continue;
                    // this is cursed but necessary
                    var ourEv = new PreventCollideEvent(uid, hitEnt, physicsComp, otherBody, projFix, hitFix);
                    RaiseLocalEvent(uid, ref ourEv);
                    if (ourEv.Cancelled)
                        continue;

                    var otherEv = new PreventCollideEvent(hitEnt, uid, otherBody, physicsComp, hitFix, projFix);
                    RaiseLocalEvent(hitEnt, ref otherEv);
                    if (otherEv.Cancelled)
                        continue;

                    if (hit.Distance < minHit.Distance)
                        minHit = (hitEnt, hit.Distance);
                }
                if (minHit.Uid == null)
                    return false;

                // teleport us so we hit it
                var hitXform = Transform(minHit.Uid.Value);
                var hitMapCoord = lastMap.Offset(rayDirection * minHit.Distance);
                var hitPos = _transformSystem.ToCoordinates(hitMapCoord);
                // if we somehow hit something not directly parented to space or a grid
                if (hitXform.Coordinates.EntityId != hitXform.GridUid && hitXform.GridUid != null)
                    hitPos = _transformSystem.WithEntityId(hitPos, hitXform.GridUid.Value);

                if (projectileComp.RaycastResetVelocity == null)
                {
                    projectileComp.RaycastResetVelocity = currentVelocity + parentVel; // record specifically world velocity
                    var curVel = physicsComp.LinearVelocity;
                    curVel.Normalize();
                    var resetTo = 1f / frameTime;
                    curVel *= resetTo;
                    _physics.SetLinearVelocity(uid, curVel, body: physicsComp);
                }

                _transformSystem.SetCoordinates(uid, hitPos);

                return true;
            }
        }
    }
}
