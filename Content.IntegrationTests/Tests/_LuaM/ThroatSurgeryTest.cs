/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using Content.Server.Body.Systems;
using Content.Server._Shitmed.Medical.Surgery;
using Content.Shared._LuaM.ThroatSurgery;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared.Body.Part;
using Content.Shared.CCVar;
using Content.Shared.Corvax.TTS;
using Content.Shared.Hands.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class ThroatSurgeryTest
{
    [Test]
    public async Task CanDamageRepairAndTuneBeforeReattachingTheTongue()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var patient = entities.SpawnEntity("MobHuman", map.GridCoords);
            var surgeon = entities.SpawnEntity("MobHuman", map.GridCoords);
            entities.AddComponent<SanitizedComponent>(surgeon);

            var scalpel = entities.SpawnEntity("Scalpel", map.GridCoords);
            var hemostat = entities.SpawnEntity("Hemostat", map.GridCoords);
            var retractor = entities.SpawnEntity("Retractor", map.GridCoords);
            var cautery = entities.SpawnEntity("Cautery", map.GridCoords);
            var body = entities.System<BodySystem>();
            var surgery = entities.System<SurgerySystem>();
            var hands = entities.System<SharedHandsSystem>();
            var (head, _) = body.GetBodyChildrenOfType(patient, BodyPartType.Head).Single();
            var tongue = body.GetPartOrgans(head).Single(organ => organ.Component.SlotId == "tongue").Id;

            Assert.That(Available("SurgeryOpenThroat"), Is.False);
            Perform("SurgeryRemoveTongue", "SurgeryStepInciseTongue", scalpel);
            Perform("SurgeryRemoveTongue", "SurgeryStepClampTongueBleeders", hemostat);
            Perform("SurgeryRemoveTongue", "SurgeryStepExtractTongue", hemostat);
            Assert.That(body.GetPartOrgans(head).Any(organ => organ.Id == tongue), Is.False);
            Assert.That(Available("SurgeryOpenThroat"), Is.True);

            Perform("SurgeryOpenThroat", "SurgeryStepInciseThroat", scalpel);
            Perform("SurgeryOpenThroat", "SurgeryStepRetractThroat", retractor);
            Assert.That(Available("SurgeryDamageVocalCords"), Is.False);
            Perform("SurgeryOpenThroat", "SurgeryStepClampThroatBleeders", hemostat);

            Assert.That(Available("SurgeryRepairVocalCords"), Is.False);
            Perform("SurgeryDamageVocalCords", "SurgeryStepCutVocalCords", scalpel);
            Assert.That(entities.HasComponent<VocalCordsDamagedComponent>(patient), Is.True);
            Assert.That(Available("SurgeryDamageVocalCords"), Is.False);
            Assert.That(Available("SurgeryRepairVocalCords"), Is.True);
            Perform("SurgeryRepairVocalCords", "SurgeryStepInciseVocalCordsForRepair", scalpel);
            Perform("SurgeryRepairVocalCords", "SurgeryStepReconnectVocalCords", retractor);
            Assert.That(entities.HasComponent<VocalCordsDamagedComponent>(patient), Is.False);

            server.CfgMan.SetCVar(CCVars.TTSEnabled, true);
            Assert.That(Available("SurgeryTuneVocalCords"), Is.True);
            Perform("SurgeryTuneVocalCords", "SurgeryStepInciseVocalCordsForTuning", scalpel);
            var voice = server.ProtoMan.EnumeratePrototypes<TTSVoicePrototype>().First(proto => proto.RoundStart);
            var selection = entities.AddComponent<VocalCordsVoiceSelectedComponent>(head);
            selection.Voice = voice.ID;
            Perform("SurgeryTuneVocalCords", "SurgeryStepFixSurgicalVoice", cautery);
            Assert.That(entities.GetComponent<TTSComponent>(patient).VoicePrototypeId?.Id, Is.EqualTo(voice.ID));

            Assert.That(Available("SurgeryReattachTongue"), Is.False);
            Perform("SurgeryCloseThroat", "SurgeryStepDrawThroatSkinTogether", hemostat);
            Perform("SurgeryCloseThroat", "SurgeryStepSealThroat", cautery);
            Assert.That(Available("SurgeryReattachTongue"), Is.True);
            Perform("SurgeryReattachTongue", "SurgeryStepInciseTongue", scalpel);
            Perform("SurgeryReattachTongue", "SurgeryStepClampTongueBleeders", hemostat);
            Perform("SurgeryReattachTongue", "SurgeryStepInsertTongue", tongue);
            Perform("SurgeryReattachTongue", "SurgeryStepAffixTongue", cautery);
            Assert.That(body.GetPartOrgans(head).Any(organ => organ.Id == tongue), Is.True);
            Assert.That(Available("SurgeryReattachTongue"), Is.False);

            bool Available(EntProtoId id)
            {
                var validation = new SurgeryValidEvent(patient, head);
                entities.EventBus.RaiseLocalEvent(surgery.GetSingleton(id)!.Value, ref validation);
                return !validation.Cancelled;
            }

            void Perform(EntProtoId id, EntProtoId expected, EntityUid tool)
            {
                var operation = surgery.GetSingleton(id)!.Value;
                var next = surgery.GetNextStep(patient, head, operation);
                Assert.That(next, Is.Not.Null, $"{id} has no remaining steps");
                var (procedure, index) = next!.Value;
                Assert.That(procedure.Comp.Steps[index], Is.EqualTo(expected));

                var step = surgery.GetSingleton(expected)!.Value;
                if (!hands.IsHolding(surgeon, tool))
                    Assert.That(hands.TryPickupAnyHand(surgeon, tool), Is.True, $"Could not pick up tool for {expected}");

                Assert.That(surgery.CanPerformStep(surgeon, patient, head, step, false), Is.True, $"{expected} rejected its tool");
                var performed = new SurgeryStepEvent(surgeon, patient, head, hands.EnumerateHeld(surgeon).ToList(), operation);
                entities.EventBus.RaiseLocalEvent(step, ref performed);

                if (hands.IsHolding(surgeon, tool))
                    Assert.That(hands.TryDrop(surgeon, tool), Is.True);
            }
        });

        await pair.CleanReturnAsync();
    }
}
