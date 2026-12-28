#nullable enable
using System.Collections.Generic; // SCM
using Content.Server.Stack;
using Content.Shared.Stacks;
using Content.Shared.Materials;
using Content.Shared.Materials.OreSilo; // SCM
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Materials
{
    /// <summary>
    /// Materials and stacks have some odd relationships to entities,
    /// so we need some test coverage for them.
    /// </summary>
    [TestFixture]
    [TestOf(typeof(StackSystem))]
    [TestOf(typeof(MaterialPrototype))]
    public sealed class MaterialPrototypeSpawnsStackMaterialTest
    {
        // SCM-start
        [Test]
        public async Task WithdrawFromSiloAndLocalStorage()
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            var entities = server.EntMan;
            var storage = server.System<SharedMaterialStorageSystem>();
            var map = await pair.CreateTestMap();

            await server.WaitAssertion(() =>
            {
                var silo = entities.SpawnEntity(null, map.GridCoords);
                var blocked = entities.SpawnEntity(null, map.GridCoords);
                entities.AddComponent<MaterialStorageComponent>(silo);
                var local = entities.AddComponent<MaterialStorageComponent>(blocked);
                entities.AddComponent<OreSiloComponent>(silo);
                entities.AddComponent<OreSiloClientComponent>(blocked);
                void Toggle(EntityUid uid) => entities.EventBus.RaiseLocalEvent(silo, (object) new ToggleOreSiloClientMessage(entities.GetNetEntity(uid)));

                Assert.That(storage.TryChangeMaterialAmount(blocked, "Steel", 100));
                storage.UpdateMaterialWhitelist(blocked, local);
                Toggle(blocked);
                Assert.That(storage.GetMaterialAmount(silo, "Steel"), Is.Zero);
                Assert.That(storage.GetMaterialAmount(blocked, "Steel", localOnly: true), Is.EqualTo(100));

                var machine = entities.SpawnEntity(null, map.GridCoords);
                entities.AddComponent<MaterialStorageComponent>(machine);
                entities.AddComponent<OreSiloClientComponent>(machine);
                Assert.That(storage.TryChangeMaterialAmount(machine, "Steel", 100));
                Toggle(machine);

                Assert.That(storage.GetMaterialAmount(silo, "Steel"), Is.EqualTo(100));
                Assert.That(storage.TryChangeMaterialAmount(silo, "Steel", 2800));
                Assert.That(storage.TryChangeMaterialAmount(machine, "Steel", 100, localOnly: true));
                Assert.That(storage.TryChangeMaterialAmount(machine, "Steel", -3001), Is.False);
                Assert.That(storage.TryChangeMaterialAmount(machine, "Steel", -3000));
                Assert.That(storage.GetMaterialAmount(silo, "Steel"), Is.Zero);
                Assert.That(storage.GetMaterialAmount(machine, "Steel", localOnly: true), Is.Zero);

                Assert.That(storage.TryChangeMaterialAmount(silo, "Steel", 200));
                Assert.That(storage.TryChangeMaterialAmount(machine, "Steel", 100, localOnly: true));
                Assert.That(storage.TryChangeMaterialAmount(machine, "Glass", 50, localOnly: true));
                var cost = new Dictionary<string, int> { ["Steel"] = -300, ["Glass"] = -50 };
                Assert.That(storage.TryChangeMaterialAmount(machine, cost, localOnly: true), Is.False);
                Assert.That(storage.TryChangeMaterialAmount(machine, cost));
                Assert.That(storage.GetStoredMaterials(machine), Is.Empty);
                Assert.That(storage.GetStoredMaterials(silo), Is.Empty);
            });

            await pair.CleanReturnAsync();
        }
        // SCM-end

        [Test]
        public async Task MaterialPrototypeSpawnsStackMaterial()
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            await server.WaitIdleAsync();

            var mapSystem = server.System<SharedMapSystem>();
            var prototypeManager = server.ResolveDependency<IPrototypeManager>();
            var entityManager = server.ResolveDependency<IEntityManager>();

            var testMap = await pair.CreateTestMap();

            await server.WaitAssertion(() =>
            {
                var allMaterialProtos = prototypeManager.EnumeratePrototypes<MaterialPrototype>();
                var coords = testMap.GridCoords;

                Assert.Multiple(() =>
                {
                    foreach (var proto in allMaterialProtos)
                    {
                        if (proto.StackEntity == null)
                            continue;

                        var spawned = entityManager.SpawnEntity(proto.StackEntity, coords);

                        Assert.That(entityManager.TryGetComponent<StackComponent>(spawned, out var stack),
                            $"{proto.ID} 'stack entity' {proto.StackEntity} does not have the stack component");

                        Assert.That(entityManager.HasComponent<MaterialComponent>(spawned),
                            $"{proto.ID} 'material stack' {proto.StackEntity} does not have the material component");

                        StackPrototype? stackProto = null;
                        Assert.That(stack?.StackTypeId != null && prototypeManager.TryIndex(stack.StackTypeId, out stackProto),
                            $"{proto.ID} material has no stack prototype");

                        if (stackProto != null)
                            Assert.That(proto.StackEntity, Is.EqualTo(stackProto.Spawn));
                    }
                });

                mapSystem.DeleteMap(testMap.MapId);
            });

            await pair.CleanReturnAsync();
        }
    }
}
