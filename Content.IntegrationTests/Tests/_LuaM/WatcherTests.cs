/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Server._LuaM.Watcher;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Explosion;
using Content.Shared.Mobs.Systems;
using Content.Shared.Projectiles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class WatcherTests
{
    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";

    [Test]
    public async Task WatcherResistsDamageAndRetreatsFromShotsAndBlasts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var damageSystem = server.System<DamageableSystem>();
        var hunt = server.System<WatcherSystem>();
        var transform = server.System<SharedTransformSystem>();
        var mobState = server.System<MobStateSystem>();

        await server.WaitAssertion(() =>
        {
            var coordinates = new MapCoordinates(Vector2.Zero, map.MapId);
            var watcher = entities.SpawnEntity("LuaMWatcher", map.GridCoords);
            var projectile = entities.SpawnEntity(null, coordinates);
            entities.AddComponent<ProjectileComponent>(projectile);
            var state = entities.GetComponent<WatcherComponent>(watcher);
            var damageable = entities.GetComponent<DamageableComponent>(watcher);
            var damage = new DamageSpecifier(server.ResolveDependency<IPrototypeManager>().Index(Blunt), 10);

            Assert.That(state.Target, Is.Null);
            damageSystem.TryChangeDamage(watcher, damage);
            Assert.That(damageable.TotalDamage.Float(), Is.Zero);
            Assert.That(state.Repelled, Is.False);

            var target = entities.SpawnEntity("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, target);
            hunt.Update(0);
            Assert.That(state.Target, Is.EqualTo(target));
            Assert.That(state.Visible, Is.True);
            Assert.That(transform.GetMapCoordinates(watcher).MapId, Is.EqualTo(map.MapId));
            transform.SetCoordinates(watcher, map.GridCoords.Offset(new Vector2(1, 0)));
            state.Visible = true;
            damageSystem.TryChangeDamage(watcher, damage, tool: projectile);
            Assert.That(damageable.TotalDamage.Float(), Is.Zero);
            Assert.That(state.Repelled, Is.False);
            damageSystem.TryChangeDamage(watcher, damage * 9f, tool: projectile);
            Assert.That(state.Repelled, Is.True);

            state.Repelled = false;
            var explosion = new GetExplosionResistanceEvent("Default");
            entities.EventBus.RaiseLocalEvent(watcher, ref explosion);
            Assert.That(explosion.DamageCoefficient, Is.Zero);
            Assert.That(state.Repelled, Is.True);
            hunt.Update(0);
            Assert.That(state.Visible, Is.False);
            Assert.That(state.NextAction, Is.GreaterThan(timing.CurTime));
            Assert.That(transform.GetMapCoordinates(watcher).MapId, Is.EqualTo(MapId.Nullspace));
            Assert.That(mobState.IsAlive(target), Is.True);

            entities.DeleteEntity(projectile);
            entities.DeleteEntity(watcher);
        });

        await pair.CleanReturnAsync();
    }
}
