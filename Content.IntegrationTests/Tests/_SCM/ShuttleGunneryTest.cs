/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using System;
using System.Numerics;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._RMC14.Weapons.Ranged.Prediction; // SCM
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ShuttleGunneryTest
{
    // SCM-start
    [Test]
    public async Task PredictedProjectileOutlivesShooter()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var client = pair.Client.EntMan;
        EntityUid shooter = default;
        EntityUid projectile = default;
        NetEntity netShooter = default;
        NetEntity netProjectile = default;

        await server.WaitPost(() =>
        {
            var viewer = entities.SpawnEntity("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, viewer);
            shooter = entities.SpawnEntity(null, map.GridCoords);
            projectile = entities.SpawnEntity(null, map.GridCoords);
            var predicted = entities.AddComponent<PredictedProjectileServerComponent>(projectile);
            predicted.ClientId = projectile.Id;
            predicted.ClientEnt = shooter;
            netShooter = entities.GetNetEntity(shooter);
            netProjectile = entities.GetNetEntity(projectile);
        });

        await CheckClient(netShooter);
        await server.WaitPost(() =>
        {
            entities.DeleteEntity(shooter);
            entities.Dirty(projectile, entities.GetComponent<PredictedProjectileServerComponent>(projectile));
        });
        await CheckClient(NetEntity.Invalid);

        await server.WaitAssertion(() =>
        {
            var predicted = entities.GetComponent<PredictedProjectileServerComponent>(projectile);
            Assert.That(predicted.ClientEnt, Is.EqualTo(shooter));
            predicted.ClientEnt = null;
            entities.Dirty(projectile, predicted);
        });
        await CheckClient(null);

        async Task CheckClient(NetEntity? expected)
        {
            await pair.RunTicksSync(5);
            await pair.Client.WaitAssertion(() =>
            {
                var predicted = client.GetComponent<PredictedProjectileServerComponent>(client.GetEntity(netProjectile));
                Assert.That(predicted.ClientId, Is.EqualTo(projectile.Id));
                if (expected is { Valid: true })
                    Assert.That(predicted.ClientEnt, Is.Not.EqualTo(EntityUid.Invalid));
                Assert.That(predicted.ClientEnt, Is.EqualTo(client.GetEntity(expected)));
            });
        }

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task FangOnMovingGrid()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var physics = server.System<SharedPhysicsSystem>();
        var transform = server.System<SharedTransformSystem>();
        EntityUid gun = default;
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var y = 0; y <= 13; y++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(0, y), map.Tile.Tile);

            transform.SetWorldPosition(map.Grid, new Vector2(-100, 379));
            transform.SetWorldRotation(map.Grid, Angle.FromDegrees(167));
            gun = entities.SpawnEntity("WeaponTurretFang", new EntityCoordinates(map.Grid, 0.5f, 13.5f));
            physics.SetLinearVelocity(map.Grid, new Vector2(-23.7f, -14.3f));
            physics.SetAngularVelocity(map.Grid, -0.085f);
            server.System<GunSystem>().AttemptShots(gun, gun, entities.GetComponent<GunComponent>(gun),
                new EntityCoordinates(map.Grid, 0.5f, 313.5f), TimeSpan.FromSeconds(0.2));
        });

        await server.WaitRunTicks(12);
        await server.WaitAssertion(() =>
        {
            var query = entities.AllEntityQueryEnumerator<ProjectileComponent>();
            var count = 0;
            while (query.MoveNext(out var uid, out var projectile))
            {
                if (projectile.Weapon != gun)
                    continue;

                var velocity = physics.GetMapLinearVelocity(uid);
                var forward = transform.GetWorldRotation(map.Grid).RotateVec(Vector2.UnitY);
                Assert.That(Vector2.Dot(Vector2.Normalize(velocity), forward), Is.GreaterThan(0.97f),
                    $"Projectile velocity {velocity}, expected heading {forward}");
                var displacement = transform.GetWorldPosition(uid) - transform.GetWorldPosition(gun);
                Assert.That(Vector2.Dot(Vector2.Normalize(displacement), forward), Is.GreaterThan(0.97f),
                    $"Projectile displacement {displacement}, expected heading {forward}");
                count++;
            }

            Assert.That(count, Is.GreaterThanOrEqualTo(2), "Fang did not fire a burst");
        });
        await pair.CleanReturnAsync();
    }
}
