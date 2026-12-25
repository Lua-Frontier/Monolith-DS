/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using Content.Server.Wagging;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class HardsuitTailTest
{
    [TestCase("Ariral", "ClothingOuterHardsuitSyndie", "AriralTailAnimated-tail_wagging", "AriralTail-tail")]
    [TestCase("Ariral", "ClothingOuterHardsuitEngineering", "AriralTailAnimated-tail_wagging", "AriralTail-tail")]
    [TestCase("Reptilian", "ClothingOuterHardsuitSyndie", "LizardTailSmoothAnimated-tail_smooth_wagging_primary", "LizardTailSmooth-tail_smooth_primary")]
    public async Task HelmetKeepsWaggingTail(string species, string suitId, string animated, string resting)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        EntityUid mob = default;
        EntityUid suit = default;
        await server.WaitAssertion(() =>
        {
            mob = server.EntMan.SpawnEntity($"Mob{species}", map.GridCoords);
            server.System<SharedHumanoidAppearanceSystem>().LoadProfile(mob, HumanoidCharacterProfile.DefaultWithSpecies(species));
            server.PlayerMan.SetAttachedEntity(pair.Player!, mob);
            suit = server.EntMan.SpawnEntity(suitId, map.GridCoords);
            Assert.That(server.System<InventorySystem>().TryEquip(mob, suit, "outerClothing", force: true));
            Assert.That(server.System<WaggingSystem>().TryToggleWagging(mob));
        });
        await pair.RunTicksSync(10);

        EntityUid wearer = default;
        SpriteComponent sprite = default!;
        ISpriteLayer tail = default!;
        await client.WaitAssertion(() =>
        {
            wearer = client.EntMan.GetEntity(server.EntMan.GetNetEntity(mob));
            sprite = client.EntMan.GetComponent<SpriteComponent>(wearer);
            Assert.That(sprite["outerClothing-0"].RsiState.Name, Is.EqualTo("equipped-OUTERCLOTHING"));
            Assert.That(sprite["outerClothing-0-displacement"].RsiState.Name, Is.EqualTo("digitigrade")); // LuaM
            tail = sprite[animated];
            Assert.That(tail.Visible, Is.True);
            Assert.That(client.System<SpriteSystem>().LayerMapTryGet((wearer, sprite), resting, out _, false), Is.False);
        });

        foreach (var helmetOn in new[] { true, false })
        {
            await server.WaitPost(() => server.EntMan.EventBus.RaiseLocalEvent(suit, new ToggleClothingEvent { Performer = mob }));
            await pair.RunTicksSync(10);
            await client.WaitAssertion(() =>
            {
                var appearance = client.EntMan.GetComponent<HumanoidAppearanceComponent>(wearer);
                Assert.That(appearance.HiddenLayers.ContainsKey(HumanoidVisualLayers.Snout), Is.EqualTo(helmetOn));
                Assert.That(sprite[animated], Is.SameAs(tail), "Recreating the layer restarts the wag cycle.");
                Assert.That(tail.Visible, Is.True);
            });
        }

        await server.WaitAssertion(() => Assert.That(server.System<WaggingSystem>().TryToggleWagging(mob)));
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            Assert.That(sprite[resting].Visible, Is.True);
            Assert.That(client.System<SpriteSystem>().LayerMapTryGet((wearer, sprite), animated, out _, false), Is.False);
        });

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }
}
