/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server.Temperature.Components;
using Content.Server.Temperature.Systems;
using Content.Shared._LuaM.Weapons;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class HydrakinContactTest
{
    [Test]
    public async Task ContactCoolingRequiresExposedTarget()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.ResolveDependency<IEntityManager>();
            var inventory = server.System<InventorySystem>();
            var temperature = server.System<TemperatureSystem>();
            var coordinates = server.System<SharedMapSystem>().CreateMap(out _);
            var position = new EntityCoordinates(coordinates, 0, 0);
            var user = entities.SpawnEntity("MobHydrakin", position);
            var target = entities.SpawnEntity("MobHuman", position);
            var suit = entities.SpawnEntity("ClothingOuterHardsuitBasic", position);
            var helmet = entities.SpawnEntity("ClothingHeadHelmetHardsuitBasic", position);
            var body = entities.GetComponent<TemperatureComponent>(target);

            float Cooling(bool hug, EntityUid? weapon = null)
            {
                temperature.ForceChangeTemperature(user, 210f);
                temperature.ForceChangeTemperature(target, 310f);
                if (hug)
                {
                    var interaction = new InteractionSuccessEvent(user);
                    entities.EventBus.RaiseLocalEvent(target, ref interaction);
                }
                else
                {
                    var hit = new MeleeUserHitEvent(weapon ?? user, [target]);
                    entities.EventBus.RaiseLocalEvent(user, ref hit);
                }

                return 310f - body.CurrentTemperature;
            }

            var full = Cooling(true);
            Assert.That(full, Is.Positive);
            Assert.That(Cooling(false, suit), Is.Zero);
            Assert.That(inventory.TryEquip(target, suit, "outerClothing", force: true), Is.True);
            Assert.That(Cooling(true), Is.EqualTo(full));
            Assert.That(Cooling(false), Is.EqualTo(full / 2).Within(0.001f));

            var userSuit = entities.SpawnEntity("ClothingOuterHardsuitBasic", position);
            var userHelmet = entities.SpawnEntity("ClothingHeadHelmetHardsuitBasic", position);
            Assert.That(inventory.TryEquip(user, userSuit, "outerClothing", force: true), Is.True);
            Assert.That(inventory.TryEquip(user, userHelmet, "head", force: true), Is.True);
            Assert.That(Cooling(true), Is.EqualTo(full));
            Assert.That(Cooling(false), Is.EqualTo(full / 2).Within(0.001f));

            Assert.That(inventory.TryEquip(target, helmet, "head", force: true), Is.True);
            Assert.That(Cooling(true), Is.Zero);
            Assert.That(Cooling(false), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
