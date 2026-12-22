using System.Linq;
using System.Numerics;
using Content.Shared.Actions;
using Content.Shared.Buckle;
using Content.Shared.Damage;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Storage;
using Content.Shared.UserInterface;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared._LuaM.Buckle;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared._Mono.PersonalShield;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class YutaniTests
{
    [TestCase("LuaMBulletTankHEAT")]
    [TestCase("LuaMBulletTankFlechette")]
    public async Task FastTankShellHitsThinWindow(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var shells = new EntityUid[6];

        await server.WaitPost(() =>
        {
            var guns = server.System<SharedGunSystem>();
            var cannon = entities.SpawnEntity("LuaMTankCannon", new EntityCoordinates(map.Grid, 0.5f, -6f));
            var speed = entities.GetComponent<GunComponent>(cannon).ProjectileSpeed;
            // Разные расстояния до стекла, чтобы край попадал и между шагами физики.
            for (var i = 0; i < shells.Length; i++)
            {
                var x = 0.5f + i * 10;
                for (var y = -6; y <= 2; y++)
                    server.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, new Vector2i((int) x, y), map.Tile.Tile);

                entities.SpawnEntity("WindowReinforcedDirectional", new EntityCoordinates(map.Grid, x, 0.5f));
                shells[i] = entities.SpawnEntity(prototype, new EntityCoordinates(map.Grid, x, -3f - i * 0.2f));
                guns.ShootProjectile(shells[i], Vector2.UnitY, Vector2.Zero, cannon, speed: speed);
            }
        });
        await pair.RunTicksSync(6);
        await server.WaitAssertion(() =>
            Assert.That(shells.Where(uid => !entities.Deleted(uid)).ToArray(), Is.Empty, "Shell crossed the window"));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DriverControlsShieldAndScanner()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var buckle = server.System<SharedBuckleSystem>();
        var ui = server.System<SharedUserInterfaceSystem>();
        EntityUid tank = default;
        EntityUid driver = default;

        await server.WaitAssertion(() =>
        {
            tank = entities.SpawnEntity("LuaMVehicleTankYutani", map.GridCoords);
            var slots = entities.GetComponent<StrapSlotsComponent>(tank);
            EntityUid Seat(int index)
            {
                var rider = entities.SpawnEntity("MobHuman", map.GridCoords);
                slots.Requested[rider] = index;
                Assert.That(buckle.TryBuckle(rider, rider, tank));
                slots.Requested.Remove(rider);
                return rider;
            }

            driver = Seat(0);
            var gunner = Seat(1);
            var engine = entities.GetComponent<VehicleEngineComponent>(tank);
            engine.EngineOn = true;
            engine.ReadyAt = server.Timing.CurTime;

            var actions = server.System<SharedActionsSystem>().GetActions(driver)
                .Where(a => a.Comp.Container == tank).Select(a => a.Comp.BaseEvent).ToArray();
            Assert.That(ui.HasUi(tank, StorageComponent.StorageUiKey.Key));
            Assert.That(ui.TryOpenUi(tank, RadarConsoleUiKey.Key, gunner), Is.False);
            var radar = actions.OfType<OpenUiActionEvent>().Single(a => Equals(a.Key, RadarConsoleUiKey.Key));
            radar.Performer = driver;
            entities.EventBus.RaiseLocalEvent(tank, radar);
            Assert.That(ui.IsUiOpen(tank, RadarConsoleUiKey.Key, driver));

            var toggle = entities.GetComponent<ItemToggleComponent>(tank);
            entities.EventBus.RaiseLocalEvent(tank, new PersonalShieldActionEvent { Performer = gunner });
            Assert.That(toggle.Activated, Is.False);
            var shield = actions.OfType<PersonalShieldActionEvent>().Single();
            shield.Performer = driver;
            entities.EventBus.RaiseLocalEvent(tank, shield);
            Assert.That(toggle.Activated);
        });

        await pair.RunTicksSync(server.Timing.TickRate * 3);
        await server.WaitAssertion(() =>
        {
            var shield = entities.GetComponent<PersonalShieldComponent>(tank);
            Assert.That(shield.IsUp);
            Assert.That(shield.Runtime.Charge, Is.EqualTo(600f));
            var hit = new DamageSpecifier();
            hit.DamageDict["Piercing"] = 100;
            var damage = server.System<DamageableSystem>();
            damage.TryChangeDamage(tank, hit);
            Assert.That(shield.Runtime.Charge, Is.EqualTo(550f));
            var hull = entities.GetComponent<DamageableComponent>(tank);
            Assert.That(hull.TotalDamage.Float(), Is.Zero);

            buckle.Unbuckle(driver, null);
            Assert.That(ui.IsUiOpen(tank, RadarConsoleUiKey.Key, driver), Is.False);
            Assert.That(entities.GetComponent<ItemToggleComponent>(tank).Activated, Is.False);
            damage.TryChangeDamage(tank, hit);
            Assert.That(hull.TotalDamage.Float(), Is.Positive);
        });

        await pair.CleanReturnAsync();
    }
}
