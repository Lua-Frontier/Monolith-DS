using System;
using System.Linq;
using System.Numerics;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Atmos;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class VehicleRescueTests
{
    [Test]
    public async Task PryLockThenExtractDriver()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var buckle = server.System<SharedBuckleSystem>();
        var interaction = server.System<SharedInteractionSystem>();
        var origin = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
        EntityUid car = default, driver = default, rescuer = default, tool = default;

        bool Locked() => entities.GetComponent<VehicleSeatsComponent>(car).Locked;
        bool Working() => entities.GetComponent<DoAfterComponent>(rescuer).DoAfters.Values.Any(d =>
            !d.Cancelled && !d.Completed && d.Args.Event is VehicleAccessDoAfterEvent && d.Args.Delay == TimeSpan.FromSeconds(20));
        void Pry() => Assert.That(interaction.InteractUsing(rescuer, tool, car, origin));
        void Extract() => server.System<SharedVerbSystem>().GetLocalVerbs(car, rescuer, typeof(InteractionVerb))
            .Single(v => v.Category == VerbCategory.Unbuckle).Act();

        await server.WaitAssertion(() =>
        {
            // За две последовательные операции спасатель без скафандра в вакууме успевает попасть в крит.
            var moles = new float[Atmospherics.AdjustedNumberOfGases];
            moles[(int) Gas.Oxygen] = 21.824779f;
            moles[(int) Gas.Nitrogen] = 82.10312f;
            server.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, new GasMixture(moles, Atmospherics.T20C));

            var gravity = entities.EnsureComponent<GravityComponent>(map.Grid);
            gravity.Enabled = gravity.Inherent = true;
            entities.Dirty(map.Grid, gravity);
            var maps = server.System<SharedMapSystem>();
            for (var x = -3; x <= 3; x++)
            for (var y = -3; y <= 3; y++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            car = entities.SpawnEntity("LuaMVehicleHumvee", origin);
            driver = entities.SpawnEntity("MobHuman", origin);
            Assert.That(buckle.TryBuckle(driver, driver, car));
            entities.EventBus.RaiseLocalEvent(car, new VehicleLockActionEvent { Performer = driver });
            Assert.That(Locked());
            var side = origin.Offset(new Vector2(1.4f, 0));
            rescuer = entities.SpawnEntity("MobHuman", side);
            tool = entities.SpawnEntity("Crowbar", side);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(rescuer, tool));

            Extract();
            Assert.That(Working(), Is.False);
            Pry();
            Assert.That(Working());
            var hit = new DamageSpecifier();
            hit.DamageDict["Blunt"] = 5;
            server.System<DamageableSystem>().TryChangeDamage(rescuer, hit);
            Assert.That(Working(), Is.False);
            Assert.That(Locked());
            Pry();
            Assert.That(Working());
        });

        await pair.RunTicksSync(server.Timing.TickRate * 20 + 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(Locked(), Is.False);
            Extract();
            Assert.That(Working());
            server.System<SharedTransformSystem>().SetLocalRotation(car, Angle.FromDegrees(5));
        });

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(Working(), Is.False);
            server.System<MobStateSystem>().ChangeMobState(driver, MobState.Dead);
            Assert.That(buckle.TryUnbuckle(driver, rescuer), Is.False);
            Assert.That(server.System<PullingSystem>().TryStartPull(rescuer, driver), Is.False);
            Assert.That(entities.GetComponent<BuckleComponent>(driver).BuckledTo, Is.EqualTo(car));
            Extract();
            Assert.That(Working());
        });

        await pair.RunTicksSync(server.Timing.TickRate * 20 + 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(server.System<MobStateSystem>().IsAlive(rescuer));
            Assert.That(entities.GetComponent<BuckleComponent>(driver).Buckled, Is.False);
            Assert.That(entities.GetComponent<VehicleSeatsComponent>(car).Driver, Is.Null);
        });
        await pair.CleanReturnAsync();
    }
}
