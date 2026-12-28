#nullable enable
using Content.Server._SCM.Mibosi;
using Content.Shared._Mono.PersonalShield;
using Content.Shared._SCM.Mibosi;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Corvax.TTS;
using Content.Shared.Humanoid;
using Content.Shared.Inventory;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class MibosiSuitTest
{
    [Test]
    public async Task OniSuitLifecycle()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        EntityUid oni = default, chest = default, mask = default;
        await server.WaitAssertion(() =>
        {
            var inv = server.System<InventorySystem>();
            var human = em.SpawnEntity("MobHuman", map.GridCoords);
            oni = em.SpawnEntity("MobOni", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, oni);
            chest = em.SpawnEntity("ClothingOuterHardsuitMibosi", map.GridCoords);
            mask = em.SpawnEntity("ClothingMaskMibosi", map.GridCoords);
            Assert.That(inv.TryEquip(human, mask, "mask", silent: true), Is.False);
            Assert.That(inv.TryEquip(human, chest, "outerClothing", silent: true, force: true), Is.False);
            Assert.That(inv.TryEquip(oni, chest, "outerClothing", force: true));
            Assert.That(inv.TryEquip(oni, mask, "mask", force: true));
            Assert.That(em.HasComponent<MibosiWearerComponent>(oni), Is.False);
            em.EventBus.RaiseLocalEvent(chest, new ToggleClothingEvent { Performer = oni });
            Assert.That(inv.TryGetSlotEntity(oni, "head", out _));
            Assert.That(inv.TryGetSlotEntity(oni, "shoes", out var shoes));
            Assert.That(inv.TryGetSlotEntity(oni, "back", out _), Is.False);
            Assert.That(em.HasComponent<MibosiWearerComponent>(oni));
            Assert.That(em.GetComponent<MibosiSuitComponent>(chest).ActionUid, Is.Not.Null);
            var voice = new TransformSpeakerVoiceEvent(oni, "original");
            em.EventBus.RaiseLocalEvent(oni, voice);
            Assert.That(voice.VoiceId, Is.EqualTo("Demon"));

            var tank = em.SpawnEntity("OxygenTankFilled", map.GridCoords);
            Assert.That(inv.TryEquip(oni, tank, "suitstorage", force: true));
            var fuel = server.System<ItemSlotsSystem>().GetItemOrNull(chest, "jetpack-fuel");
            Assert.That(fuel, Is.Not.Null.And.Not.EqualTo(tank));
            Assert.That(server.System<SharedGasTankSystem>().ConnectToInternals((tank, em.GetComponent<GasTankComponent>(tank)), oni));
            var pack = em.GetComponent<JetpackComponent>(chest);
            var jets = server.System<SharedJetpackSystem>();
            jets.SetEnabled(chest, pack, true, oni);
            Assert.That(pack.JetpackUser, Is.EqualTo(oni));
            jets.SetEnabled(chest, pack, false, oni);
            var toggle = server.System<ItemToggleSystem>();
            Assert.That(toggle.TryActivate(shoes!.Value, oni));
            Assert.That(toggle.TryDeactivate(shoes.Value, oni));

            em.EventBus.RaiseLocalEvent(chest, new MibosiRageEvent { Performer = oni });
            var first = em.GetComponent<MibosiRageComponent>(oni);
            var repeated = new MibosiRageEvent { Performer = oni };
            em.EventBus.RaiseLocalEvent(chest, repeated);
            Assert.That(repeated.Handled, Is.False);
            Assert.That(em.GetComponent<MibosiRageComponent>(oni), Is.SameAs(first));
        });
        await pair.RunTicksSync(45);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<PersonalShieldComponent>(chest).IsUp);
            Assert.That(em.GetComponent<MibosiRageComponent>(oni).Breathing, Is.Not.Null);
        });
        await client.WaitAssertion(() =>
        {
            var wearer = client.EntMan.GetEntity(em.GetNetEntity(oni));
            var sprite = client.EntMan.GetComponent<SpriteComponent>(wearer);
            Assert.That(sprite["mibosi-eyes"].Visible);
            Assert.That(sprite["mibosi-mane"].RsiState.Name, Is.EqualTo("mane-rage"));
            Assert.That(client.EntMan.GetComponent<HumanoidAppearanceComponent>(wearer)
                .HiddenLayers.ContainsKey(HumanoidVisualLayers.Hair));
        });
        await server.WaitAssertion(() =>
        {
            var inv = server.System<InventorySystem>();
            Assert.That(inv.TryUnequip(oni, "mask", force: true));
            Assert.That(em.HasComponent<MibosiRageComponent>(oni), Is.False);
            Assert.That(em.HasComponent<MibosiWearerComponent>(oni), Is.False);
            Assert.That(em.GetComponent<PersonalShieldComponent>(chest).IsUp);
            Assert.That(inv.TryEquip(oni, mask, "mask", force: true));
            server.System<MobStateSystem>().ChangeMobState(oni, MobState.Dead);
            Assert.That(em.HasComponent<MibosiDyingComponent>(oni));
        });
        await pair.RunTicksSync(45);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.HasComponent<MibosiDyingComponent>(oni), Is.False);
            Assert.That(em.EntityExists(oni));
            server.PlayerMan.SetAttachedEntity(pair.Player!, null);
        });
        await pair.CleanReturnAsync();
    }
}
