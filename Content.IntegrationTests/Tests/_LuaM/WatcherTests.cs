/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Server._LuaM.Watcher;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Explosion;
using Content.Shared.Gravity;
using Content.Shared.Mobs.Systems;
using Content.Shared.Projectiles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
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

    [TestCase("N14DoorMetalSecure", false)]
    [TestCase("N14DoorShutterRoller", true)]
    public async Task WatcherOpensClosedDoorToReachTarget(string doorPrototype, bool closeOnTheWay)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var mapSystem = server.System<SharedMapSystem>();
        var transform = server.System<SharedTransformSystem>();
        EntityUid watcher = default;
        EntityUid door = default;

        // -- Две открытые комнаты, между ними стена с дверью: наблюдатель слева, игрок справа.
        // -- Открытое место важно: в узком коридоре стены сами тормозили его у двери, а на улице он кружил
        await server.WaitAssertion(() =>
        {
            var grid = map.Grid;
            for (var x = -1; x <= 12; x++)
            {
                for (var y = -4; y <= 4; y++)
                {
                    mapSystem.SetTile(grid.Owner, grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                    if (x is -1 or 12 || y is -4 or 4 || x == 6 && y != 0)
                        entities.SpawnEntity("WallSolid", Tile(map, x, y));
                }
            }

            var gravity = entities.EnsureComponent<GravityComponent>(grid);
            gravity.Enabled = true;
            entities.Dirty(grid, gravity);

            door = entities.SpawnEntity(doorPrototype, Tile(map, 6, 0));
            var target = entities.SpawnEntity("MobHuman", Tile(map, 10, 0));
            server.PlayerMan.SetAttachedEntity(pair.Player!, target);
            watcher = entities.SpawnEntity("LuaMWatcher", Tile(map, 2, 0));
            Assert.That(entities.GetComponent<DoorComponent>(door).State, Is.EqualTo(DoorState.Closed));
            if (closeOnTheWay)
                server.System<SharedDoorSystem>().StartOpening(door);
        });

        var opened = false;
        var passed = false;
        var closed = !closeOnTheWay;
        for (var i = 0; i < 90 && !passed; i++)
        {
            await pair.RunTicksSync(10);
            await server.WaitPost(() =>
            {
                var state = entities.GetComponent<WatcherComponent>(watcher);
                if (state.Target != null)
                    state.DisappearsAt = timing.CurTime + TimeSpan.FromMinutes(1);

                // -- Второй случай: дверь была открыта, её захлопнули, когда он уже шёл через неё
                var position = transform.GetMapCoordinates(watcher);
                if (!closed && position.Position.X > 3.5f
                    && entities.GetComponent<DoorComponent>(door).State == DoorState.Open)
                {
                    closed = true;
                    server.System<SharedDoorSystem>().TryClose(door);
                }
                else if (closed)
                    opened |= entities.GetComponent<DoorComponent>(door).State is DoorState.Opening or DoorState.Open;
                passed = position.MapId == map.MapId && position.Position.X > 7f;
            });
        }

        Assert.Multiple(() =>
        {
            Assert.That(opened, Is.True, "door was never opened");
            Assert.That(passed, Is.True, "watcher never got past the door");
        });

        await pair.CleanReturnAsync();
    }

    private static EntityCoordinates Tile(TestMapData map, int x, int y)
    {
        return new EntityCoordinates(map.Grid, x + 0.5f, y + 0.5f);
    }
}
