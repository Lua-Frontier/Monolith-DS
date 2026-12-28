using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server.Cargo.Components;
using Content.Server.Cargo.Systems;
using Content.Server.Nutrition.Components;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.Cargo.Components; // Frontier
using Content.Shared.Cargo.Prototypes;
using Content.Shared.Prototypes;
using Content.Shared.Stacks;
// SCM-start
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Cargo;
using Content.Shared.Cargo.Events;
using Content.Shared.Charges.Components;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Moq;
using Robust.Shared.Console;
using Robust.Shared.Containers;
using Robust.Shared.Maths;
// SCM-end
using Content.Shared.Whitelist;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests;

[TestFixture]
public sealed class CargoTest
{
    private static readonly HashSet<ProtoId<CargoProductPrototype>> Ignored =
    [
        // This is ignored because it is explicitly intended to be able to sell for more than it costs.
        new("FunCrateGambling")
    ];

    // SCM-start
    [Test]
    public async Task RepairOnlyReplacesDriftingGunOnCompletion()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var user = em.SpawnEntity("MobHuman", map.GridCoords);
            var origin = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var gun = em.SpawnEntity("WeaponLaserTurretApollo", origin);
            var xform = server.System<SharedTransformSystem>();
            server.System<SharedShipRepairSystem>().GenerateRepairData(map.Grid);
            xform.Unanchor(gun);
            xform.SetCoordinates(gun, new EntityCoordinates(map.MapUid, 10, 0));

            void Repair(EntityUid tool) =>
                em.EventBus.RaiseLocalEvent(tool, new AfterInteractEvent(user, tool, null, origin, true));

            Repair(em.SpawnEntity("ShipRepairDeviceEmpty", map.GridCoords));
            Assert.That(em.IsQueuedForDeletion(gun), Is.False);
            var device = em.SpawnEntity("ShipRepairDevice", map.GridCoords);
            Repair(device);
            var action = em.GetComponent<ShipRepairToolComponent>(device).DoAfters.Single();
            server.System<SharedDoAfterSystem>().Cancel(action);
            Assert.That(em.IsQueuedForDeletion(gun), Is.False);
            Assert.That(em.GetComponent<LimitedChargesComponent>(device).Charges, Is.EqualTo(100));

            var instant = em.SpawnEntity("ShipRepairDevice", map.GridCoords);
            em.GetComponent<ShipRepairToolComponent>(instant).RepairTimeMultiplier = 0;
            Repair(instant);
            Assert.That(em.IsQueuedForDeletion(gun), Is.True);
            Assert.That(em.GetComponent<LimitedChargesComponent>(instant).Charges, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PalletSaleRemovesOnlySoldShipEquipmentFromBlueprints()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var xform = server.System<SharedTransformSystem>();
            var repair = server.System<SharedShipRepairSystem>();
            var depot = maps.CreateGridEntity(map.MapId);
            xform.SetWorldPosition(depot, new Vector2(30, 0));
            maps.SetTile(depot, depot.Comp, Vector2i.Zero, map.Tile.Tile);
            maps.SetTile(depot, depot.Comp, Vector2i.Right, map.Tile.Tile);
            maps.SetTile(map.Grid, map.Grid.Comp, Vector2i.Right, map.Tile.Tile);
            maps.SetTile(map.Grid, map.Grid.Comp, Vector2i.Up, map.Tile.Tile);
            var pallet = new EntityCoordinates(depot, 0.5f, 0.5f);
            em.SpawnEntity("CargoPalletSell", pallet);
            var console = em.SpawnEntity("ComputerPalletConsoleNFHighMarket", new EntityCoordinates(depot, 1.5f, 0.5f));
            var first = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var second = new EntityCoordinates(map.Grid, 1.5f, 0.5f);
            var userPos = new EntityCoordinates(map.Grid, 0.5f, 1.5f);
            var user = em.SpawnEntity("MobHuman", userPos);
            var tool = em.SpawnEntity("ShipRepairDevice", userPos);
            em.GetComponent<ShipRepairToolComponent>(tool).RepairTimeMultiplier = 0;
            var charges = em.GetComponent<LimitedChargesComponent>(tool);
            const string gun = "WeaponLaserTurretApollo";
            var sold = em.SpawnEntity(gun, first);
            var destroyed = em.SpawnEntity(gun, second);
            repair.GenerateRepairData(map.Grid);
            var chunk = em.GetComponent<ShipRepairDataComponent>(map.Grid).Chunks[Vector2i.Zero];
            Assert.That(chunk.Entities, Has.Count.EqualTo(2));

            void Sell() => em.EventBus.RaiseLocalEvent(console, (object) new CargoPalletSellMessage
                { Actor = user, UiKey = CargoPalletConsoleUiKey.Sale });

            xform.Unanchor(sold);
            xform.SetCoordinates(sold, pallet);
            Assert.That(xform.AnchorEntity(sold));
            repair.GenerateRepairData(depot);
            var depotChunk = em.GetComponent<ShipRepairDataComponent>(depot).Chunks[Vector2i.Zero];
            var original = em.GetNetEntity(sold);
            Assert.That(depotChunk.Entities.Values.Any(s => s.OriginalEntity == original));
            Sell();
            Assert.That(em.EntityExists(sold), Is.True);
            xform.Unanchor(sold);
            Sell();
            Assert.That(em.EntityExists(sold), Is.False);
            Assert.That(depotChunk.Entities.Values.Any(s => s.OriginalEntity == original), Is.False);
            Assert.That(chunk.Entities.Values.Single().OriginalEntity, Is.EqualTo(em.GetNetEntity(destroyed)));
            em.EventBus.RaiseLocalEvent(tool, new AfterInteractEvent(user, tool, null, first, true));
            Assert.That(charges.Charges, Is.EqualTo(100));

            em.DeleteEntity(destroyed);
            em.EventBus.RaiseLocalEvent(tool, new AfterInteractEvent(user, tool, null, second, true));
            Assert.That(charges.Charges, Is.Zero);
            var restored = em.GetEntity(chunk.Entities.Values.Single().OriginalEntity.Value);
            Assert.That(em.GetComponent<MetaDataComponent>(restored).EntityPrototype?.ID, Is.EqualTo(gun));
            xform.Unanchor(restored);
            var crate = em.SpawnEntity("CrateGenericSteel", pallet);
            var containers = server.System<SharedContainerSystem>();
            Assert.That(containers.Insert(restored, containers.EnsureContainer<Container>(crate, "entity_storage")));
            Sell();
            Assert.That(em.EntityExists(restored), Is.False);
            Assert.That(chunk.Entities, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PalletTileStatsExcludeAdjacentAndContainedAmmo()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            var entities = server.EntMan;
            var containers = server.System<SharedContainerSystem>();
            maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(-4, 2), map.Tile.Tile);
            maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(-3, 2), map.Tile.Tile);
            var center = new EntityCoordinates(map.Grid.Owner, -3.5f, 2.5f);
            var pallet = entities.SpawnEntity("CargoPalletSell", center);
            const string box = "AmmoBox9x19mmBigPractice";
            var full = entities.SpawnEntity(box, center);
            var empty = entities.SpawnEntity(box, center);
            server.System<SharedGunSystem>().SetBallisticUnspawned(
                (empty, entities.GetComponent<BallisticAmmoProviderComponent>(empty)), 0);
            var hidden = entities.SpawnEntity(box, center);
            var container = containers.EnsureContainer<Container>(pallet, "test");
            Assert.That(containers.Insert(hidden, container), Is.True);
            // Its fixture crosses the boundary but its origin belongs to the neighbouring tile.
            entities.SpawnEntity(box, new EntityCoordinates(map.Grid.Owner, -2.95f, 2.5f));

            var shell = new Mock<IConsoleShell>();
            var result = string.Empty;
            shell.Setup(s => s.WriteLine(It.IsAny<string>())).Callback<string>(text => result = text);
            var command = server.ResolveDependency<IConsoleHost>().AvailableCommands["scm_chunkstats"];
            command.Execute(shell.Object, string.Empty, ["tile", entities.GetNetEntity(map.Grid.Owner).ToString(), "-4", "2"]);
            Assert.That(result, Does.Contain("продажа 1").And.Contain($"{box} ×2")
                .And.Contain("пустых 1, с содержимым 1"));
            Assert.That(entities.GetComponent<BallisticAmmoProviderComponent>(full).UnspawnedCount, Is.EqualTo(240));
            Assert.That(container.ContainedEntities, Does.Contain(hidden));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task NoCargoOrderArbitrage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var testMap = await pair.CreateTestMap();

        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var pricing = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<PricingSystem>();

        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                foreach (var proto in protoManager.EnumeratePrototypes<CargoProductPrototype>())
                {
                    if (Ignored.Contains(proto.ID))
                        continue;

                    var ent = entManager.SpawnEntity(proto.Product, testMap.MapCoords);
                    var price = pricing.GetPrice(ent);

                    Assert.That(price, Is.AtMost(proto.Cost), $"Found arbitrage on {proto.ID} cargo product! Cost is {proto.Cost} but sell is {price}!");
                    entManager.DeleteEntity(ent);
                }
            });
        });

        await pair.CleanReturnAsync();
    }
    [Test]
    [Ignore("Not relevant for Monolith, I changed how bounty payouts work and I'm too lazy to make the test work for it.")] // Mono
    public async Task NoCargoBountyArbitrageTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var testMap = await pair.CreateTestMap();

        var entManager = server.ResolveDependency<IEntityManager>();
        var mapSystem = server.System<SharedMapSystem>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var cargo = entManager.System<CargoSystem>();

        var bounties = protoManager.EnumeratePrototypes<CargoBountyPrototype>().ToList();

        await server.WaitAssertion(() =>
        {
            var mapId = testMap.MapId;

            Assert.Multiple(() =>
            {
                foreach (var proto in protoManager.EnumeratePrototypes<CargoProductPrototype>())
                {
                    var ent = entManager.SpawnEntity(proto.Product, new MapCoordinates(Vector2.Zero, mapId));

                    foreach (var bounty in bounties)
                    {
                        if (cargo.IsBountyComplete(ent, bounty))
                            Assert.That(proto.Cost, Is.GreaterThanOrEqualTo(bounty.Reward), $"Found arbitrage on {bounty.ID} cargo bounty! Product {proto.ID} costs {proto.Cost} but fulfills bounty {bounty.ID} with reward {bounty.Reward}!");
                    }

                    entManager.DeleteEntity(ent);
                }
            });

            mapSystem.DeleteMap(mapId);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoStaticPriceAndStackPrice()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var protoManager = server.ProtoMan;
        var compFact = server.ResolveDependency<IComponentFactory>();

        await server.WaitAssertion(() =>
        {
            var protoIds = protoManager.EnumeratePrototypes<EntityPrototype>()
                .Where(p => !p.Abstract)
                .Where(p => !pair.IsTestPrototype(p))
                .Where(p => p.Components.ContainsKey("StaticPrice"))
                .ToList();

            foreach (var proto in protoIds)
            {
                // Sanity check
                Assert.That(proto.TryComp<StaticPriceComponent>(out var staticPriceComp, compFact), Is.True);

                if (proto.TryComp<StackPriceComponent>(out var stackPriceComp, compFact) && stackPriceComp.Price > 0)
                {
                    Assert.That(staticPriceComp.Price, Is.EqualTo(0),
                        $"The prototype {proto} has a StackPriceComponent and StaticPriceComponent whose values are not compatible with each other.");
                }

                if (proto.HasComponent<StackComponent>(compFact))
                {
                    Assert.That(staticPriceComp.Price, Is.EqualTo(0),
                        $"The prototype {proto} has a StackComponent and StaticPriceComponent whose values are not compatible with each other.");
                }
            }
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Tests to see if any items that are valid for cargo bounties can be sliced into items that
    /// are also valid for the same bounty entry.
    /// </summary>
    [Test]
    public async Task NoSliceableBountyArbitrageTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var testMap = await pair.CreateTestMap();

        var entManager = server.ResolveDependency<IEntityManager>();
        var mapSystem = server.System<SharedMapSystem>();
        var mapManager = server.System<SharedMapSystem>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var componentFactory = server.ResolveDependency<IComponentFactory>();
        var whitelist = entManager.System<EntityWhitelistSystem>();
        var cargo = entManager.System<CargoSystem>();
        var sliceableSys = entManager.System<SliceableFoodSystem>();

        var bounties = protoManager.EnumeratePrototypes<CargoBountyPrototype>().ToList();

        await server.WaitAssertion(() =>
        {
            var mapId = testMap.MapId;
            var grid = mapManager.CreateGridEntity(mapId);
            var coord = new EntityCoordinates(grid.Owner, 0, 0);

            var sliceableEntityProtos = protoManager.EnumeratePrototypes<EntityPrototype>()
                .Where(p => !p.Abstract)
                .Where(p => !pair.IsTestPrototype(p))
                .Where(p => p.TryComp<SliceableFoodComponent>(out _, componentFactory))
                .Select(p => p.ID)
                .ToList();

            foreach (var proto in sliceableEntityProtos)
            {
                var ent = entManager.SpawnEntity(proto, coord);
                var sliceable = entManager.GetComponent<SliceableFoodComponent>(ent);

                // Check each bounty
                foreach (var bounty in bounties)
                {
                    // Check each entry in the bounty
                    foreach (var entry in bounty.Entries)
                    {
                        // See if the entity counts as part of this bounty entry
                        if (!cargo.IsValidBountyEntry(ent, entry))
                            continue;

                        // Spawn a slice
                        var slice = entManager.SpawnEntity(sliceable.Slice, coord);

                        // See if the slice also counts for this bounty entry
                        if (!cargo.IsValidBountyEntry(slice, entry))
                        {
                            entManager.DeleteEntity(slice);
                            continue;
                        }

                        entManager.DeleteEntity(slice);

                        // If for some reason it can only make one slice, that's okay, I guess
                        Assert.That(sliceable.TotalCount, Is.EqualTo(1), $"{proto} counts as part of cargo bounty {bounty.ID} and slices into {sliceable.TotalCount} slices which count for the same bounty!");
                    }
                }

                entManager.DeleteEntity(ent);
            }
            mapSystem.DeleteMap(mapId);
        });

        await pair.CleanReturnAsync();
    }

    [TestPrototypes]
    private const string StackProto = @"
- type: entity
  id: A

- type: stack
  id: StackProto
  spawn: A

- type: entity
  id: StackEnt
  components:
  - type: StackPrice
    price: 20
  - type: Stack
    stackType: StackProto
    count: 5
";

    [Test]
    public async Task StackPrice()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entManager = server.ResolveDependency<IEntityManager>();

        await server.WaitAssertion(() =>
        {
            var priceSystem = entManager.System<PricingSystem>();

            var ent = entManager.SpawnEntity("StackEnt", MapCoordinates.Nullspace);
            var price = priceSystem.GetPrice(ent);
            Assert.That(price, Is.EqualTo(100.0));
        });

        await pair.CleanReturnAsync();
    }
}
