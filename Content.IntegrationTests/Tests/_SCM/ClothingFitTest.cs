using Content.Client.Clothing; // SCM
using Content.Client.Humanoid;
using Content.Server.Electrocution; // SCM
using Content.Server.Light.EntitySystems; // SCM
using Content.Shared.Clothing;
using Content.Shared.Clothing.Components; // SCM
using Content.Shared.Clothing.EntitySystems; // SCM
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory; // SCM
using Content.Shared.Light.Components; // SCM
using Content.Shared.Preferences;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ClothingFitTest
{
    [Test]
    public async Task FittedSpritesFollowTheWearerOnSharedInventories()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var em = client.EntMan;
            var items = new[]
            {
                ("ClothingBalaclavaSkiMaskBlack", "balaclava", "equipped-BALACLAVA"),
                ("ClothingBalaclavaSkiMaskMouthBlack", "balaclava", "equipped-BALACLAVA"),
                ("ClothingBalaclavaClassicBlack", "balaclava", "equipped-BALACLAVA"),
                ("ClothingBalaclavaClassicMouthBlack", "balaclava", "equipped-BALACLAVA"),
                ("USSPSFClothingUnderwearSocksCaptain", "socks", "equipped-SOCKS"),
                ("ClothingUnderwearBottomPantiesNarrowBlack", "underwearb", "equipped-UNDERWEARB"),
                // SCM-start
                ("ClothingHandsGlovesSCMArmWarmers", "gloves", "equipped-HAND"),
                ("ClothingHandsGlovesSCMTacticalArmWarmers", "gloves", "equipped-HAND"),
                ("ClothingNeckMantle22TBSGreenish", "neck", "equipped-NECK"),
                ("ClothingNeckMantle22TBSGreenishCut", "neck", "equipped-NECK"),
                ("ClothingHeadHardsuitM102", "outerClothing", "equipped-OUTERCLOTHING"),
                ("ClothingHeadHardsuitM102x", "outerClothing", "equipped-OUTERCLOTHING"),
                ("ClothingOuterHardsuitM103", "outerClothing", "equipped-OUTERCLOTHING"),
                ("ClothingHeadHelmetHardsuitM102", "head", "off-equipped-HELMET"),
                ("ClothingHeadHelmetHardsuitM102x", "head", "off-equipped-HELMET"),
                ("ClothingHeadHelmetHardsuitM103", "head", "off-equipped-HELMET"),
                // SCM-end
            };

            foreach (var species in client.ProtoMan.EnumeratePrototypes<SpeciesPrototype>())
            {
                if (!species.RoundStart)
                    continue;

                var doll = em.SpawnEntity(species.DollPrototype, MapCoordinates.Nullspace);
                var profile = HumanoidCharacterProfile.DefaultWithSpecies(species.ID).WithSex(species.Sexes[0]);
                client.System<HumanoidAppearanceSystem>().LoadProfile(doll, profile);
                foreach (var (id, slot, state) in items)
                {
                    var item = em.SpawnEntity(id, MapCoordinates.Nullspace);
                    var rsi = em.GetComponent<SpriteComponent>(item).BaseRSI!;
                    var variant = $"{state}-{species.ID.ToLowerInvariant()}";
                    var expected = rsi.TryGetState(variant, out _) ? variant : state;
                    var ev = new GetEquipmentVisualsEvent(doll, slot);
                    em.EventBus.RaiseLocalEvent(item, ev);
                    // SCM-start
                    var context = $"{species.ID} / {id}";
                    var hasLights = slot is "head" or "outerClothing";
                    Assert.That(ev.Layers, Has.Count.EqualTo(hasLights ? 2 : 1), context);
                    Assert.That(ev.Layers[0].Item2.State, Is.EqualTo(expected), context);
                    if (slot == "head")
                        Assert.That(ev.Layers[0].Item2.RsiPath, Is.EqualTo(rsi.Path.ToString()), context);
                    if (hasLights)
                    {
                        var (key, light) = ev.Layers[1];
                        var glow = slot == "head" ? "optics-HELMET" : "glow-OUTERCLOTHING";
                        Assert.That(key, Is.EqualTo(slot == "head" ? "head-optics" : "outerClothing-glow"), context);
                        Assert.That(light.State, Is.EqualTo(glow + expected[state.Length..]), context);
                        Assert.That(light.Shader, Is.EqualTo("unshaded"), context);
                        Assert.That(rsi.TryGetState(light.State!, out _), Is.True, context);

                        if (slot == "head")
                        {
                            client.System<ClientClothingSystem>().SetEquippedPrefix(item, "on");
                            var lit = new GetEquipmentVisualsEvent(doll, slot);
                            em.EventBus.RaiseLocalEvent(item, lit);
                            Assert.That(lit.Layers, Has.Count.EqualTo(2), context);
                            Assert.That(lit.Layers[0].Item2.State, Is.EqualTo("on-" + expected["off-".Length..]), context);
                            Assert.That(lit.Layers[1].Item1, Is.EqualTo(key), context);
                            Assert.That(lit.Layers[1].Item2.State, Is.EqualTo($"on-{light.State}"), context);
                            Assert.That(lit.Layers[1].Item2.Shader, Is.EqualTo("unshaded"), context);
                        }
                    }
                    // SCM-end
                    em.DeleteEntity(item);
                }
                em.DeleteEntity(doll);
            }
        });
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public async Task HardsuitLightsFollowDisplacementAndUnequip()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        EntityUid mob = default;
        EntityUid suit = default;
        await server.WaitAssertion(() =>
        {
            mob = server.EntMan.SpawnEntity("MobAriral", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, mob);
            suit = server.EntMan.SpawnEntity("ClothingOuterHardsuitM103", map.GridCoords);
            Assert.That(server.System<InventorySystem>().TryEquip(mob, suit, "outerClothing", force: true));
            server.EntMan.EventBus.RaiseLocalEvent(suit, new ToggleClothingEvent { Performer = mob });
        });

        foreach (var (equipped, active) in new[] { (true, false), (true, true), (true, false), (true, true), (false, false) })
        {
            var prefix = active ? "on" : "off";
            await server.WaitAssertion(() =>
            {
                if (!equipped)
                {
                    server.EntMan.EventBus.RaiseLocalEvent(suit, new ToggleClothingEvent { Performer = mob });
                    Assert.That(server.System<InventorySystem>().TryUnequip(mob, "outerClothing", silent: true));
                    return;
                }

                Assert.That(server.System<InventorySystem>().TryGetSlotEntity(mob, "head", out var helmet));
                var light = server.EntMan.GetComponent<HandheldLightComponent>(helmet!.Value);
                if (light.Activated != active)
                    Assert.That(server.System<HandheldLightSystem>().ToggleStatus(mob, (helmet.Value, light)));
                Assert.That(server.EntMan.GetComponent<ClothingComponent>(helmet.Value).EquippedPrefix, Is.EqualTo(prefix));
            });
            await pair.RunTicksSync(1);
            await pair.RunUntilSynced();

            await client.WaitAssertion(() =>
            {
                var wearer = client.EntMan.GetEntity(server.EntMan.GetNetEntity(mob));
                var sprite = client.EntMan.GetComponent<SpriteComponent>(wearer);
                var sprites = client.System<SpriteSystem>();
                if (equipped)
                {
                    Assert.That(client.System<InventorySystem>().TryGetSlotEntity(wearer, "head", out var helmet));
                    var light = client.EntMan.GetComponent<HandheldLightComponent>(helmet!.Value);
                    var clothing = client.EntMan.GetComponent<ClothingComponent>(helmet.Value);
                    Assert.That(light.Activated, Is.EqualTo(active));
                    Assert.That(clothing.EquippedPrefix, Is.EqualTo(prefix));
                    Assert.That(clothing.InSlot, Is.EqualTo("head"));
                    Assert.That(clothing.InSlotFlag?.HasFlag(SlotFlags.HEAD), Is.True);
                    Assert.That(sprite["head-0"].RsiState.Name, Is.EqualTo($"{prefix}-equipped-HELMET"));
                }

                foreach (var (slot, key) in new[] { ("head", "head-optics"), ("outerClothing", "outerClothing-glow") })
                {
                    var mask = key + "-displacement";
                    Assert.That(sprites.LayerMapTryGet((wearer, sprite), key, out _, false), Is.EqualTo(equipped), key);
                    Assert.That(sprites.LayerMapTryGet((wearer, sprite), mask, out _, false), Is.EqualTo(equipped), mask);
                    if (!equipped)
                        continue;

                    var layer = (SpriteComponent.Layer) sprite[key];
                    if (slot == "head")
                        Assert.That(sprite[key].RsiState.Name, Is.EqualTo(active ? "on-optics-HELMET" : "optics-HELMET"));
                    Assert.That(layer.ShaderPrototype?.ToString(), Is.EqualTo("UnshadedDisplacement"), key);
                    Assert.That(sprite[mask].RsiState, Is.EqualTo(sprite[slot + "-0-displacement"].RsiState), mask);
                    Assert.That(((SpriteComponent.Layer) sprite[mask]).CopyToShaderParameters?.LayerKey, Is.EqualTo(key), mask);
                }
            });
        }

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TacticalArmWarmersInsulateLikeCombatGlovesOnlyWhileWorn()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var inventory = server.System<InventorySystem>();
            var electrocution = server.System<ElectrocutionSystem>();

            bool Shock(EntityUid wearer) =>
                electrocution.TryDoElectrocution(wearer, null, 10, TimeSpan.FromSeconds(1), refresh: true);

            void Check(string id, bool insulated)
            {
                var wearer = server.EntMan.SpawnEntity("MobHuman", map.GridCoords);
                var gloves = server.EntMan.SpawnEntity(id, map.GridCoords);
                Assert.That(inventory.TryEquip(wearer, gloves, "gloves", silent: true), Is.True, id);
                Assert.That(Shock(wearer), Is.EqualTo(!insulated), id);
                if (!insulated)
                    return;

                Assert.That(inventory.TryUnequip(wearer, "gloves", silent: true), Is.True, id);
                Assert.That(Shock(wearer), Is.True, id);
            }

            Check("ClothingHandsGlovesSCMArmWarmers", insulated: false);
            Check("ClothingHandsGlovesSCMTacticalArmWarmers", insulated: true);
            Check("ClothingHandsGlovesCombat", insulated: true);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end
}
