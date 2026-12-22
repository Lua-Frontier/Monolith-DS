using System.Collections.Generic;
using System.Numerics;
using Content.Server._LuaM.Shuttles;
using Content.Server.Power.Components;
using Content.Shared._LuaM.Shuttles.Events;
using Content.Shared.Power;
using Content.Shared.Power.Components;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class ShuttleDeletionTest
{
    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          parent: MobileEmpGeneratorLua
          id: LuaMTestChargedEmpGenerator
          components:
          - type: PowerCharge
            charge: 1
            actionCharge: 0.25
        """;

    [Test]
    public async Task EmpSkipsDeletedTargetAndChargesOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var generator = entities.SpawnEntity("LuaMTestChargedEmpGenerator", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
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
