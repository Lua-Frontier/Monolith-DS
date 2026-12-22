/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class PlanetShieldTest
{
    [Test]
    public async Task ShieldStaysOnLandedHullAndRecoversInAtmosphere()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var power = server.System<SharedPowerReceiverSystem>();
        var layers = await BuildStandalone(pair);
        var ground = layers[0];
        var air = layers[1];
        await LayTiles(pair, ground, new Vector2i(-4, -4), new Vector2i(23, 23));
        var hull = await BuildHull(pair, Transform(ground).MapID);
        await MapInitHull(pair, hull);
        await AddLandingThrusters(pair, hull, 3);
        var pilot = await HoldVertical(pair, hull, ShuttleButtons.None);
        var primary = EntityUid.Invalid;
        var field = EntityUid.Invalid;

        TransformComponent Transform(EntityUid uid) => entities.GetComponent<TransformComponent>(uid);
        EntityUid AddEmitter(EntityUid grid, float x)
        {
            var uid = entities.SpawnEntity("ShieldGeneratorSmall", new EntityCoordinates(grid, new Vector2(x, 5.5f)));
            power.SetNeedsPower(uid, false);
            return uid;
        }

        // Exercise the shield-first callback order, before the projectile's own phase filter.
        void CheckProjectiles()
        {
            var fixtures = server.System<FixtureSystem>();
            var emitter = entities.GetComponent<ShipShieldEmitterComponent>(primary);
            foreach (var own in new[] { true, false })
            {
                var shot = entities.SpawnEntity("20mmBullet", new EntityCoordinates(hull, new Vector2(6.5f)));
                entities.EnsureComponent<ProjectileGridPhaseComponent>(shot).SourceGrid = own ? hull : ground;
                var before = emitter.Damage;
                var collision = new PreventCollideEvent(field, shot,
                    entities.GetComponent<PhysicsComponent>(field), entities.GetComponent<PhysicsComponent>(shot),
                    fixtures.GetFixtureOrNull(field, "shield")!, fixtures.GetFixtureOrNull(shot, "projectile")!);
                entities.EventBus.RaiseLocalEvent(field, ref collision);
                Assert.That(collision.Cancelled, Is.EqualTo(own));
                Assert.That(entities.GetComponent<ProjectileComponent>(shot).ProjectileSpent, Is.EqualTo(!own));
                Assert.That(emitter.Damage > before, Is.EqualTo(!own));
                if (own)
                    entities.DeleteEntity(shot);
            }
        }

        void CheckField()
        {
            Assert.That(entities.GetComponent<ShipShieldEmitterComponent>(primary).Shield, Is.EqualTo(field));
            var owner = entities.GetComponent<ShipShieldedComponent>(hull);
            Assert.That(owner.Shield, Is.EqualTo(field));
            Assert.That(owner.Source, Is.EqualTo(primary));
            Assert.That(Transform(field).ParentUid, Is.EqualTo(hull));
            Assert.That(Transform(field).MapUid, Is.EqualTo(Transform(hull).MapUid));
        }

        await server.WaitPost(() =>
        {
            primary = AddEmitter(hull, 4.5f);
            AddEmitter(ground, 19.5f);
        });
        await server.WaitRunTicks(65);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.HasComponent<ShipShieldedComponent>(ground), Is.False);
            field = entities.GetComponent<ShipShieldedComponent>(hull).Shield;
            CheckField();
            maps.SetTile(hull, entities.GetComponent<MapGridComponent>(hull), new Vector2i(7, 7), Tile.Empty);
        });
        await server.WaitRunTicks(3);
        await server.WaitAssertion(CheckField);
        await server.WaitAssertion(CheckProjectiles);
        var backup = EntityUid.Invalid;
        await server.WaitPost(() => backup = AddEmitter(hull, 8.5f));
        await server.WaitRunTicks(65);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<ShipShieldEmitterComponent>(backup).Shield, Is.Null);
            entities.DeleteEntity(backup);
            CheckField();
            Assert.That(levels.WgTryBeginLiftoff(hull, FindShuttleConsole(entities, hull), pilot, out var reason),
                Is.True, reason);
        });
        for (var i = 0; i < 50 && Transform(hull).MapUid != air; i++)
        {
            await server.WaitRunTicks(15);
            await server.WaitAssertion(CheckField);
        }
        await server.WaitAssertion(() =>
        {
            Assert.That(Transform(hull).MapUid, Is.EqualTo(air));
            entities.DeleteEntity(field);
            Assert.That(entities.HasComponent<ShipShieldedComponent>(hull), Is.False);
            Assert.That(entities.GetComponent<ShipShieldEmitterComponent>(primary).Shield, Is.Null);
        });
        await server.WaitRunTicks(65);
        await server.WaitAssertion(() =>
        {
            var previous = field;
            field = entities.GetComponent<ShipShieldedComponent>(hull).Shield;
            Assert.That(field, Is.Not.EqualTo(previous));
            CheckField();
            CheckProjectiles();
            power.SetNeedsPower(primary, true);
        });
        await server.WaitRunTicks(65);
        await server.WaitAssertion(() => Assert.That(entities.HasComponent<ShipShieldedComponent>(hull), Is.False));
        await Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }
}
