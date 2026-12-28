#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;
// SCM-start
using Content.Client._Mono.FireControl.UI;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.FireControl;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Client.UserInterface;
using Robust.Server.Player;
// SCM-end
using Content.Server._Mono.FireControl;
using Content.Server.Projectiles;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.Weapons.Ranged.Components;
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

/// <summary>The cheap paths of ship gunnery must give the same answers as the full ones.</summary>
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
        var docks = server.System<ShuttleConsoleSystem>();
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
            docks.ForgetCachedDocks();
            Assert.That(ui.TryOpenUi(console, key, user), Is.True);
            Assert.That(ui.TryGetUiState<FireControlConsoleBoundInterfaceState>(console, key, out var state), Is.True);
            Assert.That(state!.NavState.Docks, Is.Empty);
        });
        await pair.RunTicksSync(10);
        var netPort = entities.GetNetEntity(port);
        await client.WaitAssertion(() => Assert.That(Window().Radar.GetDocks(grid)!.Single().Entity, Is.EqualTo(netPort)));

        await server.WaitAssertion(() =>
        {
            var component = entities.GetComponent<FireControlConsoleComponent>(console);
            var tick = component.LastModifiedTick;
            docks.ForgetCachedDocks();
            server.System<SharedRadarConsoleSystem>().SetRange(console, 1234f, entities.GetComponent<RadarConsoleComponent>(console));
            fire.RefreshConsolesOnGrid(map.Grid);
            Assert.That(component.LastModifiedTick, Is.EqualTo(tick));
            Assert.That(ui.TryGetUiState<FireControlConsoleBoundInterfaceState>(console, key, out var state), Is.True);
            Assert.That(state!.NavState.MaxRange, Is.EqualTo(1234f));
            Assert.That(state.NavState.Docks, Is.Empty);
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
            docks.ForgetCachedDocks();
            fire.RefreshConsolesOnGrid(map.Grid);
        });
        await pair.RunTicksSync(8);
        await client.WaitAssertion(() => Assert.That(Window().Radar.GetDocks(grid)!.Single().RadarColor, Is.EqualTo(Color.Red)));
        await server.WaitAssertion(() =>
        {
            ui.CloseUi(console, key);
            Assert.That(entities.GetComponent<FireControlConsoleComponent>(console).DockState, Is.Null);
            Assert.That(ui.TryGetUiState<FireControlConsoleBoundInterfaceState>(console, key, out _), Is.False);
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

    private readonly record struct Flight(Vector2 Clear, Vector2 Velocity, float WallDamage, float OwnWallDamage, bool LeftSolver, bool BackInSolver, bool Gone);

    [TestCase(160f)]
    [TestCase(320f)]
    [TestCase(600f)]
    public async Task FreeFlightMatchesSolver(float speed)
    {
        await using var pair = await PoolManager.GetServerClient();
        foreach (var moving in new[] { false, true })
        {
            var solver = new List<Flight>();
            var free = new List<Flight>();
            for (var i = 0; i < 4; i++)
            {
                solver.Add(await Fly(pair, speed, false, moving));
                free.Add(await Fly(pair, speed, true, moving));
            }

            TestContext.Out.WriteLine($"{speed} m/s, moving ship {moving}");
            TestContext.Out.WriteLine("  solver " + string.Join("; ", solver.Select(x => $"{x.Clear} v {x.Velocity}")));
            TestContext.Out.WriteLine("  free   " + string.Join("; ", free.Select(x => $"{x.Clear} v {x.Velocity}")));

            // The solver moves the ship and the shot on its deck in no fixed order, so on a moving ship
            // even two solver runs differ by up to one substep of the ship's own way.
            var tolerance = moving ? 0.05f + ShipVelocity.Length() / 60f : 0.05f;
            Assert.Multiple(() =>
            {
                foreach (var flight in free)
                {
                    Assert.That(flight.LeftSolver, Is.True);
                    Assert.That(flight.BackInSolver, Is.True, "Switching free flight off must hand the shot back.");
                    Assert.That((flight.Clear - solver[0].Clear).Length(), Is.LessThan(tolerance));
                    Assert.That((flight.Velocity - solver[0].Velocity).Length(), Is.LessThan(moving ? 0.5f : 0.05f));
                    Assert.That(flight.WallDamage, Is.Positive.And.EqualTo(solver[0].WallDamage));
                    Assert.That(flight.OwnWallDamage, Is.Zero);
                    Assert.That(flight.Gone, Is.True);
                }

                foreach (var flight in solver)
                {
                    Assert.That(flight.LeftSolver, Is.False);
                    Assert.That(flight.OwnWallDamage, Is.Zero);
                    Assert.That(flight.Gone, Is.True);
                }
            });
        }

        await pair.CleanReturnAsync();
    }

    private static readonly Vector2 ShipVelocity = new(12, -7);

    // One shot leaves its ship, which may be moving and turning, through its own wall into open space, another hits a second ship.
    private static async Task<Flight> Fly(TestPair pair, float speed, bool freeFlight, bool moving)
    {
        var server = pair.Server;
        var ent = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var physics = server.System<SharedPhysicsSystem>();
        var transform = server.System<SharedTransformSystem>();
        MapId mapId = default;
        EntityUid clear = default, hitting = default, wall = default, ownWall = default;

        EntityUid Shoot(EntityUid ship, Vector2 at, Vector2 direction)
        {
            var uid = ent.SpawnEntity("30mmBullet", new EntityCoordinates(ship, at));
            ent.GetComponent<ProjectileComponent>(uid).Weapon = ship;
            ent.EnsureComponent<ProjectileGridPhaseComponent>(uid);
            physics.SetBodyStatus(uid, ent.GetComponent<PhysicsComponent>(uid), BodyStatus.InAir);
            physics.SetLinearVelocity(uid, direction * speed);
            return uid;
        }

        EntityUid Ship(Vector2 position)
        {
            var grid = maps.CreateGridEntity(mapId);
            for (var x = 0; x < 5; x++)
            {
                for (var y = 0; y < 5; y++)
                    maps.SetTile(grid, new Vector2i(x, y), new Tile(1));
            }

            transform.SetWorldPosition(grid, position);
            return grid;
        }

        await server.WaitPost(() =>
        {
            server.System<ProjectileSystem>().UseFreeFlight = freeFlight;
            maps.CreateMap(out mapId);

            var turning = Ship(new Vector2(0, 0));
            transform.SetWorldRotation(turning, Angle.FromDegrees(30));
            if (moving)
            {
                physics.SetLinearVelocity(turning, ShipVelocity);
                physics.SetAngularVelocity(turning, 0.4f);
            }

            ownWall = ent.SpawnEntity("WallReinforced", new EntityCoordinates(turning, 4.5f, 2.5f));
            clear = Shoot(turning, new Vector2(2.5f, 2.5f), Angle.FromDegrees(30).ToVec());

            var still = Ship(new Vector2(0, 500));
            var target = Ship(new Vector2(70, 500));
            wall = ent.SpawnEntity("WallReinforced", new EntityCoordinates(target, 2.5f, 2.5f));
            hitting = Shoot(still, new Vector2(2.5f, 2.5f), Vector2.UnitX);
        });

        await server.WaitRunTicks(6);
        var flight = default(Flight);
        await server.WaitPost(() =>
        {
            var body = ent.GetComponent<PhysicsComponent>(clear);
            var solved = physics.AwakeBodies.Contains((clear, body, ent.GetComponent<TransformComponent>(clear)));
            flight = flight with
            {
                Clear = transform.GetWorldPosition(clear),
                Velocity = physics.GetMapLinearVelocity(clear),
                LeftSolver = !solved,
            };
            server.System<ProjectileSystem>().UseFreeFlight = false;
        });
        await server.WaitRunTicks(14);

        await server.WaitPost(() =>
        {
            server.System<ProjectileSystem>().UseFreeFlight = freeFlight;
            flight = flight with
            {
                BackInSolver = physics.AwakeBodies.Contains((clear, ent.GetComponent<PhysicsComponent>(clear), ent.GetComponent<TransformComponent>(clear))),
                WallDamage = ent.GetComponent<DamageableComponent>(wall).TotalDamage.Float(),
                OwnWallDamage = ent.GetComponent<DamageableComponent>(ownWall).TotalDamage.Float(),
                Gone = !ent.EntityExists(hitting),
            };
            maps.DeleteMap(mapId);
            server.System<ProjectileSystem>().UseFreeFlight = true;
        });
        await server.WaitRunTicks(2);
        return flight;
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
    public async Task FreeFlightStillHitsShields()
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
        await server.WaitAssertion(() => Assert.That(ent.GetComponent<ProjectileComponent>(shot).FreeFlight, Is.True));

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

    [Test]
    public async Task ShortRaysMatchEngineRays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var ent = server.EntMan;
        var system = server.System<ProjectileSystem>();
        MapId mapId = default;
        EntityUid shot = default;

        await server.WaitPost(() =>
        {
            server.System<SharedMapSystem>().CreateMap(out mapId);
            var loader = server.System<MapLoaderSystem>();
            Assert.That(loader.TryLoadGrid(mapId, new ResPath("/Maps/_SCM/Shuttles/USSP/LedokolSCM.yml"), out _, rot: Angle.FromDegrees(37)));
            Assert.That(loader.TryLoadGrid(mapId, new ResPath("/Maps/_SCM/Shuttles/USSP/AkulaSCM.yml"), out _, offset: new Vector2(60, 10)));
            shot = ent.SpawnEntity("30mmBullet", new MapCoordinates(new Vector2(-400, 0), mapId));
            ent.GetComponent<ProjectileComponent>(shot).Weapon = shot;
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            var random = new Random(1);
            var stretches = new List<(MapCoordinates, Vector2, float)>();
            for (var i = 0; i < 6000; i++)
            {
                // Every tenth goes exactly along an axis, a special case of the ray math.
                var direction = i % 10 == 0 ? new Angle(random.Next(4) * Math.PI / 2).ToVec() : new Angle(random.NextDouble() * Math.Tau).ToVec();
                var start = new Vector2(random.NextSingle() * 160 - 60, random.NextSingle() * 120 - 60);
                stretches.Add((new MapCoordinates(start, mapId), direction, 1f + random.NextSingle() * 25f));
            }

            List<(EntityUid Entity, float Distance)>[] Find(bool shortRays, bool parallel)
            {
                server.System<ProjectileSystem>().UseShortRays = shortRays;
                server.System<ProjectileSystem>().UseParallelRays = parallel;
                return system.FindHits(shot, stretches);
            }

            var engine = Find(false, false);
            var hits = engine.Sum(x => x.Count);
            Assert.That(hits, Is.GreaterThan(1000));
            Assert.That(engine.Any(x => x.Count == 0), Is.True);
            TestContext.Out.WriteLine($"rays {engine.Length}, hits {hits}, empty {engine.Count(x => x.Count == 0)}");

            foreach (var parallel in new[] { false, true, true, true })
            {
                var found = Find(true, parallel);
                for (var i = 0; i < engine.Length; i++)
                {
                    Assert.That(found[i].Select(x => x.Distance), Is.Ordered, $"ray {i}");
                    // Entities at the same distance have no set order.
                    var expected = engine[i].OrderBy(x => x.Entity).ThenBy(x => x.Distance).ToList();
                    var actual = found[i].OrderBy(x => x.Entity).ThenBy(x => x.Distance).ToList();
                    Assert.That(actual.Select(x => x.Entity), Is.EqualTo(expected.Select(x => x.Entity)), $"ray {i}, parallel {parallel}");
                    for (var j = 0; j < expected.Count; j++)
                        Assert.That(actual[j].Distance, Is.EqualTo(expected[j].Distance).Within(0.001f), $"ray {i}, parallel {parallel}");
                }
            }
        });
        await pair.CleanReturnAsync();
    }

    // The center of the shot passes just above the wall, only its side can touch.
    // Whether it does depends on where the shot happens to be at each step, which must not change.
    [TestCase(180f)]
    [TestCase(320f)]
    [TestCase(600f)]
    public async Task GrazingShotsTouchTheSameWalls(float speed)
    {
        const int lanes = 60;
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var ent = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var physics = server.System<SharedPhysicsSystem>();

        async Task<bool[]> Graze(bool current)
        {
            var walls = new EntityUid[lanes];
            MapId mapId = default;
            await server.WaitPost(() =>
            {
                server.System<ProjectileSystem>().UseFreeFlight = current;
                server.System<ProjectileSystem>().UseShortRays = current;
                maps.CreateMap(out mapId);
                for (var i = 0; i < lanes; i++)
                {
                    var grid = maps.CreateGridEntity(mapId);
                    maps.SetTile(grid, Vector2i.Zero, new Tile(1));
                    server.System<SharedTransformSystem>().SetWorldPosition(grid, new Vector2(60, i * 10));
                    walls[i] = ent.SpawnEntity("WallReinforced", new EntityCoordinates(grid, 0.5f, 0.5f));

                    var shot = ent.SpawnEntity("30mmBullet", new MapCoordinates(new Vector2(i * 0.35f, i * 10 + 1.05f), mapId));
                    ent.GetComponent<ProjectileComponent>(shot).Weapon = shot;
                    physics.SetBodyStatus(shot, ent.GetComponent<PhysicsComponent>(shot), BodyStatus.InAir);
                    physics.SetLinearVelocity(shot, new Vector2(speed, 0));
                }
            });
            await server.WaitRunTicks(20);

            var touched = new bool[lanes];
            await server.WaitPost(() =>
            {
                for (var i = 0; i < lanes; i++)
                    touched[i] = ent.GetComponent<DamageableComponent>(walls[i]).TotalDamage > 0;

                maps.DeleteMap(mapId);
                server.System<ProjectileSystem>().UseFreeFlight = true;
                server.System<ProjectileSystem>().UseShortRays = true;
            });
            await server.WaitRunTicks(2);
            return touched;
        }

        var old = await Graze(false);
        var current = await Graze(true);
        TestContext.Out.WriteLine($"GRAZE {speed}: old {old.Count(x => x)} of {lanes}, new {current.Count(x => x)}");
        Assert.That(old, Does.Contain(true));
        Assert.That(old, Does.Contain(false));
        Assert.That(current, Is.EqualTo(old));
        await pair.CleanReturnAsync();
    }
}
