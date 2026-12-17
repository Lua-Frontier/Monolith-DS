/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Atmos;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class BodyPartReplicationTest
{
    [Test]
    public async Task ArmDamageOnlyUpdatesChangedComponents()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var client = pair.Client.EntMan;
        var map = await pair.CreateTestMap();
        var damage = server.System<DamageableSystem>();
        EntityUid human = default;
        EntityUid arm = default;
        NetEntity netHuman = default;
        NetEntity netArm = default;

        await server.WaitPost(() =>
        {
            // Keep environmental damage out of the replication checks.
            var moles = new float[Atmospherics.AdjustedNumberOfGases];
            moles[(int) Gas.Oxygen] = 21.824779f;
            moles[(int) Gas.Nitrogen] = 82.10312f;
            server.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, new GasMixture(moles, Atmospherics.T20C));
            human = entities.SpawnEntity("MobHuman", new EntityCoordinates(map.MapUid, 40, 40));
            server.PlayerMan.SetAttachedEntity(pair.Player!, human);
            arm = server.System<SharedBodySystem>()
                .GetBodyChildrenOfType(human, BodyPartType.Arm, symmetry: BodyPartSymmetry.Right)
                .First().Id;
            netHuman = entities.GetNetEntity(human);
            netArm = entities.GetNetEntity(arm);
        });
        await pair.RunTicksSync(5);

        void ChangeDamage(EntityUid limb, int delta, bool canSever = false)
        {
            var change = damage.TryChangeDamage(limb,
                new DamageSpecifier { DamageDict = { ["Blunt"] = delta } },
                ignoreResistances: true,
                ignoreGlobalModifiers: true,
                canSever: canSever);
            Assert.That(change?.GetTotal().Float(), Is.EqualTo(delta));
        }

        void AssertArm(IEntityManager manager, EntityUid owner, EntityUid limb, int amount, TargetIntegrity status)
        {
            var part = manager.GetComponent<BodyPartComponent>(limb);
            var targeting = manager.GetComponent<TargetingComponent>(owner);
            var enabled = status is not (TargetIntegrity.Disabled or TargetIntegrity.Severed);
            EntityUid? expectedBody = status == TargetIntegrity.Severed ? null : owner;
            Assert.Multiple(() =>
            {
                Assert.That(manager.GetComponent<DamageableComponent>(limb).TotalDamage.Float(), Is.EqualTo(amount));
                Assert.That(part.Body, Is.EqualTo(expectedBody));
                Assert.That(part.Enabled, Is.EqualTo(enabled));
                Assert.That(targeting.BodyStatus[TargetBodyPart.RightArm], Is.EqualTo(status));
            });
        }

        async Task CheckClient(int amount, TargetIntegrity status)
        {
            await pair.RunTicksSync(5);
            await pair.Client.WaitAssertion(() =>
                AssertArm(client, client.GetEntity(netHuman), client.GetEntity(netArm), amount, status));
        }

        async Task ChangeArm(int delta, int amount, TargetIntegrity status, bool canSever = false)
        {
            await server.WaitAssertion(() =>
            {
                var part = entities.GetComponent<BodyPartComponent>(arm);
                var targeting = entities.GetComponent<TargetingComponent>(human);
                var partTick = part.LastModifiedTick;
                var targetTick = targeting.LastModifiedTick;
                var previousPart = (part.Enabled, part.Body);
                var previousStatus = targeting.BodyStatus[TargetBodyPart.RightArm];

                ChangeDamage(arm, delta, canSever);
                AssertArm(entities, human, arm, amount, status);
                Assert.Multiple(() =>
                {
                    Assert.That(part.LastModifiedTick != partTick, Is.EqualTo(previousPart != (part.Enabled, part.Body)));
                    Assert.That(targeting.LastModifiedTick != targetTick, Is.EqualTo(previousStatus != status));
                });
            });
            await CheckClient(amount, status);
        }

        await ChangeArm(1, 1, TargetIntegrity.Healthy);
        await ChangeArm(14, 15, TargetIntegrity.LightlyWounded);
        await ChangeArm(85, 100, TargetIntegrity.Disabled);
        await ChangeArm(-100, 0, TargetIntegrity.Healthy);

        // Healing above the sever threshold must leave the arm attached even without a new targeting state.
        await ChangeArm(175, 175, TargetIntegrity.Disabled);
        await ChangeArm(-5, 170, TargetIntegrity.Disabled);
        await server.WaitAssertion(() =>
        {
            var left = server.System<SharedBodySystem>()
                .GetBodyChildrenOfType(human, BodyPartType.Arm, symmetry: BodyPartSymmetry.Left)
                .First().Id;
            var targeting = entities.GetComponent<TargetingComponent>(human);
            var tick = targeting.LastModifiedTick;
            ChangeDamage(left, 1);
            Assert.That(targeting.LastModifiedTick, Is.EqualTo(tick));
        });
        await pair.RunTicksSync(30);
        await CheckClient(170, TargetIntegrity.Disabled);

        // A real severing hit must still detach the same arm on both sides.
        await ChangeArm(1, 171, TargetIntegrity.Severed, canSever: true);

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TorsoRepairsGroinStatusWithoutRevivingDeadParts()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var body = server.System<SharedBodySystem>();
        EntityUid human = default;
        await server.WaitPost(() => human = entities.SpawnAtPosition("MobHuman", map.GridCoords));
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            var torso = body.GetBodyChildrenOfType(human, BodyPartType.Torso).First();
            var targeting = entities.GetComponent<TargetingComponent>(human);
            var status = targeting.BodyStatus;
            var tick = targeting.LastModifiedTick;
            status.Remove(TargetBodyPart.Groin);
            body.CheckBodyPart((torso.Id, torso.Component), TargetBodyPart.Torso, false);
            Assert.That(status[TargetBodyPart.Groin], Is.EqualTo(status[TargetBodyPart.Torso]));
            Assert.That(targeting.LastModifiedTick, Is.Not.EqualTo(tick));

            status[TargetBodyPart.Torso] = TargetIntegrity.Dead;
            body.CheckBodyPart((torso.Id, torso.Component), TargetBodyPart.Torso, false);
            Assert.That(status[TargetBodyPart.Torso], Is.EqualTo(TargetIntegrity.Dead));
        });
        await pair.CleanReturnAsync();
    }
}
