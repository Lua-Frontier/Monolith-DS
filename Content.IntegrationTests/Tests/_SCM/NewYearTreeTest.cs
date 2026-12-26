using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Holiday.Christmas;
using Content.Server.Storage.Components;
using Content.Shared.Storage;
using Content.Shared.Stacks;
using Content.Shared.Storage.Components;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.Containers;
using Content.Shared.Construction.Components;
using Content.Shared.Damage.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Item;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM;

public sealed class NewYearTreeTest : InteractionTest
{
    // SCM-start
    [Test]
    public async Task FireworksLifecycle()
    {
        await SpawnTarget("SCMNewYearFireworks");
        var box = STarget!.Value;
        var fireworks = SEntMan.GetComponent<Content.Server._SCM.NewYear.SCMFireworksComponent>(box);
        await InteractUsing("Wrench");
        await DeleteHeldEntity();
        Assert.That(fireworks.Started, Is.False);
        await Interact();
        Assert.That(fireworks.Salvo, Is.Not.Null);
        var salvo = fireworks.Salvo!.Value;
        var timer = SEntMan.GetComponent<Robust.Shared.Spawners.TimedDespawnComponent>(salvo);
        Assert.That(timer.Lifetime, Is.InRange(295f, 300f));
        await InteractUsing("Screwdriver");
        Assert.That(SEntMan.EntityExists(box));
        await Server.WaitPost(() => timer.Lifetime = 0);
        await RunTicks(5);
        Assert.That(SEntMan.EntityExists(salvo), Is.False);
        await DeleteHeldEntity();
        await Interact();
        Assert.That(fireworks.Salvo, Is.EqualTo(salvo));
        await InteractUsing("Screwdriver");
        Assert.That(SEntMan.EntityExists(box), Is.False);
    }
    // SCM-end

    [Test]
    public async Task MediumTreeRequiresBothHands()
    {
        await SpawnTarget("SCMNewYearTreeMedium");
        AssertComp<LimitedItemGiverComponent>(false);
        Assert.That(Comp<TransformComponent>().Anchored, Is.False);
        await InteractUsing("Wrench");
        Assert.That(Comp<TransformComponent>().Anchored);
        await Interact();
        await DeleteHeldEntity();

        // InteractionTest starts with one hand. A loose tree should not give a gift.
        await Interact();
        Assert.That(Hands.ActiveHandEntity, Is.Null);
        await Server.WaitPost(() =>
        {
            HandSys.AddHand(SPlayer, "second", HandLocation.Left);
            SEntMan.EnsureComponent<MovementSpeedModifierComponent>(SPlayer);
        });
        await RunTicks(5);
        var speed = Comp<MovementSpeedModifierComponent>(Player);
        var walk = speed.CurrentWalkSpeed;
        var sprint = speed.CurrentSprintSpeed;
        await Interact();
        Assert.That(Hands.ActiveHandEntity, Is.EqualTo(STarget));
        Assert.That(Hands.CountFreeHands(), Is.Zero);
        Assert.That(speed.CurrentWalkSpeed, Is.EqualTo(walk * 0.7f).Within(0.001));
        Assert.That(speed.CurrentSprintSpeed, Is.EqualTo(sprint * 0.7f).Within(0.001));

        await Drop();
        Assert.That(Hands.CountFreeHands(), Is.EqualTo(2));
        Assert.That(speed.CurrentWalkSpeed, Is.EqualTo(walk).Within(0.001));
        Assert.That(speed.CurrentSprintSpeed, Is.EqualTo(sprint).Within(0.001));
    }

    [Test]
    public async Task SmallTreeFitsOneHand()
    {
        await SpawnTarget("SCMNewYearTreeSmall");
        Assert.That(Comp<TransformComponent>().Anchored, Is.False);
        await InteractUsing("Wrench");
        Assert.That(Comp<TransformComponent>().Anchored);
        await Interact();
        await Pickup();
        await Drop();
    }

    [Test]
    public async Task LargeTreeCanOnlyBePulled()
    {
        await SpawnTarget("SCMNewYearTreeLarge");
        AssertComp<ItemComponent>(false);
        AssertComp<LimitedItemGiverComponent>(false);
        await InteractUsing("Wrench");
        await DeleteHeldEntity();
        await Server.WaitAssertion(() =>
            Assert.That(Server.System<PullingSystem>().TryStartPull(SPlayer, STarget!.Value)));
    }

    [TestCase("SCMNewYearTreeSmallSnow", false)]
    [TestCase("SCMNewYearTreeMediumSnow", false)]
    [TestCase("SCMNewYearTreeLargeSnow", false)]
    [TestCase("SCMNewYearTreeMediumSnowGifts", true)]
    [TestCase("SCMNewYearTreeLargeSnowGifts", true)]
    public async Task SnowTreeIsFixed(string prototype, bool givesGift)
    {
        await SpawnTarget(prototype);
        AssertComp<LimitedItemGiverComponent>(givesGift);
        AssertComp<GodmodeComponent>();
        AssertComp<ItemComponent>(false);
        AssertComp<AnchorableComponent>(false);
        AssertComp<PullableComponent>(false);
        await InteractUsing("Wrench");
        Assert.That(Comp<TransformComponent>().Anchored);
        if (!givesGift)
            return;

        await DeleteHeldEntity();
        await Interact();
        Assert.That(Hands.ActiveHandEntity, Is.Not.Null);
        var gift = SEntMan.GetComponent<MetaDataComponent>(Hands.ActiveHandEntity!.Value).EntityPrototype!.ID;
        Assert.That(gift, Is.AnyOf("SCMNewYearGiftFrost", "SCMNewYearGiftHolly", "SCMNewYearGiftToys", "SCMNewYearGiftSweets"));
        await DeleteHeldEntity();
        await Interact();
        Assert.That(Hands.ActiveHandEntity, Is.Null);
    }

    [TestCase("SCMNewYearTreeCrate", 2)]
    [TestCase("SCMNewYearPartyCrate", 12)]
    public async Task CargoIncludesCookieAssortment(string crate, int count)
    {
        await SpawnTarget(crate);
        var contents = Comp<EntityStorageComponent>().Contents.ContainedEntities;
        Assert.That(contents.Count, Is.EqualTo(count));
        string Id(EntityUid uid) => SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID;

        if (crate == "SCMNewYearTreeCrate")
            Assert.That(contents.Select(Id), Does.Contain("SCMNewYearTreeMedium"));

        if (crate == "SCMNewYearPartyCrate")
        {
            foreach (var id in new[] { "SCMNewYearGarlandRoll20", "SCMNewYearTinselRoll20" })
            {
                var roll = contents.Single(uid => Id(uid) == id);
                Assert.That(SEntMan.GetComponent<StackComponent>(roll).Count, Is.EqualTo(20));
            }
        }

        var box = contents.Single(uid => Id(uid) == "SCMNewYearCookieBox");
        var cookies = SEntMan.GetComponent<StorageComponent>(box).Container.ContainedEntities;
        var expected = new[] { "Tree", "Man", "Star", "Snow", "Heart" }
            .SelectMany(shape => Enumerable.Repeat("SCMNewYearCookie" + shape, 3));
        Assert.That(cookies.Select(Id), Is.EquivalentTo(expected));
    }

    [TestCase("SCMNewYearGarlandRainbow", "SCMNewYearGarlandRoll")]
    [TestCase("SCMNewYearTinselGold", "SCMNewYearTinselRoll")]
    public async Task BuildNewYearDecoration(string decoration, string material)
    {
        await StartConstruction(decoration);
        await InteractUsing(material, 2);
        AssertPrototype(decoration);
        Assert.That(Comp<TransformComponent>().Anchored);
        Assert.That(SEntMan.GetComponent<StackComponent>(Hands.ActiveHandEntity!.Value).Count, Is.EqualTo(1));
        await DeleteHeldEntity();
        await Server.WaitPost(() => SConstruction.SetPathfindingTarget(STarget!.Value, "start"));
        await RunTicks(5);
        await InteractUsing("Wrench");
        AssertDeleted();
        await AssertEntityLookup((material, 1));
    }

    [Test]
    public async Task CookieBoxTracksEachShape()
    {
        await SpawnTarget("SCMNewYearCookieBox");
        var box = STarget!.Value;
        await Server.WaitAssertion(() =>
        {
            var appearance = Server.System<SharedAppearanceSystem>();
            var storage = Server.System<SharedStorageSystem>();
            var containers = Server.System<SharedContainerSystem>();
            var tin = Comp<StorageComponent>().Container;
            var cookies = tin.ContainedEntities.ToArray();
            Assert.That(cookies, Has.Length.EqualTo(15));

            void CheckLayers(int count)
            {
                Assert.That(appearance.TryGetData<ShowLayerData>(box, StorageMapVisuals.LayerChanged, out var data));
                Assert.That(data!.QueuedEntities, Has.Count.EqualTo(count));
            }

            CheckLayers(15);
            var count = 15;
            foreach (var cookie in cookies)
            {
                Assert.That(containers.Remove(cookie, tin));
                CheckLayers(--count);
            }

            var tree = cookies.First(uid => SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID == "SCMNewYearCookieTree");
            Assert.That(storage.Insert(box, tree, out _));
            Assert.That(appearance.TryGetData<ShowLayerData>(box, StorageMapVisuals.LayerChanged, out var remaining));
            Assert.That(remaining!.QueuedEntities, Is.EquivalentTo(new[] { "tree1" }));
        });
    }
}
