using System.Linq;
using Content.Server._Shitmed.Medical.Surgery;
using Content.Shared._SCM.Surgery;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Corvax.TTS;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class SCMVocalSurgeryTest
{
    [Test]
    public async Task TongueAndVocalCordsRoundTrip()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var body = server.System<SharedBodySystem>();
            var surgery = server.System<SurgerySystem>();
            var patient = em.SpawnEntity("MobHuman", map.GridCoords);
            var surgeon = em.SpawnEntity("MobHuman", map.GridCoords);
            var head = body.GetBodyChildrenOfType(patient, BodyPartType.Head).Single().Id;
            var tongue = body.GetPartOrgans(head).Single(o => em.HasComponent<SCMTongueComponent>(o.Id)).Id;
            var tts = em.GetComponent<TTSComponent>(patient);
            var original = tts.VoicePrototypeId;
            var voice = server.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<TTSVoicePrototype>()
                .First(v => v.RoundStart && v.ID != original?.Id).ID;

            bool Available(string id)
            {
                var check = new SurgeryValidEvent(patient, head);
                em.EventBus.RaiseLocalEvent(surgery.GetSingleton(id)!.Value, ref check);
                return !check.Cancelled;
            }

            void Perform(string id, params string[] tools)
            {
                var op = surgery.GetSingleton(id)!.Value;
                foreach (var tool in tools)
                {
                    Assert.That(Available(id), Is.True, id);
                    var next = surgery.GetNextStep(patient, head, op)!.Value;
                    var step = surgery.GetSingleton(next.Surgery.Comp.Steps[next.Step])!.Value;
                    var item = tool == "Tongue" ? tongue : em.SpawnEntity(tool, map.GridCoords);
                    var ev = new SurgeryStepEvent(surgeon, patient, head, [item], op);
                    em.EventBus.RaiseLocalEvent(step, ref ev);
                }
            }

            Assert.That(Available("SCMOpenThroat"), Is.False);
            Perform("SCMRemoveTongue", "Scalpel", "Hemostat", "Hemostat");
            Perform("SCMOpenThroat", "Scalpel", "Retractor", "Hemostat");
            var cords = em.GetComponent<SCMVocalCordsComponent>(head);
            Assert.That(Available("SCMRepairCords"), Is.False);
            Perform("SCMDamageCords", "Scalpel");
            Assert.That(cords.Damaged, Is.True);
            Assert.That(Available("SCMDamageCords"), Is.False);
            Perform("SCMRepairCords", "Scalpel", "Retractor");
            Assert.That(cords.Damaged, Is.False);
            Perform("SCMTuneCords", "Scalpel", "Retractor");
            cords.Voice = voice;
            Assert.That(tts.VoicePrototypeId, Is.EqualTo(original));
            Perform("SCMTuneCords", "Cautery");
            Assert.That(tts.VoicePrototypeId?.Id, Is.EqualTo(voice));
            Perform("SCMCloseThroat", "Hemostat", "Cautery");
            Perform("SCMAttachTongue", "Scalpel", "Hemostat", "Tongue", "Cautery");
            Assert.That(body.GetPartOrgans(head).Any(o => o.Id == tongue), Is.True);
            Assert.That(Available("SCMRemoveTongue"), Is.True);
            Assert.That(Available("SCMAttachTongue"), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
