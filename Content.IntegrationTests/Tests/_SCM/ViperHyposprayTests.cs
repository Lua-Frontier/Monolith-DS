using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.FixedPoint;
using Content.Shared.Timing;
using Content.Shared.Verbs;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM;

public sealed class ViperHyposprayTests : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task SwappableVialsDoseAndCooldown()
    {
        await AddAtmosphere();
        var spray = await SpawnTarget("HyposprayViperGroup");
        var uid = ToServer(spray);
        var slots = Server.System<ItemSlotsSystem>();
        var delays = Server.System<UseDelaySystem>();
        var verbs = Server.System<SharedVerbSystem>();
        var solutions = Server.System<SharedSolutionContainerSystem>();
        var hypo = Comp<HyposprayComponent>(spray);

        async Task CheckSprite(bool hasVial, string state = null, Color? color = null)
        {
            await RunTicks(6);
            await Client.WaitAssertion(() =>
            {
                var sprite = CEntMan.GetComponent<SpriteComponent>(ToClient(spray));
                Assert.That(sprite["vial"].Visible, Is.EqualTo(hasVial));
                var fill = sprite[SolutionContainerLayers.Fill];
                Assert.That(fill.Visible, Is.EqualTo(state != null));
                if (state == null)
                    return;

                Assert.That(fill.RsiState.Name, Is.EqualTo(state));
                Assert.That(fill.Color, Is.EqualTo(color));
            });
        }

        await Pickup(spray);
        await Server.WaitAssertion(() =>
        {
            Assert.That(hypo.TransferAmount, Is.EqualTo(FixedPoint2.New(20)));
            Assert.That(slots.GetItemOrNull(uid, "vial"), Is.Null);
            Assert.That(slots.TryInsert(uid, "vial", SEntMan.SpawnEntity("Beaker", Position(uid)), SPlayer), Is.False);
            InteractSys.UseInHandInteraction(SPlayer, uid);
            Assert.That(ActiveDoAfters, Is.Empty);
            Assert.That(delays.IsDelayed(uid), Is.False);
        });
        await CheckSprite(false);
        await Drop();

        var standard = ToServer(await PlaceInHands("BaseChemistryEmptyVial"));
        Solution contents = null;
        await Server.WaitAssertion(() =>
        {
            Assert.That(InteractSys.InteractUsing(SPlayer, standard, uid, Position(uid)));
            Assert.That(slots.GetItemOrNull(uid, "vial"), Is.EqualTo(standard));
        });
        await CheckSprite(true);
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(standard, "beaker", out var soln, out contents));
            Assert.That(solutions.TryAddSolution(soln.Value, new Solution("Water", 30)));
        });
        await CheckSprite(true, "fill-10", contents.GetColor(ProtoMan));

        await Pickup(spray);
        await UseInHand();
        Assert.That(ActiveDoAfters.Single().Args.Delay, Is.EqualTo(TimeSpan.FromSeconds(1.5)));
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            Assert.That(contents.Volume, Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(delays.IsDelayed(uid));
            Assert.That(delays.TryGetDelayInfo(uid, out var cooldown));
            Assert.That(cooldown.Length, Is.EqualTo(TimeSpan.FromSeconds(2.5)));
            InteractSys.UseInHandInteraction(SPlayer, uid);
            Assert.That(ActiveDoAfters, Is.Empty);
        });
        await CheckSprite(true, "fill-4", contents.GetColor(ProtoMan));
        await Drop();

        var blue = ToServer(await PlaceInHands("VialBluespace"));
        Solution mixture = null;
        await Server.WaitAssertion(() =>
        {
            Assert.That(solutions.TryGetSolution(blue, "beaker", out var soln, out mixture));
            Assert.That(solutions.TryAddSolution(soln.Value, new Solution("Water", 100)));
            Assert.That(solutions.TryAddSolution(soln.Value, new Solution("Sugar", 50)));
            Assert.That(InteractSys.InteractUsing(SPlayer, blue, uid, Position(uid)));
            Assert.That(slots.GetItemOrNull(uid, "vial"), Is.EqualTo(blue));
            Assert.That(Hands.ActiveHandEntity, Is.EqualTo(standard));
            Assert.That(contents.Volume, Is.EqualTo(FixedPoint2.New(10)));
            Assert.That(delays.IsDelayed(uid));
        });
        await CheckSprite(true, "fill-5", mixture.GetColor(ProtoMan));
        await Drop();
        await Pickup(spray);
        await RunSeconds(2.6f);

        await Server.WaitAssertion(() =>
        {
            Assert.That(delays.IsDelayed(uid), Is.False);
            var doses = verbs.GetLocalVerbs(uid, SPlayer, typeof(AlternativeVerb))
                .Where(v => v.Category == VerbCategory.SetTransferAmount).ToArray();
            Assert.That(doses, Has.Length.EqualTo(5));
            var expected = new[] { 1, 5, 10, 20, 30 };
            for (var i = 0; i < doses.Length; i++)
            {
                doses[i].Act();
                Assert.That(hypo.TransferAmount, Is.EqualTo(FixedPoint2.New(expected[i])));
            }

            var patient = SEntMan.SpawnEntity("MobHuman", ToServer(TargetCoords));
            Assert.That(InteractSys.InteractUsing(SPlayer, uid, patient, Position(patient)));
            Assert.That(ActiveDoAfters.Single().Args.Delay, Is.EqualTo(TimeSpan.FromSeconds(1.5)));
            doses[0].Act();
            Assert.That(ActiveDoAfters, Is.Empty);
            Assert.That(delays.IsDelayed(uid), Is.False);
            doses[4].Act();

            InteractSys.UseInHandInteraction(SPlayer, uid);
            Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
            verbs.GetLocalVerbs(uid, SPlayer, typeof(AlternativeVerb)).Single(v => v.Category == VerbCategory.Eject).Act();
            Assert.That(ActiveDoAfters, Is.Empty);
            Assert.That(mixture.Volume, Is.EqualTo(FixedPoint2.New(150)));
            Assert.That(delays.IsDelayed(uid), Is.False);
            Assert.That(slots.TryInsert(uid, "vial", blue, SPlayer));
        });
        await UseInHand();
        await AwaitDoAfters();
        Assert.That(mixture.Volume, Is.EqualTo(FixedPoint2.New(120)));
        Assert.That(mixture.GetTotalPrototypeQuantity("Sugar"), Is.EqualTo(FixedPoint2.New(40)));
        await CheckSprite(true, "fill-4", mixture.GetColor(ProtoMan));
        await Server.WaitPost(() => verbs.GetLocalVerbs(uid, SPlayer, typeof(AlternativeVerb))
            .Single(v => v.Category == VerbCategory.Eject).Act());
        await CheckSprite(false);
    }
}
