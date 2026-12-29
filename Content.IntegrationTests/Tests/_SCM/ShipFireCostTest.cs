#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
// SCM-start
using Content.Client._Mono.FireControl.UI;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.FireControl;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Client.UserInterface;
using Robust.Server.Player;
// SCM-end
using Content.Server._Mono.FireControl;
using Content.Shared._Crescent.ShipShields;
using Content.Shared.Damage;
using Content.Shared.Physics;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Projectiles;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ShipFireCostTest
{
    // SCM-start
    [Test]
    public async Task GunneryDocksStayCurrentAcrossUiUpdates()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (server, client) = pair;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var ui = server.System<SharedUserInterfaceSystem>();
        var fire = server.System<FireControlSystem>();
        const FireControlConsoleUiKey key = FireControlConsoleUiKey.Key;
        EntityUid console = default, port = default;
        var grid = entities.GetNetEntity(map.Grid.Owner);
        FireControlWindow Window() => client.ResolveDependency<IUserInterfaceManager>()
            .WindowRoot.Children.OfType<FireControlWindow>().Single();

        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var x = 0; x <= 2; x++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, 0), map.Tile.Tile);

            var user = entities.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            server.PlayerMan.SetAttachedEntity(pair.Player!, user);
            console = entities.SpawnEntity("ComputerGunneryConsole", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            server.System<SharedPowerReceiverSystem>().SetNeedsPower(console, false);
            port = entities.SpawnEntity("AirlockShuttle", new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            Assert.That(ui.TryOpenUi(console, key, user), Is.True);
            Assert.That(ui.TryGetUiState<FireControlConsoleBoundInterfaceState>(console, key, out var state), Is.True);
            Assert.That(state!.NavState.Docks[grid].Single().Entity, Is.EqualTo(entities.GetNetEntity(port)));
        });
        await pair.RunTicksSync(10);
        var netPort = entities.GetNetEntity(port);
        await client.WaitAssertion(() => Assert.That(Window().Radar.GetDocks(grid)!.Single().Entity, Is.EqualTo(netPort)));

        await server.WaitAssertion(() =>
        {
            server.System<SharedRadarConsoleSystem>().SetRange(console, 1234f, entities.GetComponent<RadarConsoleComponent>(console));
            fire.RefreshConsolesOnGrid(map.Grid);
            Assert.That(ui.TryGetUiState<FireControlConsoleBoundInterfaceState>(console, key, out var state), Is.True);
            Assert.That(state!.NavState.MaxRange, Is.EqualTo(1234f));
            Assert.That(state.NavState.Docks[grid].Single().Entity, Is.EqualTo(netPort));
        });
        await pair.RunTicksSync(8);
        var netConsole = entities.GetNetEntity(console);
        await client.WaitAssertion(() =>
        {
            var clientUi = client.System<SharedUserInterfaceSystem>();
            Assert.That(clientUi.TryGetUiState<FireControlConsoleBoundInterfaceState>(client.EntMan.GetEntity(netConsole),
                key, out var state), Is.True);
            Assert.That(state!.NavState.MaxRange, Is.EqualTo(1234f));
            Assert.That(Window().Radar.GetDocks(grid)!.Single().Entity, Is.EqualTo(netPort));
        });

        await server.WaitAssertion(() =>
        {
            entities.GetComponent<DockingComponent>(port).RadarColor = Color.Red;
            fire.RefreshConsolesOnGrid(map.Grid);
        });
        await pair.RunTicksSync(8);
        await client.WaitAssertion(() => Assert.That(Window().Radar.GetDocks(grid)!.Single().RadarColor, Is.EqualTo(Color.Red)));
        await server.WaitAssertion(() =>
        {
            ui.CloseUi(console, key);
            server.PlayerMan.SetAttachedEntity(pair.Player!, null);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [TestCase("/Maps/_SCM/Shuttles/USSP/AkulaSCM.yml")]
    [TestCase("/Maps/_SCM/Shuttles/USSP/LedokolSCM.yml")]
    public async Task FireLineMatchesFullRaycast(string path)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var ent = server.EntMan;
        var transform = server.System<SharedTransformSystem>();
        var physics = server.System<SharedPhysicsSystem>();
        var fire = server.System<FireControlSystem>();
        MapId mapId = default;
        EntityUid ship = default;

        await server.WaitPost(() =>
        {
            server.System<SharedMapSystem>().CreateMap(out mapId);
            var loader = server.System<MapLoaderSystem>();
            Assert.That(loader.TryLoadGrid(mapId, new ResPath(path), out var own, rot: Angle.FromDegrees(37)));
            ship = own!.Value;
            // Another ship close by must not affect the answer.
            Assert.That(loader.TryLoadGrid(mapId, new ResPath(path), out _, offset: new Vector2(80, 0)));
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            var guns = new List<EntityUid>();
            var query = ent.AllEntityQueryEnumerator<FireControllableComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out _, out var xform))
            {
                if (xform.GridUid == ship)
                    guns.Add(uid);
            }

            var clear = 0;
            var blocked = 0;
            foreach (var gun in guns)
            {
                var from = transform.GetWorldPosition(gun);
                foreach (var distance in new[] { 1.5f, 12f, 300f })
                {
                    for (var i = 0; i < 180; i++)
                    {
                        var direction = new Angle(i * Math.Tau / 180 + 0.003).ToVec();
                        var ray = new CollisionRay(from, direction, (int) (CollisionGroup.Opaque | CollisionGroup.Impassable));
                        var expected = !physics.IntersectRayWithPredicate(mapId, ray, gun,
                            (hit, weapon) => hit == weapon || ent.HasComponent<ShipShieldComponent>(hit)
                                || ent.GetComponent<TransformComponent>(hit).GridUid != ship,
                            distance).Any();

                        Assert.That(fire.HasLineOfSight(gun, from, from + direction * distance, mapId), Is.EqualTo(expected),
                            $"{ent.ToPrettyString(gun)}, {i * 2} degrees, {distance} m");
                        if (expected)
                            clear++;
                        else
                            blocked++;
                    }
                }
            }

            Assert.That(clear, Is.Positive);
            Assert.That(blocked, Is.Positive);
            TestContext.Out.WriteLine($"{path}: guns {guns.Count}, clear {clear}, blocked {blocked}");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OnlyShotsWithoutDampeningSkipFriction()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var ent = server.EntMan;
        EntityUid plain = default, damped = default, notShot = default;

        await server.WaitPost(() =>
        {
            EntityUid Shoot(float y, float dampening, bool shot)
            {
                var uid = ent.SpawnEntity("30mmBullet", new EntityCoordinates(map.MapUid, new Vector2(50, y)));
                var projectile = ent.GetComponent<ProjectileComponent>(uid);
                projectile.LinearDampening = dampening;
                projectile.OnlyCollideWhenShot = true;
                if (shot)
                    projectile.Weapon = map.Grid;
                var physics = server.System<SharedPhysicsSystem>();
                physics.SetBodyStatus(uid, ent.GetComponent<PhysicsComponent>(uid), BodyStatus.InAir);
                physics.SetLinearVelocity(uid, new Vector2(20, 0));
                return uid;
            }

            plain = Shoot(50, 0f, true);
            damped = Shoot(60, 1f, true);
            notShot = Shoot(70, 0f, false);
        });
        await server.WaitRunTicks(10);

        await server.WaitAssertion(() =>
        {
            Assert.That(ent.GetComponent<PhysicsComponent>(plain).LinearVelocity.X, Is.EqualTo(20f).Within(0.001f));
            Assert.That(ent.GetComponent<PhysicsComponent>(damped).LinearVelocity.X, Is.LessThan(19.9f));
            Assert.That(ent.GetComponent<PhysicsComponent>(notShot).LinearVelocity.X, Is.LessThan(19.9f));
        });
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public async Task PointBlankShotStopsAtNearestWall()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var ent = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var physics = server.System<SharedPhysicsSystem>();
        var map = await pair.CreateTestMap();
        EntityUid front = default, rear = default, shot = default;

        await server.WaitPost(() =>
        {
            var hull = maps.CreateGridEntity(map.MapId);
            for (var x = 0; x < 3; x++)
                maps.SetTile(hull, new Vector2i(x, 0), new Tile(1));
            server.System<SharedTransformSystem>().SetWorldPosition(hull, new Vector2(50, 0));
            front = ent.SpawnEntity("WallReinforced", new EntityCoordinates(hull, 0.5f, 0.5f));
            rear = ent.SpawnEntity("WallReinforced", new EntityCoordinates(hull, 2.5f, 0.5f));

            // Both walls are in range of the very first ray.
            shot = ent.SpawnEntity("30mmBullet", new MapCoordinates(new Vector2(49.5f, 0.5f), map.MapId));
            ent.GetComponent<ProjectileComponent>(shot).Weapon = shot;
            physics.SetBodyStatus(shot, ent.GetComponent<PhysicsComponent>(shot), BodyStatus.InAir);
            physics.SetLinearVelocity(shot, new Vector2(320, 0));
        });
        await server.WaitRunTicks(3);

        await server.WaitAssertion(() =>
        {
            Assert.That(ent.GetComponent<DamageableComponent>(front).TotalDamage.Float(), Is.Positive);
            Assert.That(ent.GetComponent<DamageableComponent>(rear).TotalDamage.Float(), Is.Zero);
            Assert.That(ent.EntityExists(shot), Is.False);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task ShotHitsShieldBeforeHull()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var ent = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var physics = server.System<SharedPhysicsSystem>();
        MapId mapId = default;
        EntityUid emitter = default, wall = default, shot = default;

        await server.WaitPost(() =>
        {
            maps.CreateMap(out mapId);
            var hull = maps.CreateGridEntity(mapId);
            for (var x = 0; x < 9; x++)
            {
                for (var y = 0; y < 9; y++)
                    maps.SetTile(hull, new Vector2i(x, y), new Tile(1));
            }

            wall = ent.SpawnEntity("WallReinforced", new EntityCoordinates(hull, 0.5f, 4.5f));
            emitter = ent.SpawnEntity("ShieldGeneratorSmall", new EntityCoordinates(hull, 5.5f, 5.5f));
            server.System<SharedPowerReceiverSystem>().SetNeedsPower(emitter, false);
        });
        for (var i = 0; i < 20 && ent.GetComponent<ShipShieldEmitterComponent>(emitter).Shield == null; i++)
            await server.WaitRunTicks(15);

        var before = 0f;
        await server.WaitPost(() =>
        {
            Assert.That(ent.GetComponent<ShipShieldEmitterComponent>(emitter).Shield, Is.Not.Null);
            before = ent.GetComponent<ShipShieldEmitterComponent>(emitter).Damage;
            shot = ent.SpawnEntity("30mmBullet", new MapCoordinates(new Vector2(-150, 4.5f), mapId));
            ent.GetComponent<ProjectileComponent>(shot).Weapon = shot;
            physics.SetBodyStatus(shot, ent.GetComponent<PhysicsComponent>(shot), BodyStatus.InAir);
            physics.SetLinearVelocity(shot, new Vector2(400, 0));
        });
        await server.WaitRunTicks(2);

        // The emitter recovers over time, so look at its worst moment.
        var peak = before;
        for (var i = 0; i < 12; i++)
        {
            await server.WaitRunTicks(1);
            peak = MathF.Max(peak, ent.GetComponent<ShipShieldEmitterComponent>(emitter).Damage);
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(ent.EntityExists(shot), Is.False);
            Assert.That(peak, Is.GreaterThan(before));
            Assert.That(ent.GetComponent<DamageableComponent>(wall).TotalDamage.Float(), Is.Zero);
            maps.DeleteMap(mapId);
        });
        await pair.CleanReturnAsync();
    }
}
