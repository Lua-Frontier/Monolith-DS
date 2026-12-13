/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Goobstation.Common.Grab;
using Content.Goobstation.Shared.GrabIntent;
using Content.Shared._LuaM.Throwing;
using Content.Shared.CombatMode;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class HardGrabThrowTest
{
    [TestCase("MobReptilian")]
    [TestCase("MobPlaf")]
    [TestCase("MobHuman")]
    public async Task ThrowFromHardGrab(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        await server.WaitAssertion(() =>
        {
            var user = entities.SpawnEntity(prototype, map.GridCoords);
            var target = entities.SpawnEntity("MobHuman", map.GridCoords.Offset(Vector2.UnitX));
            var pulling = server.System<PullingSystem>();
            server.System<SharedCombatModeSystem>().SetInCombatMode(user, true);
            Assert.That(pulling.TryStartPull(user, target), Is.True);
            var grab = entities.GetComponent<GrabIntentComponent>(user);
            Assert.That(grab.GrabStage, Is.EqualTo(GrabStage.Soft));

            var melee = entities.GetComponent<MeleeWeaponComponent>(user);
            melee.NextAttack = default;
            Assert.That(server.System<GrabIntentSystem>().TryGrab(target, user), Is.True);
            Assert.That(grab.GrabStage, Is.EqualTo(GrabStage.Hard));
            melee.NextAttack = default;
            var destination = map.GridCoords.Offset(Vector2.UnitX * 4);
            Assert.That(server.System<PredictedThrowSystem>().ThrowHeldItem(user, destination), Is.True);
            Assert.That(pulling.IsPulling(user), Is.False);
            Assert.That(entities.HasComponent<ThrownItemComponent>(target), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
