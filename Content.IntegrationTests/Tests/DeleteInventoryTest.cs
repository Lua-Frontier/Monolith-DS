// SCM-start
using Content.Shared._SCM.Clothing.ModsuitModules;
using Content.Shared._SCM.Movement;
using Content.Shared.Clothing;
using Content.Shared.Movement.Components;
// SCM-end
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Inventory;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests
{
    [TestFixture]
    public sealed class DeleteInventoryTest
    {
        // SCM-start
        [TestCase(true)]
        [TestCase(false)]
        public async Task ModsuitUnequipAfterPartsRemoved(bool switchedPack)
        {
            await using var pair = await PoolManager.GetServerClient();
            var map = await pair.CreateTestMap();
            var entities = pair.Server.EntMan;
            await pair.Server.WaitAssertion(() =>
            {
                var wearer = entities.SpawnEntity(null, map.GridCoords);
                var core = entities.SpawnEntity(null, map.GridCoords);
                var clothing = entities.AddComponent<ClothingComponent>(core);
                var suit = entities.AddComponent<ModsuitControllerComponent>(core);
                suit.ActiveWearer = wearer;
                suit.Speed = 1.25f;
                suit.ShieldSpeed = 0.8f;
                suit.Gloves = entities.SpawnEntity(null, map.GridCoords);
                suit.Weapon = entities.SpawnEntity(null, map.GridCoords);
                entities.DeleteEntity(suit.Gloves.Value);
                entities.DeleteEntity(suit.Weapon.Value);

                entities.AddComponent<JetpackComponent>(core).JetpackUser = wearer;
                var selected = switchedPack ? entities.SpawnEntity(null, map.GridCoords) : core;
                if (switchedPack)
                    entities.AddComponent<JetpackComponent>(selected).JetpackUser = wearer;
                entities.AddComponent<ArmedJetpackComponent>(wearer).Jetpack = selected;

                var unequip = new ClothingGotUnequippedEvent(wearer, clothing);
                entities.EventBus.RaiseLocalEvent(core, ref unequip);
                Assert.That(suit.ActiveWearer, Is.Null);
                Assert.That(suit.Gloves, Is.Null);
                Assert.That(suit.Weapon, Is.Null);
                Assert.That(suit.Speed, Is.EqualTo(1f));
                Assert.That(suit.ShieldSpeed, Is.EqualTo(1f));
                Assert.That(entities.HasComponent<JetpackComponent>(core), Is.False);
                Assert.That(entities.HasComponent<ArmedJetpackComponent>(wearer), Is.EqualTo(switchedPack));
                if (switchedPack)
                {
                    Assert.That(entities.GetComponent<ArmedJetpackComponent>(wearer).Jetpack, Is.EqualTo(selected));
                    Assert.That(entities.GetComponent<JetpackComponent>(selected).JetpackUser, Is.EqualTo(wearer));
                }
            });
            await pair.CleanReturnAsync();
        }
        // SCM-end

        // Test that when deleting an entity with an InventoryComponent,
        // any equipped items also get deleted.
        [Test]
        public async Task Test()
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            var testMap = await pair.CreateTestMap();
            var entMgr = server.ResolveDependency<IEntityManager>();
            var sysManager = server.ResolveDependency<IEntitySystemManager>();
            var coordinates = testMap.GridCoords;

            await server.WaitAssertion(() =>
            {
                // Spawn everything.
                var invSystem = sysManager.GetEntitySystem<InventorySystem>();

                var container = entMgr.SpawnEntity(null, coordinates);
                entMgr.EnsureComponent<InventoryComponent>(container);
                entMgr.EnsureComponent<ContainerManagerComponent>(container);

                var child = entMgr.SpawnEntity(null, coordinates);
                var item = entMgr.EnsureComponent<ClothingComponent>(child);

                sysManager.GetEntitySystem<ClothingSystem>().SetSlots(child, SlotFlags.HEAD, item);

                // Equip item.
                Assert.That(invSystem.TryEquip(container, child, "head"), Is.True);

                // Delete parent.
                entMgr.DeleteEntity(container);

                // Assert that child item was also deleted.
                Assert.That(item.Deleted, Is.True);
            });
            await pair.CleanReturnAsync();
        }
    }
}
