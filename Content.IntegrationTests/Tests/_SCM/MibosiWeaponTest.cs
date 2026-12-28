using System.Linq;
using System.Numerics;
using Content.Server._SCM.Mibosi;
using Content.Server.Atmos.Components;
using Content.Server.Projectiles;
using Content.Shared._SCM.Concussion;
using Content.Shared._SCM.Mibosi;
using Content.Shared.Actions;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class MibosiWeaponTest
{
    [Test]
    public async Task KatanaParriesProjectilesAndBeamsUntilUnwielded()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var hands = server.System<SharedHandsSystem>();
        var wield = server.System<SharedWieldableSystem>();
        var actions = server.System<SharedActionsSystem>();
        var parry = server.System<MibosiParrySystem>();
        var guns = server.System<SharedGunSystem>();
        var shots = server.System<ProjectileSystem>();
        var transform = server.System<SharedTransformSystem>();
        var random = server.ResolveDependency<IRobustRandom>();

        await server.WaitAssertion(() =>
        {
            var origin = new EntityCoordinates(map.MapUid, 10f, 10f);
            var source = origin.Offset(Vector2.UnitX * 4);
            var oni = em.SpawnEntity("MobOni", origin);
            var shooter = em.SpawnEntity("MobHuman", source);
            var sword = em.SpawnEntity("WeaponMibosiKatana", origin);
            var grip = em.GetComponent<WieldableComponent>(sword);
            Assert.That(hands.TryPickupAnyHand(oni, sword));
            Assert.That(wield.TryWield(sword, grip, oni));
            var (id, button) = actions.GetActions(oni).Single(a => a.Comp.BaseEvent is MibosiParryEvent);
            var movement = em.GetComponent<MovementSpeedModifierComponent>(oni);
            server.System<MovementSpeedModifierSystem>().RefreshMovementSpeedModifiers(oni);
            var speed = movement.CurrentWalkSpeed;
            actions.PerformAction(oni, null, id, button, button.BaseEvent, server.Timing.CurTime, false);
            var guard = em.GetComponent<MibosiGuardComponent>(oni);
            Assert.That(guard.EndTime - server.Timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(2)));
            Assert.That(movement.CurrentWalkSpeed, Is.EqualTo(speed * 0.5f).Within(0.001f));

            transform.SetWorldRotation(oni, (-Vector2.UnitX).ToWorldAngle());
            Assert.That(parry.Covers(oni, -Vector2.UnitX), Is.False);
            transform.SetWorldRotation(oni, Vector2.UnitX.ToWorldAngle());
            Assert.That(parry.Covers(oni, -Angle.FromDegrees(59).ToVec()));
            Assert.That(parry.Covers(oni, -Angle.FromDegrees(61).ToVec()), Is.False);

            // The first sample from seed 0 is above 0.5 and from seed 1 below 0.5.
            for (var seed = 0; seed <= 1; seed++)
            {
                var bullet = em.SpawnEntity("Bullet9x19mmFMJ", origin.Offset(Vector2.UnitX * 0.4f));
                guns.ShootProjectile(bullet, -Vector2.UnitX, Vector2.Zero, shooter, shooter);
                var shot = em.GetComponent<ProjectileComponent>(bullet);
                var body = em.GetComponent<PhysicsComponent>(bullet);
                shot.RaycastResetVelocity = -Vector2.UnitX * 80;
                random.SetSeed(seed);
                shots.ProjectileCollide((bullet, shot, body), oni);
                Assert.That(em.GetComponent<MibosiDeflectedComponent>(bullet).Defender, Is.EqualTo(oni));
                Assert.That(shot.ProjectileSpent, Is.EqualTo(seed == 0));
                if (seed == 0)
                    continue;

                Assert.That(shot.Shooter, Is.EqualTo(oni));
                Assert.That(shot.RaycastResetVelocity, Is.Null);
                Assert.That(body.LinearVelocity.X, Is.EqualTo(80f).Within(0.01f));
                em.DeleteEntity(bullet);
            }

            var laser = em.SpawnEntity("RedLaser", source);
            random.SetSeed(1);
            guns.ShootHitscan(laser, source, -Vector2.UnitX, shooter, shooter);
            Assert.That(em.HasComponent<MibosiDeflectedComponent>(laser));
            Assert.That(em.GetComponent<DamageableComponent>(shooter).TotalDamage, Is.GreaterThan(FixedPoint2.Zero));

            var first = em.SpawnEntity("MobHuman", origin.Offset(Vector2.UnitX * 2));
            var behind = em.SpawnEntity("MobHuman", origin.Offset(-Vector2.UnitX * 2));
            var beam = em.SpawnEntity("Coilgun18x160mm", source);
            guns.ShootHitscan(beam, source, -Vector2.UnitX, shooter, shooter);
            Assert.That(em.HasComponent<MibosiDeflectedComponent>(beam));
            Assert.That(em.GetComponent<DamageableComponent>(first).TotalDamage, Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(em.GetComponent<DamageableComponent>(behind).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(em.GetComponent<DamageableComponent>(oni).TotalDamage, Is.EqualTo(FixedPoint2.Zero));

            Assert.That(wield.TryUnwield(sword, grip, oni, force: true));
            Assert.That(em.HasComponent<MibosiGuardComponent>(oni), Is.False);
            Assert.That(movement.CurrentWalkSpeed, Is.EqualTo(speed).Within(0.001f));
            Assert.That(actions.GetActions(oni).Any(a => a.Comp.BaseEvent is MibosiParryEvent), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task KanaboDashRequiresOniAndHitsAtDestination()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var hands = server.System<SharedHandsSystem>();
        var wield = server.System<SharedWieldableSystem>();
        var actions = server.System<SharedActionsSystem>();
        var transform = server.System<SharedTransformSystem>();
        var start = new Vector2(10, 10);
        var end = start + Vector2.UnitX * 5;
        EntityUid oni = default, near = default, far = default;
        FixedPoint2 Blunt(EntityUid actor) =>
            em.GetComponent<DamageableComponent>(actor).Damage.DamageDict.TryGetValue("Blunt", out var value)
                ? value
                : FixedPoint2.Zero;

        await server.WaitAssertion(() =>
        {
            var origin = new EntityCoordinates(map.MapUid, start);
            var target = new EntityCoordinates(map.MapUid, end);
            var human = em.SpawnEntity("MobHuman", origin.Offset(-Vector2.UnitX));
            var spare = em.SpawnEntity("WeaponMibosiKanabo", origin);
            Assert.That(hands.TryPickupAnyHand(human, spare));
            Assert.That(wield.TryWield(spare, em.GetComponent<WieldableComponent>(spare), human), Is.False);
            Assert.That(actions.GetActions(human).Any(a => a.Comp.BaseEvent is MibosiDashEvent), Is.False);

            oni = em.SpawnEntity("MobOni", origin);
            near = em.SpawnEntity("MobOni", target.Offset(Vector2.UnitY * 1.5f));
            far = em.SpawnEntity("MobOni", origin.Offset(Vector2.UnitY * 1.5f));
            // The test map is in vacuum. Barotrauma also deals blunt damage.
            foreach (var actor in new[] { oni, near, far })
                em.EnsureComponent<PressureImmunityComponent>(actor);

            var weapon = em.SpawnEntity("WeaponMibosiKanabo", origin);
            Assert.That(hands.TryPickupAnyHand(oni, weapon));
            Assert.That(wield.TryWield(weapon, em.GetComponent<WieldableComponent>(weapon), oni));
            var (id, action) = actions.GetActions(oni).Single(a => a.Comp.BaseEvent is MibosiDashEvent);
            var dash = (MibosiDashEvent) action.BaseEvent;
            dash.Target = target;
            actions.PerformAction(oni, null, id, action, dash, server.Timing.CurTime, false);
            Assert.That(dash.Handled);
            Assert.That(em.HasComponent<MibosiDashComponent>(oni));
            Assert.That(Blunt(near), Is.EqualTo(FixedPoint2.Zero));
        });

        await pair.RunTicksSync(18);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<MibosiDashComponent>(oni), Is.False);
            Assert.That(Vector2.Distance(transform.GetWorldPosition(oni), end), Is.LessThan(0.75f));
            Assert.That(Blunt(near), Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(Blunt(far), Is.EqualTo(FixedPoint2.Zero));
            Assert.That(Blunt(oni), Is.EqualTo(FixedPoint2.Zero));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task KanaboSweepHitsEveryOniInFrontButNotTheWielder()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var hands = server.System<SharedHandsSystem>();
        var wield = server.System<SharedWieldableSystem>();
        var actions = server.System<SharedActionsSystem>();

        await server.WaitAssertion(() =>
        {
            var origin = new EntityCoordinates(map.MapUid, 10f, 10f);
            var oni = em.SpawnEntity("MobOni", origin);
            var weapon = em.SpawnEntity("WeaponMibosiKanabo", origin);
            Assert.That(hands.TryPickupAnyHand(oni, weapon));
            Assert.That(wield.TryWield(weapon, em.GetComponent<WieldableComponent>(weapon), oni));

            var targets = new EntityUid[6];
            for (var i = 0; i < targets.Length; i++)
                targets[i] = em.SpawnEntity("MobOni", origin.Offset(new Vector2(1.5f, (i - 2.5f) * 0.9f)));
            var behind = em.SpawnEntity("MobOni", origin.Offset(-Vector2.UnitX));
            var (id, action) = actions.GetActions(oni).Single(a => a.Comp.BaseEvent is MibosiSweepEvent);
            var sweep = (MibosiSweepEvent) action.BaseEvent;
            sweep.Target = origin.Offset(Vector2.UnitX * 2);
            actions.PerformAction(oni, null, id, action, sweep, server.Timing.CurTime, false);
            Assert.That(sweep.Handled);
            foreach (var target in targets)
            {
                Assert.That(em.HasComponent<ConcussedComponent>(target));
                Assert.That(em.GetComponent<DamageableComponent>(target).TotalDamage, Is.GreaterThan(FixedPoint2.Zero));
            }

            Assert.That(em.GetComponent<DamageableComponent>(oni).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
            Assert.That(em.GetComponent<DamageableComponent>(behind).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
        });

        await pair.CleanReturnAsync();
    }
}
