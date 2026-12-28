/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using System.Linq;
// SCM-start
using Content.Server._NF.Medical.Components;
using Content.Shared._NF.Medical;
using Content.Shared._NF.Medical.Prototypes;
using Content.Shared.Stacks;
// SCM-end
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Actions;
using Content.Shared.Atmos;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class CritAndLimbTest
{
    private static readonly string[] CritIds = { "ActionCritSuccumb", "ActionCritFakeDeath", "ActionCritLastWords" };

    // SCM-start
    [Test]
    public async Task MedicalBountyRequiresLivingPatientAndPaysOnlyOnce()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var containers = server.System<SharedContainerSystem>();
            var life = server.System<MobStateSystem>();
            var pod = em.SpawnEntity("MachineMedicalBountyRedemption", map.GridCoords);
            var human = em.SpawnEntity("MobHuman", map.GridCoords);
            const string bountyId = "MurderedBlunt";
            em.AddComponent(human, new MedicalBountyComponent
            {
                Bounty = server.ProtoMan.Index<MedicalBountyPrototype>(bountyId),
                BountyInitialized = true,
                MaxBountyValue = 100,
            });
            Assert.That(containers.Insert(human, containers.GetContainer(pod, "body_container")));

            int Cash() => em.EntityQuery<StackComponent>().Where(s => s.StackTypeId.Id == "Credit").Sum(s => s.Count);
            void Redeem() => em.EventBus.RaiseLocalEvent(pod, (object) new RedeemMedicalBountyMessage
                { Actor = human, UiKey = MedicalBountyRedemptionUiKey.Key });

            life.ChangeMobState(human, MobState.Dead);
            var initial = Cash();
            Redeem();
            Assert.That(em.IsQueuedForDeletion(human), Is.False);
            Assert.That(Cash(), Is.EqualTo(initial));

            life.ChangeMobState(human, MobState.Alive);
            Redeem();
            Assert.That(em.IsQueuedForDeletion(human), Is.True);
            Redeem();
            Assert.That(Cash(), Is.EqualTo(initial + 100));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task RepeatedCritReplicatesActionsWithFreshCooldowns()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var actions = server.System<SharedActionsSystem>();
        var damage = server.System<DamageableSystem>();
        EntityUid human = default;
        NetEntity netHuman = default;
        EntityUid[] original = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            var moles = new float[Atmospherics.AdjustedNumberOfGases];
            moles[(int) Gas.Oxygen] = 21.824779f;
            moles[(int) Gas.Nitrogen] = 82.10312f;
            server.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, new GasMixture(moles, Atmospherics.T20C));
            human = entities.SpawnEntity("MobHuman", new EntityCoordinates(map.MapUid, 40, 40));
            netHuman = entities.GetNetEntity(human);
            server.PlayerMan.SetAttachedEntity(pair.Player!, human);
        });
        await pair.RunTicksSync(5);

        void SetDamage(int amount)
        {
            var component = entities.GetComponent<DamageableComponent>(human);
            var spec = new DamageSpecifier();
            foreach (var key in component.Damage.DamageDict.Keys)
                spec.DamageDict[key] = 0;
            spec.DamageDict["Cold"] = amount;
            damage.SetDamage(human, component, spec);
        }

        static void CheckActions(IEntityManager manager, EntityUid owner, bool critical)
        {
            var active = manager.System<SharedActionsSystem>().GetActions(owner)
                .Select(a => (Id: manager.GetComponent<MetaDataComponent>(a.Id).EntityPrototype?.ID, a.Comp))
                .Where(a => a.Id != null && CritIds.Contains(a.Id))
                .ToArray();
            Assert.That(active.Select(a => a.Id), Is.EquivalentTo(critical ? CritIds : Array.Empty<string>()));
            foreach (var (id, action) in active)
            {
                Assert.That(action.AttachedEntity, Is.EqualTo(owner));
                Assert.That(action.Enabled, Is.True);
                if (id == "ActionCritFakeDeath")
                    Assert.That(action.Cooldown, Is.Null);
                else
                    Assert.That(action.Cooldown?.End - action.Cooldown?.Start, Is.EqualTo(TimeSpan.FromSeconds(10)));
            }
        }

        async Task CheckClient(bool critical)
        {
            await pair.RunTicksSync(5);
            await pair.Client.WaitAssertion(() =>
            {
                var client = pair.Client.EntMan;
                CheckActions(client, client.GetEntity(netHuman), critical);
            });
        }

        await server.WaitAssertion(() =>
        {
            var stored = server.System<SharedContainerSystem>().GetContainer(human, ActionsContainerComponent.ContainerId);
            original = stored.ContainedEntities
                .Where(id => entities.GetComponent<MetaDataComponent>(id).EntityPrototype?.ID is { } proto && CritIds.Contains(proto))
                .ToArray();
            Assert.That(original, Has.Length.EqualTo(3));
            foreach (var id in original)
            {
                var action = entities.GetComponent<InstantActionComponent>(id);
                Assert.That(action.AttachedEntity, Is.Null);
                Assert.That(action.Cooldown, Is.Null);
            }
            actions.GrantContainedAction(human, human, original[0]);
            CheckActions(entities, human, false);
        });
        await CheckClient(false);

        for (var cycle = 0; cycle < 2; cycle++)
        {
            await server.WaitAssertion(() =>
            {
                SetDamage(101);
                CheckActions(entities, human, true);
                var granted = entities.GetComponent<MobStateActionsComponent>(human).GrantedActions;
                Assert.That(granted, Is.EquivalentTo(original));
                foreach (var id in granted)
                {
                    var action = entities.GetComponent<InstantActionComponent>(id);
                    if (action.StartDelay)
                        Assert.That(action.Cooldown?.Start, Is.EqualTo(server.Timing.CurTime));
                }
            });
            await CheckClient(true);

            await server.WaitAssertion(() =>
            {
                var fake = original.Single(id => entities.GetComponent<MetaDataComponent>(id).EntityPrototype?.ID == "ActionCritFakeDeath");
                actions.SetCooldown(fake, TimeSpan.FromSeconds(30));
                actions.SetEnabled(fake, false);
                SetDamage(0);
                CheckActions(entities, human, false);
            });
            await CheckClient(false);
        }

        await server.WaitAssertion(() =>
        {
            actions.GrantContainedActions(human, human);
            CheckActions(entities, human, false);
            entities.RemoveComponent<MobStateActionsComponent>(human);
            foreach (var id in original)
                Assert.That(entities.EntityExists(id), Is.False);
            server.PlayerMan.SetAttachedEntity(pair.Player!, null);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CritActionsHandleDeletionAndDeath()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var life = server.System<MobStateSystem>();
        await server.WaitAssertion(() =>
        {
            var human = entities.SpawnAtPosition("MobHuman", map.GridCoords);
            var states = entities.GetComponent<MobStateActionsComponent>(human);
            life.ChangeMobState(human, MobState.Critical);
            var first = states.GrantedActions.ToArray();
            Assert.That(first, Has.Length.EqualTo(3));
            life.ChangeMobState(human, MobState.Alive);
            entities.DeleteEntity(first[1]);
            life.ChangeMobState(human, MobState.Critical);
            var second = states.GrantedActions.ToArray();
            Assert.That(second, Has.Length.EqualTo(3));
            Assert.That(second[0], Is.EqualTo(first[0]));
            Assert.That(second[1], Is.Not.EqualTo(first[1]));
            Assert.That(second[2], Is.EqualTo(first[2]));
            life.ChangeMobState(human, MobState.Alive);
            life.ChangeMobState(human, MobState.Dead);
            foreach (var id in second)
                Assert.That(entities.EntityExists(id), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SynchronizedSelfHealingSpreadsUpdatesWithoutChangingDose()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var body = server.System<SharedBodySystem>();
        var damage = server.System<DamageableSystem>();

        await server.WaitAssertion(() =>
        {
            var parts = Enumerable.Range(0, 52)
                .SelectMany(i => body.GetBodyChildren(entities.SpawnAtPosition("MobHuman",
                    new EntityCoordinates(map.MapUid, i * 2, 0))))
                .ToArray();
            Assert.That(parts.Length, Is.GreaterThan(512));
            void Wound(EntityUid uid) => damage.TryChangeDamage(uid,
                new DamageSpecifier { DamageDict = { ["Blunt"] = 10 } }, ignoreResistances: true, canSever: false);
            float Total(EntityUid uid) => entities.GetComponent<DamageableComponent>(uid).TotalDamage.Float();

            // Compare against a single direct dose with the normal modifiers for each body part.
            var control = entities.SpawnAtPosition("MobHuman", new EntityCoordinates(map.MapUid, -2, 0));
            var expected = body.GetBodyChildren(control).ToDictionary(
                p => (p.Component.PartType, p.Component.Symmetry),
                p =>
                {
                    Wound(p.Id);
                    damage.TryChangeDamage(p.Id, body.GetHealingSpecifier(p.Component),
                        canSever: false, targetPart: body.GetTargetBodyPart(p.Component));
                    Assert.That(Total(p.Id), Is.InRange(0.01f, 9.99f));
                    return Total(p.Id);
                });

            foreach (var (uid, part) in parts)
            {
                Wound(uid);
                part.HealingTimer = part.HealingTime;
            }

            // Advance only this system, so atmosphere and other sources cannot change the dose.
            int Healed() => parts.Count(p => Total(p.Id) == expected[(p.Component.PartType, p.Component.Symmetry)]);
            body.Update(0f);
            Assert.That(Healed(), Is.Zero);
            body.Update(0f);
            Assert.That(Healed(), Is.InRange(1, 512));
            for (var i = 0; i < 20; i++)
                body.Update(0f);
            Assert.That(Healed(), Is.EqualTo(parts.Length));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MultiPartDamageSkipsHandDetachedBySameHit()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var body = server.System<SharedBodySystem>();
        var damage = server.System<DamageableSystem>();
        await server.WaitAssertion(() =>
        {
            var human = entities.SpawnAtPosition("MobHuman", map.GridCoords);
            var parts = body.GetBodyChildren(human).ToArray();
            var arm = body.GetBodyChildrenOfType(human, BodyPartType.Arm, symmetry: BodyPartSymmetry.Left).First().Id;
            var hand = body.GetBodyChildrenOfType(human, BodyPartType.Hand, symmetry: BodyPartSymmetry.Left).First().Id;
            var other = body.GetBodyChildrenOfType(human, BodyPartType.Hand, symmetry: BodyPartSymmetry.Right).First().Id;
            float Total(EntityUid uid) => entities.GetComponent<DamageableComponent>(uid).TotalDamage.Float();
            static DamageSpecifier Blunt(int amount) => new() { DamageDict = { ["Blunt"] = amount } };

            damage.TryChangeDamage(human, Blunt(1), ignoreResistances: true, canSever: false, targetPart: TargetBodyPart.All);
            foreach (var (part, _) in parts)
                Assert.That(Total(part), Is.EqualTo(1f));

            damage.TryChangeDamage(arm, Blunt(175), ignoreResistances: true, canSever: false);
            damage.TryChangeDamage(human, Blunt(1), ignoreResistances: true, canSever: true,
                targetPart: TargetBodyPart.LeftArm | TargetBodyPart.Hands);
            Assert.That(entities.GetComponent<BodyPartComponent>(arm).Body, Is.Null);
            Assert.That(entities.GetComponent<BodyPartComponent>(hand).Body, Is.Null);
            Assert.That(Total(hand), Is.EqualTo(1f));
            Assert.That(Total(other), Is.EqualTo(2f));
        });
        await pair.CleanReturnAsync();
    }
}
