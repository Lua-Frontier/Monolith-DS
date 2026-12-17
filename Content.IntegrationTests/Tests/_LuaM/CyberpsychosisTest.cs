/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Linq;
using Content.Server._LuaM.Cyberware;
using Content.Server.Body.Systems;
using Content.Shared._LuaM.Cyberware;
using Content.Shared.Damage;
using Content.Shared.Mind;
using Content.Shared.Players;
using Robust.Server.Player;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class CyberpsychosisTest
{
    [Test]
    public async Task PhysicalDamageTriggersPsychosisOnlyAboveLimitOnUnprotectedGrid()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Connected = true,
            DummyTicker = false,
            Dirty = true,
        });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var player = server.ResolveDependency<IPlayerManager>().Sessions.Single();

        await server.WaitAssertion(() =>
        {
            var human = entities.SpawnEntity("MobHuman", map.GridCoords);
            entities.System<SharedMindSystem>().TransferTo(player.ContentData()!.Mind!.Value, human);
            var body = entities.System<BodySystem>();
            var torso = body.GetRootPartOrNull(human)!.Value.Entity;
            var humanity = entities.System<HumanitySystem>();
            var limit = entities.GetComponent<HumanityComponent>(human);
            var damage = entities.System<DamageableSystem>();

            // LuaM-start
            void Install(string slot, string prototype, float cost)
            {
                body.TryCreateOrganSlot(torso, slot, out _);
                var organ = entities.SpawnEntity(prototype, map.GridCoords);
                // Keep the guaranteed trigger independent of implant balance changes.
                entities.GetComponent<CyberwareHumanityComponent>(organ).Cost = cost;
                Assert.That(body.InsertOrgan(torso, organ, slot));
            }
            // LuaM-end

            void Hit(string type)
            {
                var delta = damage.TryChangeDamage(human,
                    new DamageSpecifier { DamageDict = { [type] = 8 } }, ignoreResistances: true);
                Assert.That(delta?.GetTotal().Float(), Is.Positive);
            }

            Install("cns", "OrganCNSSandevistan", 3f); // LuaM
            Assert.That(humanity.GetMaxHumanity((human, limit)), Is.EqualTo(5f));
            Assert.That(humanity.GetUsedHumanity(human), Is.EqualTo(3f));
            Hit("Blunt");
            Assert.That(entities.HasComponent<CyberpsychosisComponent>(human), Is.False);

            // Chrome intolerance sets the limit to zero. Four excess points guarantee a proc.
            Install("subdermal", "OrganDermalArmor", 1f); // LuaM
            entities.EnsureComponent<ChromeIntoleranceComponent>(human);
            Assert.That(humanity.GetUsedHumanity(human), Is.EqualTo(4f));
            Assert.That(humanity.GetMaxHumanity((human, limit)), Is.Zero);
            Hit("Heat");
            Assert.That(entities.HasComponent<CyberpsychosisComponent>(human), Is.False);

            entities.EnsureComponent<CyberpsychosisBlockerComponent>(map.Grid);
            Hit("Blunt");
            Assert.That(entities.HasComponent<CyberpsychosisComponent>(human), Is.False);
            entities.RemoveComponent<CyberpsychosisBlockerComponent>(map.Grid);
            Hit("Blunt");
            Assert.That(entities.HasComponent<CyberpsychosisComponent>(human));
            Assert.That(entities.HasComponent<CyberpsychosisGlitchComponent>(player.AttachedEntity));
        });

        await pair.RunTicksSync(5);
        await pair.CleanReturnAsync();
    }
}
