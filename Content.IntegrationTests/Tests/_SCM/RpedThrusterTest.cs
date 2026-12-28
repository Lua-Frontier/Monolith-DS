using Content.Server._NF.Construction.Components;
using Content.Server.Construction;
using Content.Server.Storage.EntitySystems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Storage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using System.Linq;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class RpedThrusterTest
{
    [TestCase(2, 2f, 1)]
    [TestCase(5, 3f, 3)]
    public async Task ConsoleExchangesRealPartsInOrder(int count, float largeRating, int rearRating)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        EntityUid tool = default, large = default, rear = default, front = default, added = default;
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var x = 0; x < 25; x++)
            for (var y = -2; y <= 2; y++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            EntityUid Spawn(string id, int x, int angle = 0)
            {
                var uid = entities.SpawnEntity(id, new EntityCoordinates(map.Grid, x + 0.5f, 0.5f));
                server.System<SharedTransformSystem>().SetLocalRotation(uid, Angle.FromDegrees(angle));
                return uid;
            }

            var user = Spawn("MobHuman", 0);
            var console = Spawn("ComputerShuttle", 1, 90);
            tool = Spawn("RPED", 0);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(user, tool));
            var exchanger = entities.GetComponent<PartExchangerComponent>(tool);
            exchanger.ExchangeDuration = 0.25f;
            var storage = server.System<StorageSystem>();
            for (var i = 0; i < count; i++)
                Assert.That(storage.Insert(tool, Spawn("AdvancedCapacitorStockPart", 0), out _));

            front = Spawn("Thruster", 3, 90);
            rear = Spawn("RocketThrusterCicads", 5, 270);
            large = Spawn("ThrusterLarge", 8, 270);
            Spawn("SmallThruster", 10, 270);
            Spawn("ThrusterPartsT2", 12, 270);
            var left = Spawn("Thruster", 14, 0);
            var otherLeft = Spawn("Thruster", 16, 0);
            var right = Spawn("Thruster", 18, 180);
            Spawn("Gyroscope", 20);
            Assert.That(server.System<SharedInteractionSystem>().InteractUsing(user, tool, console,
                entities.GetComponent<TransformComponent>(console).Coordinates));
            Assert.That(exchanger.Exchange, Is.Not.Null);
            var queue = exchanger.Exchange!.Engines.ToArray();
            Assert.That(queue.Take(3), Is.EqualTo(new[] { large, rear, front }));
            Assert.That(queue.Skip(3), Is.EquivalentTo(new[] { left, otherLeft, right }));
            Assert.That(queue[4], Is.EqualTo(right));
            added = Spawn("Thruster", 22, 270);
        });

        await pair.RunTicksSync(90);
        await server.WaitAssertion(() =>
        {
            var machines = server.System<ConstructionSystem>();
            float Rating(EntityUid uid) => machines.GetPartsRatings(machines.GetAllParts(uid))["Capacitor"];
            Assert.That(Rating(large), Is.EqualTo(largeRating));
            Assert.That(Rating(rear), Is.EqualTo(rearRating));
            Assert.That(Rating(front), Is.EqualTo(1));
            Assert.That(Rating(added), Is.EqualTo(1));
            Assert.That(entities.GetComponent<PartExchangerComponent>(tool).Exchange, Is.Null);
            var returned = entities.GetComponent<StorageComponent>(tool).Container.ContainedEntities;
            Assert.That(returned.Sum(id => machines.GetMachinePartState(id, out var part) ? part.Quantity() : 0), Is.EqualTo(count));
        });
        await pair.CleanReturnAsync();
    }
}
