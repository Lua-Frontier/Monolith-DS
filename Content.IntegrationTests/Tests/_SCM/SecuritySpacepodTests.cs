using System.Linq;
using Content.Shared.Buckle;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.Shuttles.BUIStates;
using Robust.Shared.Physics.Components;
using Robust.Shared.Map;
using System.Numerics;
using Content.Server._Mono.Radar;
using Content.Shared.Actions;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared._SCM.Vehicles;
using Content.Shared.Throwing;
using Content.Shared.Damage;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared._Mono.PersonalShield;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class SecuritySpacepodTests
{
    [Test]
    public async Task OnlySeatedPilotCanAimHull()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var transforms = server.System<SharedTransformSystem>();
        var buckle = server.System<SharedBuckleSystem>();
        EntityUid pilot = default;
        EntityUid pod = default;
        NetEntity netPod = default;
        await server.WaitPost(() =>
        {
            pilot = server.EntMan.SpawnEntity("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, pilot);
            pod = server.EntMan.SpawnEntity("SecuritySpacepod", map.GridCoords);
            netPod = server.EntMan.GetNetEntity(pod);
        });
        await pair.RunTicksSync(10);

        async Task Aim(float angle)
        {
            await client.WaitPost(() => client.EntMan.RaisePredictiveEvent(new VehicleSteeringEvent(netPod, angle)));
            await pair.RunTicksSync(server.Timing.TickRate);
        }

        await Aim(System.MathF.PI / 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(transforms.GetWorldRotation(pod).Degrees, Is.EqualTo(0).Within(0.5));
            Assert.That(buckle.TryBuckle(pilot, pilot, pod));
        });
        await pair.RunTicksSync(server.Timing.TickRate);
        await Aim(System.MathF.PI / 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(transforms.GetWorldRotation(pod).Degrees, Is.EqualTo(90).Within(0.5));
            buckle.Unbuckle(pilot, null);
        });
        await Aim(0);
        await server.WaitAssertion(() =>
        {
            Assert.That(transforms.GetWorldRotation(pod).Degrees, Is.EqualTo(90).Within(0.5));
            server.PlayerMan.SetAttachedEntity(pair.Player!, null);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true, 3.5f)]
    [TestCase(false, 90f)]
    public async Task FlightControls(bool deck, float limit)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var coords = deck ? map.GridCoords : server.System<SharedTransformSystem>().ToCoordinates(map.MapCoords.Offset(new Vector2(50, 50)));
            var pod = entities.SpawnEntity("SecuritySpacepod", coords);
            var pilot = entities.SpawnEntity("MobHuman", coords);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(pilot, pilot, pod));
            var engine = entities.GetComponent<VehicleEngineComponent>(pod);
            engine.EngineOn = true;
            engine.ReadyAt = server.Timing.CurTime;
            var input = entities.GetComponent<InputMoverComponent>(pilot);
            var body = entities.GetComponent<PhysicsComponent>(pod);
            var hover = server.System<HoverVehicleSystem>();
            server.System<GridVehicleMoverSystem>().Update(1f / 30f);

            Vector2 Fly(MoveButtons buttons, int steps)
            {
                input.HeldMoveButtons = buttons;
                for (var i = 0; i < steps; i++)
                    hover.Update(1f / 30f);
                return body.LinearVelocity;
            }

            Assert.That(-Fly(MoveButtons.Up, 1).Y, Is.InRange(0.01f, limit / 2));
            Assert.That(-Fly(MoveButtons.Up, 100).Y, Is.EqualTo(limit).Within(0.01));
            Assert.That(Fly(MoveButtons.None, 1).Length(), Is.InRange(limit * 0.8f, limit));
            server.System<SharedTransformSystem>().SetWorldRotation(pod, Angle.FromDegrees(90));
            var turn = Fly(MoveButtons.Up, 1);
            Assert.That(turn.X, Is.Positive);
            Assert.That(turn.Y, Is.Negative);
            Assert.That(Fly(MoveButtons.Up, 150).X, Is.EqualTo(limit).Within(0.01));
            Assert.That(Fly(MoveButtons.Left | MoveButtons.Walk, 150).Y, Is.EqualTo(limit * 2 / 3.5f).Within(0.01));
            Assert.That(Fly(MoveButtons.Right, 150).Y, Is.EqualTo(-limit).Within(0.01));
            Assert.That(Fly(MoveButtons.Down, 150).X, Is.EqualTo(-limit).Within(0.01));
            Assert.That(Fly(MoveButtons.Walk, 40), Is.EqualTo(Vector2.Zero));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SpaceSpeedAndCatapult()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid pilot = default;
        EntityUid pod = default;
        await server.WaitAssertion(() =>
        {
            var coords = map.MapCoords.Offset(new Vector2(50, 50));
            pod = entities.SpawnEntity("SecuritySpacepod", coords);
            pilot = entities.SpawnEntity("MobHuman", coords);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(pilot, pilot, pod));
            var engine = entities.GetComponent<VehicleEngineComponent>(pod);
            engine.EngineOn = true;
            engine.ReadyAt = server.Timing.CurTime;
            entities.GetComponent<InputMoverComponent>(pilot).HeldMoveButtons = MoveButtons.Up;
        });
        await pair.RunTicksSync(server.Timing.TickRate * 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<PhysicsComponent>(pod).LinearVelocity.Length(), Is.EqualTo(90).Within(0.1));
            entities.GetComponent<InputMoverComponent>(pilot).HeldMoveButtons = MoveButtons.None;
            var hit = new DamageSpecifier();
            hit.DamageDict["Blunt"] = 900;
            server.System<DamageableSystem>().TryChangeDamage(pod, hit, ignoreResistances: true);
            Assert.That(entities.HasComponent<ThrownItemComponent>(pilot));
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(pod), Is.False);
            Assert.That(entities.EntityExists(pilot));
        });
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [TestCase("SecuritySpacepod")]
    [TestCase("F63Condor")]
    public async Task PilotFiresFixedWeapons(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid[] missiles = [];
        var guns = server.System<Content.Shared.Weapons.Ranged.Systems.SharedGunSystem>();
        var buckle = server.System<SharedBuckleSystem>();
        await server.WaitAssertion(() =>
        {
            var pod = entities.SpawnEntity(prototype, map.GridCoords);
            var pilot = entities.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(buckle.TryBuckle(pilot, pilot, pod));
            var engine = entities.GetComponent<VehicleEngineComponent>(pod);
            engine.EngineOn = true;
            engine.ReadyAt = server.Timing.CurTime;
            Assert.That(guns.TryGetGun(pilot, out var weapon, out var gun));
            Assert.That(weapon, Is.EqualTo(pod));
            guns.AttemptShoot(pilot, pod, gun!, map.GridCoords.Offset(Vector2.UnitX * 5));

            var action = server.System<SharedActionsSystem>().GetActions(pilot)
                .Where(a => a.Comp.Container == pod).Select(a => a.Comp.BaseEvent)
                .OfType<VehicleTorpedoActionEvent>().Single();
            action.Performer = pilot;
            entities.EventBus.RaiseLocalEvent(pod, action);
            Assert.That(action.Handled);
            action.Handled = false;
            entities.EventBus.RaiseLocalEvent(pod, action);
            Assert.That(action.Handled, Is.False);

            var shots = new System.Collections.Generic.List<EntityUid>();
            var query = entities.EntityQueryEnumerator<Content.Shared.Projectiles.ProjectileComponent>();
            while (query.MoveNext(out var uid, out var projectile))
            {
                if (projectile.Shooter == pilot)
                    shots.Add(uid);
            }
            var condor = prototype == "F63Condor";
            missiles = shots.Where(id => entities.HasComponent<Content.Server._Mono.Projectiles.TargetSeeking.TargetSeekingComponent>(id)).ToArray();
            Assert.That(missiles.Length, Is.EqualTo(condor ? 4 : 1));
            Assert.That(missiles.Select(id => entities.GetComponent<TransformComponent>(id).LocalPosition).Distinct().Count(),
                Is.EqualTo(missiles.Length));
            var expected = Enumerable.Repeat(condor ? "ShipMissileASM250HEAT" : "ShipMissileASM220ECM", missiles.Length)
                .Append(condor ? "SCMCondorShell" : "SCMSpacepodPlasma");
            Assert.That(shots.Select(id => entities.GetComponent<MetaDataComponent>(id).EntityPrototype!.ID),
                Is.EquivalentTo(expected));
            foreach (var shot in shots)
            {
                Assert.That(entities.GetComponent<PhysicsComponent>(shot).LinearVelocity.Y, Is.LessThan(0));
                if (!missiles.Contains(shot))
                    entities.DeleteEntity(shot);
            }

            buckle.Unbuckle(pilot, null);
            Assert.That(guns.TryGetGun(pilot, out _, out _), Is.False);
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            foreach (var missile in missiles)
            {
                Assert.That(entities.EntityExists(missile), Is.True);
                entities.DeleteEntity(missile);
            }
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task PilotSystemsAndDamage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var buckle = server.System<SharedBuckleSystem>();
        var ui = server.System<SharedUserInterfaceSystem>();
        EntityUid pod = default;
        EntityUid pilot = default;
        await server.WaitAssertion(() =>
        {
            pod = entities.SpawnEntity("SecuritySpacepod", map.GridCoords);
            pilot = entities.SpawnEntity("MobHuman", map.GridCoords);
            var blip = entities.GetComponent<RadarBlipComponent>(pod);
            Assert.That(blip.RequireNoGrid);
            Assert.That(blip.Config.Fighter);
            Assert.That(ui.TryOpenUi(pod, RadarConsoleUiKey.Key, pilot), Is.False);
            Assert.That(buckle.TryBuckle(pilot, pilot, pod));
            Assert.That(ui.TryOpenUi(pod, RadarConsoleUiKey.Key, pilot));
            var engine = entities.GetComponent<VehicleEngineComponent>(pod);
            engine.EngineOn = true;
            engine.ReadyAt = server.Timing.CurTime;
            var action = server.System<SharedActionsSystem>().GetActions(pilot)
                .Where(a => a.Comp.Container == pod).Select(a => a.Comp.BaseEvent)
                .OfType<PersonalShieldActionEvent>().Single();
            action.Performer = pilot;
            entities.EventBus.RaiseLocalEvent(pod, action);
            Assert.That(entities.GetComponent<ItemToggleComponent>(pod).Activated);
        });
        await pair.RunTicksSync(server.Timing.TickRate * 3);
        await server.WaitAssertion(() =>
        {
            var shield = entities.GetComponent<PersonalShieldComponent>(pod);
            Assert.That(shield.IsUp);
            void Hit(int amount)
            {
                var hit = new DamageSpecifier();
                hit.DamageDict["Piercing"] = amount;
                server.System<DamageableSystem>().TryChangeDamage(pod, hit, ignoreResistances: true);
            }
            Hit(100);
            Assert.That(shield.Runtime.Charge, Is.EqualTo(550f));
            buckle.Unbuckle(pilot, null);
            Assert.That(entities.HasComponent<ThrownItemComponent>(pilot), Is.False);
            Assert.That(ui.IsUiOpen(pod, RadarConsoleUiKey.Key, pilot), Is.False);
            Assert.That(entities.GetComponent<ItemToggleComponent>(pod).Activated, Is.False);
            Assert.That(buckle.TryBuckle(pilot, pilot, pod));
            var hull = entities.GetComponent<VehicleIntegrityComponent>(pod);
            void CheckStage(int expected)
            {
                Assert.That(server.System<SharedAppearanceSystem>().TryGetData<int>(pod, VehicleVisuals.DamageStage, out var stage));
                Assert.That(stage, Is.EqualTo(expected));
            }
            for (var stage = 1; stage <= 4; stage++)
            {
                Hit(149);
                CheckStage(stage - 1);
                Hit(1);
                CheckStage(stage);
            }
            Assert.That(hull.Wrecked);
            Assert.That(entities.HasComponent<ThrownItemComponent>(pilot));
            Assert.That(entities.GetComponent<VehicleSeatsComponent>(pod).Driver, Is.Null);
            Hit(-600);
            CheckStage(0);
            Assert.That(hull.Wrecked, Is.False);
            Hit(900);
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() => Assert.That(entities.EntityExists(pod), Is.False));
        await pair.CleanReturnAsync();
    }
}
