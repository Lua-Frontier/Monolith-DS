using System.Collections.Generic;
using System.Linq;
using Content.Server.Lathe; // SCM
using Content.Server.Power.Components; // SCM
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Prototypes;
using Content.Shared.Research.Prototypes;
using Content.Shared.UserInterface; // SCM
using Content.Shared.Whitelist;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Lathe;

[TestFixture]
public sealed class LatheTest
{
    // SCM-start
    [Test]
    public async Task RejectedMaterialDebitKeepsQueuedRecipeAndStock()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var machines = server.System<LatheSystem>();
        var materials = server.System<SharedMaterialStorageSystem>();
        var ui = server.System<SharedUserInterfaceSystem>();

        await server.WaitAssertion(() =>
        {
            var uid = server.EntMan.SpawnEntity("Autolathe", map.GridCoords);
            server.EntMan.RemoveComponent<ApcPowerReceiverComponent>(uid);
            var lathe = server.EntMan.GetComponent<LatheComponent>(uid);
            const string recipeId = "Wirecutter";
            var recipe = server.ProtoMan.Index<LatheRecipePrototype>(recipeId);
            foreach (var (material, cost) in recipe.Materials)
                Assert.That(materials.TrySetMaterialAmount(uid, material, cost), Is.True);

            Assert.That(machines.TryAddToQueue(uid, recipe, int.MaxValue), Is.False);
            Assert.That(machines.TryAddToQueue(uid, recipe, 1), Is.True);

            // The stock is still there, but the storage now rejects one ingredient.
            var whitelist = server.EntMan.GetComponent<MaterialStorageComponent>(uid).MaterialWhiteList!;
            Assert.That(whitelist.Remove("Plastic"), Is.True);
            Assert.That(machines.TryStartProducing(uid), Is.False);
            Assert.That(lathe.CurrentRecipe, Is.Null);
            Assert.That(lathe.Queue.Single().ItemsPrinted, Is.Zero);
            foreach (var (material, cost) in recipe.Materials)
                Assert.That(materials.GetMaterialAmount(uid, material), Is.EqualTo(cost));

            materials.UpdateMaterialWhitelist(uid);
            Assert.That(machines.TryStartProducing(uid), Is.True);
            Assert.That(lathe.CurrentRecipe, Is.SameAs(recipe));
            Assert.That(lathe.Queue, Is.Empty);
            foreach (var material in recipe.Materials.Keys)
                Assert.That(materials.GetMaterialAmount(uid, material), Is.Zero);

            Assert.That(ui.TryGetUiState<LatheUpdateState>(uid, LatheUiKey.Key, out _), Is.False);
            server.EntMan.EventBus.RaiseLocalEvent(uid, new BeforeActivatableUIOpenEvent(uid));
            Assert.That(ui.TryGetUiState<LatheUpdateState>(uid, LatheUiKey.Key, out var state), Is.True);
            Assert.That(state!.CurrentlyProducing, Is.SameAs(recipe));
        });

        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task TestLatheRecipeIngredientsFitLathe()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var mapData = await pair.CreateTestMap();

        var entMan = server.EntMan;
        var protoMan = server.ProtoMan;
        var compFactory = server.ResolveDependency<IComponentFactory>();
        var materialStorageSystem = server.System<SharedMaterialStorageSystem>();
        var whitelistSystem = server.System<EntityWhitelistSystem>();
        var latheSystem = server.System<SharedLatheSystem>();

        await server.WaitAssertion(() =>
        {
            // Find all the lathes
            var latheProtos = protoMan.EnumeratePrototypes<EntityPrototype>()
                .Where(p => !p.Abstract)
                .Where(p => !pair.IsTestPrototype(p))
                .Where(p => p.HasComponent<LatheComponent>());

            // Find every EntityPrototype that can be inserted into a MaterialStorage
            var materialEntityProtos = protoMan.EnumeratePrototypes<EntityPrototype>()
                .Where(p => !p.Abstract)
                .Where(p => !pair.IsTestPrototype(p))
                .Where(p => p.HasComponent<PhysicalCompositionComponent>());

            // Spawn all of the above material EntityPrototypes - we need actual entities to do whitelist checks
            var materialEntities = new List<EntityUid>(materialEntityProtos.Count());
            foreach (var materialEntityProto in materialEntityProtos)
            {
                materialEntities.Add(entMan.SpawnEntity(materialEntityProto.ID, mapData.GridCoords));
            }

            Assert.Multiple(() =>
            {
                // Check each lathe individually
                foreach (var latheProto in latheProtos)
                {
                    if (!latheProto.TryComp<LatheComponent>(out var latheComp, compFactory))
                        continue;

                    if (!latheProto.TryComp<MaterialStorageComponent>(out var storageComp, compFactory))
                        continue;

                    // Test which material-containing entities are accepted by this lathe
                    var acceptedMaterials = new HashSet<ProtoId<MaterialPrototype>>();
                    foreach (var materialEntity in materialEntities)
                    {
                        Assert.That(entMan.TryGetComponent<PhysicalCompositionComponent>(materialEntity, out var compositionComponent));
                        if (whitelistSystem.IsWhitelistFail(storageComp.Whitelist, materialEntity))
                            continue;

                        // Mark the lathe as accepting each material in the entity
                        foreach (var (material, _) in compositionComponent.MaterialComposition)
                        {
                            acceptedMaterials.Add(material);
                        }
                    }

                    // Collect all possible recipes assigned to this lathe
                    var recipes = new HashSet<ProtoId<LatheRecipePrototype>>();
                    latheSystem.AddRecipesFromPacks(recipes, latheComp.StaticPacks);
                    latheSystem.AddRecipesFromPacks(recipes, latheComp.DynamicPacks);
                    if (latheProto.TryComp<EmagLatheRecipesComponent>(out var emagRecipesComp, compFactory))
                    {
                        latheSystem.AddRecipesFromPacks(recipes, emagRecipesComp.EmagStaticPacks);
                        latheSystem.AddRecipesFromPacks(recipes, emagRecipesComp.EmagDynamicPacks);
                    }

                    // Check each recipe assigned to this lathe
                    foreach (var recipeId in recipes)
                    {
                        Assert.That(protoMan.TryIndex(recipeId, out var recipeProto));

                        // Track the total material volume of the recipe
                        var totalQuantity = 0;
                        // Check each material called for by the recipe
                        foreach (var (materialId, quantity) in recipeProto.Materials)
                        {
                            Assert.That(protoMan.TryIndex(materialId, out var materialProto));
                            // Make sure the material is accepted by the lathe
                            Assert.That(acceptedMaterials, Does.Contain(materialId), $"Lathe {latheProto.ID} has recipe {recipeId} but does not accept any materials containing {materialId}");
                            totalQuantity += quantity;
                        }
                        // Make sure the recipe doesn't call for more material than the lathe can hold
                        if (storageComp.StorageLimit != null)
                            Assert.That(totalQuantity, Is.LessThanOrEqualTo(storageComp.StorageLimit), $"Lathe {latheProto.ID} has recipe {recipeId} which calls for {totalQuantity} units of materials but can only hold {storageComp.StorageLimit}");
                    }
                }
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AllLatheRecipesValidTest()
    {
        await using var pair = await PoolManager.GetServerClient();

        var server = pair.Server;
        var proto = server.ProtoMan;

        Assert.Multiple(() =>
        {
            foreach (var recipe in proto.EnumeratePrototypes<LatheRecipePrototype>())
            {
                if (recipe.Result == null && recipe.MaterialResult.Count == 0)
                    Assert.That(recipe.ResultReagents, Is.Not.Null, $"Recipe '{recipe.ID}' has no result or result reagents or result materials.");
            }
        });

        await pair.CleanReturnAsync();
    }
}
