using Content.Server.Atmos.Components;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Power;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics; // SCM
using Robust.Shared.Physics.Events; // SCM
using System.Linq; // SCM

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class HoloAirlockTest
{
    // SCM-start
    [TestCase("HoloAirlock")]
    [TestCase("HoloAirlockGreen")]
    [TestCase("HoloAirlockRed")]
    public async Task VehicleAccessWithoutDocking(string prototype) // SCM-end
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.ResolveDependency<IEntityManager>();

        await pair.Server.WaitAssertion(() =>
        {
            var uid = entities.SpawnEntity(prototype, map.GridCoords); // SCM
            var power = entities.GetComponent<ApcPowerReceiverComponent>(uid);
            var air = entities.GetComponent<AirtightComponent>(uid);
            var body = entities.GetComponent<PhysicsComponent>(uid);
            var bolts = entities.GetComponent<DoorBoltComponent>(uid);
            // SCM-start
            Assert.That(entities.HasComponent<DockingComponent>(uid), Is.False);
            Assert.That(entities.HasComponent<DockingSignalControlComponent>(uid), Is.False);
            // SCM-end

            void SetPower(bool powered)
            {
                power.Powered = powered;
                var ev = new PowerChangedEvent(powered, powered ? power.Load : 0);
                entities.EventBus.RaiseLocalEvent(uid, ref ev);
            }

            SetPower(true);
            Assert.That(air.AirBlocked);
            // SCM-start
            Assert.That(body.CanCollide);
            var doors = entities.System<SharedDoorSystem>();
            var bike = entities.SpawnEntity("VehicleSCMHoverbike", map.GridCoords);
            var human = entities.SpawnEntity("MobHuman", map.GridCoords);

            bool Passes(EntityUid other)
            {
                var ev = new PreventCollideEvent(uid, other, body, entities.GetComponent<PhysicsComponent>(other),
                    entities.GetComponent<FixturesComponent>(uid).Fixtures["fix1"],
                    entities.GetComponent<FixturesComponent>(other).Fixtures.Values.First(f => f.Hard));
                entities.EventBus.RaiseLocalEvent(uid, ref ev);
                return ev.Cancelled;
            }

            Assert.That(Passes(human), Is.False);
            Assert.That(Passes(bike));
            Assert.That(doors.CanVehiclePassHoloAirlock(uid));
            doors.SetBoltsDown((uid, bolts), true);
            Assert.That(body.CanCollide);
            Assert.That(Passes(bike), Is.False);
            Assert.That(doors.CanVehiclePassHoloAirlock(uid), Is.False);
            // SCM-end
            SetPower(false);
            Assert.That(air.AirBlocked, Is.False);
            Assert.That(body.CanCollide, Is.False);
            SetPower(true);
            Assert.That(body.CanCollide);
            doors.SetBoltsDown((uid, bolts), false); // SCM
            Assert.That(Passes(bike)); // SCM

            Assert.That(air.AirBlocked);
        });

        await pair.CleanReturnAsync();
    }
}
