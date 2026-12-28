using System.Collections.Generic;
using System.Numerics;
using Content.Client.Shuttles.Systems; // SCM
using Content.Server._SCM.Shuttles;
using Content.Server.Power.Components;
using Content.Shared._SCM.Shuttles.Events;
using Content.Shared.Power;
using Content.Shared.Power.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.UI.MapObjects; // SCM
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ShuttleDeletionTest
{
    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          parent: MobileEmpGeneratorLua
          id: SCMTestChargedEmpGenerator
          components:
          - type: PowerCharge
            charge: 1
            actionCharge: 0.25
        """;

    // SCM-start
    [Test]
    public async Task NavigatorSkipsDeletedGrid()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var maps = client.System<SharedMapSystem>();
            var shuttles = client.System<ShuttleSystem>();
            var entities = client.EntMan;
            var map = maps.CreateMap(out var mapId);
            var grid = maps.CreateGridEntity(mapId);
            var contact = new GridMapObject { Entity = grid.Owner, Name = "Contact" };
            var net = entities.GetNetEntity(grid.Owner);
            var anchor = new NetCoordinates(net, 5, 7);
            var beacon = new ShuttleBeaconObject(net, anchor, "Beacon");
            var exclusion = new ShuttleExclusionObject(anchor, 10);

            Assert.That(shuttles.GetMapCoordinates(contact).MapId, Is.EqualTo(mapId));
            Assert.That(shuttles.GetMapCoordinates(beacon).Position, Is.EqualTo(new Vector2(5, 7)));
            Assert.That(shuttles.GetMapCoordinates(exclusion).MapId, Is.EqualTo(mapId));

            entities.DeleteEntity(grid.Owner);
            Assert.That(shuttles.GetMapCoordinates(contact), Is.EqualTo(MapCoordinates.Nullspace));
            Assert.That(shuttles.GetMapCoordinates(beacon), Is.EqualTo(MapCoordinates.Nullspace));
            Assert.That(shuttles.GetMapCoordinates(exclusion), Is.EqualTo(MapCoordinates.Nullspace));
            Assert.That(shuttles.GetMapCoordinates(new GridMapObject { Entity = map }).MapId, Is.EqualTo(mapId));
            entities.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task EmpSkipsDeletedTargetAndChargesOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var generator = entities.SpawnEntity("SCMTestChargedEmpGenerator", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var cells = new List<EntityUid>();
            for (var i = 0; i < 3; i++)
                cells.Add(entities.SpawnEntity("PowerCellSmall", new EntityCoordinates(map.MapUid, 5 + i, 0)));

            // Delete a still-pending target as soon as the first battery is drained, regardless of lookup order.
            void OnSpawn(Entity<MetaDataComponent> ent)
            {
                if (cells.Count != 3 || ent.Comp.EntityPrototype?.ID != "EffectEmpDisabled")
                    return;

                var pending = cells.Find(cell => entities.GetComponent<BatteryComponent>(cell).CurrentCharge > 0);
                cells.Remove(pending);
                entities.DeleteEntity(pending);
            }

            entities.EntityInitialized += OnSpawn;
            try
            {
                entities.EventBus.RaiseLocalEvent(generator, (object) new PowerChargeActionMessage
                    { Actor = generator, UiKey = PowerChargeUiKey.Key });
            }
            finally
            {
                entities.EntityInitialized -= OnSpawn;
            }

            Assert.That(cells, Has.Count.EqualTo(2));
            foreach (var cell in cells)
                Assert.That(entities.GetComponent<BatteryComponent>(cell).CurrentCharge, Is.Zero);
            Assert.That(entities.GetComponent<PowerChargeComponent>(generator).Charge, Is.EqualTo(0.75f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DeletingConsoleWhileFollowingClearsTarget()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var radar = server.System<ShuttleRadarMenuSystem>();
        EntityUid helm = default;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var target = maps.CreateGridEntity(map.MapId);
            server.System<SharedTransformSystem>().SetWorldPosition(target, new Vector2(70, 0));
            maps.SetTile(target, target.Comp, Vector2i.Zero, map.Tile.Tile);
            var position = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var actor = entities.SpawnEntity("MobHuman", position);
            helm = entities.SpawnEntity("ComputerShuttle", position);
            entities.EventBus.RaiseLocalEvent(helm, (object) new ShuttleRadarFollowMessage(entities.GetNetEntity(target.Owner))
                { Actor = actor, UiKey = ShuttleConsoleUiKey.Key });
            Assert.That(radar.GetFollowing(helm), Is.EqualTo(target.Owner));
            entities.DeleteEntity(helm);
        });
        await server.WaitRunTicks(65);
        await server.WaitAssertion(() => Assert.That(radar.GetFollowing(helm), Is.Null));
        await pair.CleanReturnAsync();
    }
}
