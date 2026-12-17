#nullable enable
using System.Linq;
using System.Numerics;
using Content.Client._LuaM.Vehicles.Dashboard;
using Content.Client.UserInterface.Systems.Alerts.Controls;
using Content.Client.UserInterface.Systems.Alerts.Widgets;
using Content.Shared._LuaM.Buckle;
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components; // LuaM
using Robust.Client.Graphics; // LuaM
using Robust.Shared.Audio.Components; // LuaM
using Content.Shared.Mind;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class VehicleClientTests
{
    [Test]
    public async Task HudFollowsSeatAndBuckleAlertShows()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var server = pair.Server;
        var client = pair.Client;
        var entMan = server.ResolveDependency<IEntityManager>();
        var clientEntMan = client.ResolveDependency<IEntityManager>();
        var clientUi = client.ResolveDependency<IUserInterfaceManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var seats = server.System<VehicleSeatsSystem>();

        var player = await PlaceRiderOnTestGrid(pair);
        EntityUid tank = default;
        await server.WaitAssertion(() =>
        {
            tank = entMan.SpawnEntity("LuaMVehicleTank", entMan.GetComponent<TransformComponent>(player).Coordinates);
            var slots = entMan.GetComponent<StrapSlotsComponent>(tank);
            slots.Requested[player] = 0;
            Assert.That(buckle.TryBuckle(player, player, tank), Is.True);
            slots.Requested.Remove(player);
        });

        await pair.RunTicksSync(10);

        // LuaM-start
        var netPlayer = entMan.GetNetEntity(player);
        var netTank = entMan.GetNetEntity(tank);
        await client.WaitAssertion(() =>
        {
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netTank)).Predict, Is.True);
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netPlayer)).Predict, Is.False);
            // LuaM-end
            var driver = Find<VehicleDashboard>(clientUi.ActiveScreen!);
            var gunner = Find<VehicleGunnerPanel>(clientUi.ActiveScreen!);
            Assert.That(driver, Is.Not.Null);
            Assert.That(gunner, Is.Not.Null);
            Assert.That(driver!.Visible, Is.True);
            Assert.That(gunner!.Visible, Is.False);
            Assert.That(driver.Title, Is.Not.Empty);

            var alerts = Find<AlertsUI>(clientUi.ActiveScreen!);
            Assert.That(alerts, Is.Not.Null);
            var ids = alerts!.AlertContainer.Children.OfType<AlertControl>().Select(c => c.Alert.ID).ToArray();
            Assert.That(ids, Does.Contain("Buckled"));
        });

        await server.WaitAssertion(() =>
        {
            // LuaM-start
            seats.RequestSwitchSeat((tank, entMan.GetComponent<VehicleSeatsComponent>(tank)), player, 1);
            var engine = entMan.GetComponent<VehicleEngineComponent>(tank);
            Assert.That(engine.Exiting, Is.EqualTo(player));
            server.System<VehicleEngineSystem>().TryStart(tank);
            Assert.That(engine.EngineOn, Is.False);
            Assert.That(engine.ExitSeat, Is.EqualTo(1));
        });

        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate * 3);
        await server.WaitAssertion(() =>
        {
            var engine = entMan.GetComponent<VehicleEngineComponent>(tank);
            Assert.That(engine.Exiting, Is.Null);
            Assert.That(engine.ExitSeat, Is.Null);
            // LuaM-end
            Assert.That(entMan.GetComponent<VehicleOccupantComponent>(player).Role, Is.EqualTo(VehicleSeatRole.Gunner));
        });

        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            var driver = Find<VehicleDashboard>(clientUi.ActiveScreen!);
            var gunner = Find<VehicleGunnerPanel>(clientUi.ActiveScreen!);
            Assert.That(driver!.Visible, Is.False);
            Assert.That(gunner!.Visible, Is.True);
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netTank)).Predict, Is.False); // LuaM
            Assert.That(gunner.Shells, Has.Count.EqualTo(3));
            Assert.That(gunner.Ammo, Is.GreaterThan(0));
        });

        await server.WaitAssertion(() => buckle.Unbuckle(player, player));
        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            Assert.That(Find<VehicleDashboard>(clientUi.ActiveScreen!)!.Visible, Is.False);
            Assert.That(Find<VehicleGunnerPanel>(clientUi.ActiveScreen!)!.Visible, Is.False);
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netPlayer)).Predict, Is.True); // LuaM
        });

        await server.WaitPost(() => entMan.DeleteEntity(tank));
        await pair.CleanReturnAsync();
    }

    // LuaM-start
    [Test]
    public async Task DriverStaysAboardAcrossDockAndImpact()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var server = pair.Server;
        var client = pair.Client;
        var player = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var maps = server.System<SharedMapSystem>();
        var entities = server.EntMan;
        EntityUid bus = default;
        EntityUid vehicle = default;

        await server.WaitAssertion(() =>
        {
            // Пол соседнего грида начинается ровно у края площадки, его локальный ноль далеко.
            var other = maps.CreateGridEntity(map.MapId);
            bus = other.Owner;
            server.System<SharedTransformSystem>().SetWorldPosition(bus, new Vector2(80f, 0f));
            for (var x = -83; x <= -76; x++)
            {
                for (var y = -8; y <= -4; y++)
                    maps.SetTile(bus, other.Comp, new Vector2i(x, y), map.Tile.Tile);

                entities.SpawnEntity("WallSolid", new EntityCoordinates(bus, x + 0.5f, -6.5f));
            }

            var gravity = entities.EnsureComponent<Content.Shared.Gravity.GravityComponent>(bus);
            gravity.Enabled = gravity.Inherent = true;
            entities.Dirty(bus, gravity);
            vehicle = entities.SpawnEntity("LuaMVehicleHumvee", entities.GetComponent<TransformComponent>(player).Coordinates);
            var slots = entities.GetComponent<StrapSlotsComponent>(vehicle);
            slots.Requested[player] = 0;
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(player, player, vehicle), Is.True);
            slots.Requested.Remove(player);
        });

        await pair.RunTicksSync(10);
        var netVehicle = entities.GetNetEntity(vehicle);
        var netDriver = entities.GetNetEntity(player);
        var netBus = entities.GetNetEntity(bus);
        await server.WaitPost(() =>
        {
            server.System<SharedTransformSystem>().SetLocalRotation(vehicle, Angle.FromDegrees(20));
            var mover = entities.GetComponent<GridVehicleMoverComponent>(vehicle);
            mover.CurrentSpeed = 15f;
            mover.DriftDegrees = 20f;
            entities.Dirty(vehicle, mover);
        });

        var ui = client.ResolveDependency<IUserInterfaceManager>();
        var transforms = client.System<SharedTransformSystem>();
        var ticks = server.ResolveDependency<IGameTiming>().TickRate;
        for (var tick = 0; tick < ticks; tick++)
        {
            await pair.RunTicksSync(1);
            await client.WaitAssertion(() =>
            {
                var car = client.EntMan.GetEntity(netVehicle);
                var rider = client.EntMan.GetEntity(netDriver);
                Assert.That(transforms.GetWorldPosition(car).Length(), Is.LessThan(10f), $"tick {tick}");
                Assert.That(client.EntMan.GetComponent<TransformComponent>(rider).ParentUid, Is.EqualTo(car));
                Assert.That(Find<VehicleDashboard>(ui.ActiveScreen!)!.Visible, Is.True);
            });
        }

        await client.WaitAssertion(() =>
        {
            var car = client.EntMan.GetEntity(netVehicle);
            Assert.That(client.EntMan.GetComponent<TransformComponent>(car).ParentUid, Is.EqualTo(client.EntMan.GetEntity(netBus)));
            Assert.That(client.EntMan.GetComponent<GridVehicleMoverComponent>(car).CurrentSpeed, Is.Zero);
        });
        await server.WaitPost(() => entities.DeleteEntity(vehicle));
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task MotorcycleRiderSitsOnTopWithDirectionalLayers()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var server = pair.Server;
        var client = pair.Client;
        var entMan = server.ResolveDependency<IEntityManager>();
        var clientEntMan = client.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var xforms = server.System<SharedTransformSystem>();

        EntityUid player = default;
        EntityUid bike = default;
        var baseline = Vector2.Zero;
        player = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        await pair.RunTicksSync(30);
        var netPlayerEarly = entMan.GetNetEntity(player);
        await client.WaitPost(() => baseline = clientEntMan.GetComponent<SpriteComponent>(clientEntMan.GetEntity(netPlayerEarly)).Offset);

        await server.WaitAssertion(() =>
        {
            bike = entMan.SpawnEntity("VehicleLuaMMotorcycle", entMan.GetComponent<TransformComponent>(player).Coordinates);
            xforms.SetLocalRotation(bike, Direction.East.ToAngle());
            var slots = entMan.GetComponent<StrapSlotsComponent>(bike);
            slots.Requested[player] = 0;
            Assert.That(buckle.TryBuckle(player, player, bike), Is.True);
            slots.Requested.Remove(player);
        });

        await pair.RunTicksSync(10);

        var netBike = entMan.GetNetEntity(bike);
        var netPlayer = entMan.GetNetEntity(player);
        await client.WaitAssertion(() =>
        {
            var bikeSprite = clientEntMan.GetComponent<SpriteComponent>(clientEntMan.GetEntity(netBike));
            var riderSprite = clientEntMan.GetComponent<SpriteComponent>(clientEntMan.GetEntity(netPlayer));
            var riderDepth = riderSprite.DrawDepth;
            Assert.That(bikeSprite.DrawDepth, Is.LessThan(riderDepth), "side view: rider is drawn over the bike");
            Assert.That(riderSprite.Offset.Y - baseline.Y, Is.GreaterThan(0.1f), "rider sits on the saddle, not inside the bike");
        });

        await server.WaitPost(() => xforms.SetLocalRotation(bike, Direction.South.ToAngle()));
        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            var bikeSprite = clientEntMan.GetComponent<SpriteComponent>(clientEntMan.GetEntity(netBike));
            var riderSprite = clientEntMan.GetComponent<SpriteComponent>(clientEntMan.GetEntity(netPlayer));
            Assert.That(bikeSprite.DrawDepth, Is.GreaterThan(riderSprite.DrawDepth), "front view: the bike covers the rider");
            Assert.That(riderSprite.Offset.Y - baseline.Y, Is.GreaterThan(0.1f));
        });

        await server.WaitAssertion(() => buckle.Unbuckle(player, player));
        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate * 4);

        await client.WaitAssertion(() =>
        {
            var riderSprite = clientEntMan.GetComponent<SpriteComponent>(clientEntMan.GetEntity(netPlayer));
            var rider = clientEntMan.GetEntity(netPlayer);
            var z = clientEntMan.TryGetComponent<Content.Shared._CE.ZLevels.Core.Components.CEZPhysicsComponent>(rider, out var zPhys)
                ? $"z {zPhys.LocalPosition}, default {zPhys.SpriteOffsetDefault}"
                : "no z";
            Assert.That(riderSprite.Offset.Y, Is.LessThan(0.08f), $"seat shift is gone after getting off (now {riderSprite.Offset}, {z})");
        });

        await server.WaitPost(() => entMan.DeleteEntity(bike));
        await pair.CleanReturnAsync();
    }

    // LuaM-start
    // LuaM-start
    [Test]
    public async Task BuggyKeepsDriverOnSeatThroughTurnsAndPrediction()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var buckle = server.System<SharedBuckleSystem>();
        var entities = client.EntMan;
        var transforms = client.System<SharedTransformSystem>();
        var eye = client.ResolveDependency<IEyeManager>();
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        await pair.RunTicksSync(15);
        var netDriver = server.EntMan.GetNetEntity(driver);
        var original = Vector2.Zero;
        var rotation = Angle.Zero;
        await client.WaitPost(() =>
        {
            var sprite = entities.GetComponent<SpriteComponent>(entities.GetEntity(netDriver));
            original = sprite.Offset;
            rotation = sprite.Rotation;
        });

        EntityUid buggy = default;
        await server.WaitAssertion(() =>
        {
            buggy = server.EntMan.SpawnEntity("LuaMVehicleBuggy", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            server.EntMan.SpawnEntity("RailingCornerSmall", new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            Assert.That(buckle.TryBuckle(driver, driver, buggy), Is.True);
        });

        await pair.RunTicksSync(12);
        var netCar = server.EntMan.GetNetEntity(buggy);
        var serverTransforms = server.System<SharedTransformSystem>();
        var speed = 2f;
        var start = Vector2.Zero;
        foreach (var degrees in new[] { -13, 35, 67, 117, 163, 205, 292, 347 })
        {
            await server.WaitPost(() =>
            {
                start = serverTransforms.GetWorldPosition(buggy);
                serverTransforms.SetLocalRotation(buggy, Angle.FromDegrees(degrees));
                var mover = server.EntMan.GetComponent<GridVehicleMoverComponent>(buggy);
                mover.CurrentSpeed = speed;
                server.EntMan.Dirty(buggy, mover);
            });

            await pair.RunTicksSync(8);
            await server.WaitAssertion(() =>
            {
                var travel = serverTransforms.GetWorldPosition(buggy) - start;
                Assert.That(Vector2.Dot(travel, Angle.FromDegrees(degrees).ToWorldVec()) * speed, Is.Positive);
                var rider = server.EntMan.GetComponent<TransformComponent>(driver);
                Assert.That(rider.ParentUid, Is.EqualTo(buggy));
                Assert.That(rider.LocalPosition, Is.EqualTo(server.EntMan.GetComponent<StrapSlotsComponent>(buggy).Offsets[0]));
            });
            speed = -speed;
            await client.WaitAssertion(() =>
            {
                var car = entities.GetEntity(netCar);
                var rider = entities.GetEntity(netDriver);
                var slots = entities.GetComponent<StrapSlotsComponent>(car);
                var xform = entities.GetComponent<TransformComponent>(rider);
                Assert.That(xform.ParentUid, Is.EqualTo(car));
                Assert.That(xform.LocalPosition, Is.EqualTo(slots.Offsets[0]));
                // Случайная клиентская высадка без подтверждения сервера.
                client.System<SharedBuckleSystem>().Unbuckle(rider, null);
                // Воспроизводим и маленький сдвиг, и попадание в соседнее кресло.
                transforms.SetLocalPositionNoLerp(rider, slots.Offsets[0] + new Vector2(0.06f, 0f));
                Assert.That(xform.LocalPosition, Is.EqualTo(slots.Offsets[0]));
                transforms.SetLocalPositionNoLerp(rider, slots.Offsets[1]);
                transforms.SetLocalRotationNoLerp(rider, Angle.FromDegrees(50));
                transforms.SetLocalPositionNoLerp(rider, new Vector2(1f, 1f));
                Assert.That(xform.ParentUid, Is.EqualTo(car));
                Assert.That(xform.LocalPosition, Is.EqualTo(slots.Offsets[0]));
                Assert.That(xform.LocalRotation, Is.EqualTo(Angle.Zero));
                Assert.That(entities.GetComponent<VehicleOccupantComponent>(rider).Seat, Is.Zero);
                Assert.That(entities.GetComponent<BuckleComponent>(rider).BuckledTo, Is.EqualTo(car));
                Assert.That(Find<VehicleDashboard>(ui.ActiveScreen!)!.Visible, Is.True);

                var sprite = entities.GetComponent<SpriteComponent>(rider);
                var (pos, world) = transforms.GetWorldPositionRotation(car);
                var camera = eye.CurrentEye.Rotation;
                var dir = VehicleTurretSystem.GetSpriteDirection(world + camera, SpriteComponent.DirectionBias);
                var seat = entities.GetComponent<VehicleRiderVisualsComponent>(car).SeatOffsets[dir][0];
                Assert.That(sprite.EnableDirectionOverride, Is.True);
                Assert.That(sprite.DirectionOverride, Is.EqualTo(dir));
                Assert.That(sprite.NoRotation, Is.True);
                var tilt = world + camera - dir.ToAngle();
                Assert.That(Math.Abs(Angle.ShortestDistance(sprite.Rotation, tilt + rotation).Degrees), Is.LessThan(0.05));
                var expected = pos + (world - dir.ToAngle()).RotateVec(seat / 32f + original);
                var actual = transforms.GetWorldPosition(rider) + (-camera).RotateVec(sprite.Offset);
                Assert.That(Vector2.Distance(actual, expected), Is.LessThan(0.005f));
                var sounds = entities.EntityQueryEnumerator<AudioComponent>();
                while (sounds.MoveNext(out _, out var sound))
                {
                    Assert.That(sound.FileName, Does.Not.EndWith("vehicle_door_close.ogg"));
                }
            });
        }

        await client.WaitAssertion(() =>
        {
            var car = entities.GetEntity(netCar);
            var rider = entities.GetEntity(netDriver);
            var engine = entities.GetComponent<VehicleEngineComponent>(car);
            Assert.That(engine.EngineOn, Is.True);
            Assert.That(client.System<SharedBuckleSystem>().TryUnbuckle(rider, rider), Is.False);
            Assert.That(engine.EngineOn, Is.True);
            Assert.That(engine.Exiting, Is.Null);
        });
        await server.WaitPost(() => buckle.Unbuckle(driver, driver));
        await pair.RunTicksSync(12);
        await client.WaitAssertion(() =>
        {
            var rider = entities.GetEntity(netDriver);
            var sprite = entities.GetComponent<SpriteComponent>(rider);
            Assert.That(sprite.EnableDirectionOverride, Is.False);
            Assert.That(sprite.Rotation, Is.EqualTo(rotation));
            Assert.That(entities.HasComponent<VehicleOccupantComponent>(rider), Is.False);
        });
        await server.WaitPost(() => server.EntMan.DeleteEntity(buggy));
        await pair.CleanReturnAsync();
    }

    // LuaM-end

    // LuaM-start
    [Test]
    public async Task VehicleZoomReplicatesObstacleBeyondNormalView()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var cfg = server.CfgMan;
        var originalPvs = cfg.GetCVar(Robust.Shared.CVars.NetPVS);
        var originalRange = cfg.GetCVar(Robust.Shared.CVars.NetMaxUpdateRange);
        var originalPriority = cfg.GetCVar(Robust.Shared.CVars.NetPvsPriorityRange);
        NetEntity obstacle = default;
        try
        {
            await server.WaitPost(() =>
            {
                cfg.SetCVar(Robust.Shared.CVars.NetMaxUpdateRange, 25f);
                cfg.SetCVar(Robust.Shared.CVars.NetPvsPriorityRange, 25f);
                cfg.SetCVar(Robust.Shared.CVars.NetPVS, true);
                for (var x = 4; x <= 20; x++)
                    server.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, 0), map.Tile.Tile);

                var wall = server.EntMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 19.5f, 0.5f));
                obstacle = server.EntMan.GetNetEntity(wall);
            });
            await pair.RunTicksSync(15);
            await client.WaitAssertion(() => Assert.That(client.EntMan.TryGetEntity(obstacle, out _), Is.False));

            await server.WaitAssertion(() =>
            {
                var car = server.EntMan.SpawnEntity("LuaMVehicleBuggy", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
                Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car), Is.True);
                var camera = server.System<Content.Shared.Movement.Systems.SharedContentEyeSystem>();
                camera.ResetZoom(driver);
                camera.SetZoom(driver, new Vector2(1.5f));
            });
            await pair.RunTicksSync(15);
            await client.WaitAssertion(() =>
            {
                Assert.That(client.EntMan.TryGetEntity(obstacle, out var uid), Is.True);
                Assert.That(client.EntMan.GetComponent<MetaDataComponent>(uid!.Value).EntityPrototype?.ID, Is.EqualTo("WallSolid"));
            });
        }
        finally
        {
            await server.WaitPost(() =>
            {
                cfg.SetCVar(Robust.Shared.CVars.NetPVS, originalPvs);
                cfg.SetCVar(Robust.Shared.CVars.NetMaxUpdateRange, originalRange);
                cfg.SetCVar(Robust.Shared.CVars.NetPvsPriorityRange, originalPriority);
            });
        }

        await pair.CleanReturnAsync();
    }

    [TestCase("LuaMVehicleTank")]
    [TestCase("LuaMVehicleTankSyndicate")]
    public async Task TankHeadlightsFollowSpotlight(string proto)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var player = await PlaceRiderOnTestGrid(pair);
        EntityUid tank = default;
        await server.WaitPost(() =>
        {
            var coords = server.EntMan.GetComponent<TransformComponent>(player).Coordinates;
            tank = server.EntMan.SpawnEntity(proto, coords.Offset(new Vector2(1.5f, 0f)));
        });
        var net = server.EntMan.GetNetEntity(tank);
        foreach (var enabled in new[] { true, false })
        {
            await server.WaitPost(() =>
            {
                var light = server.EntMan.GetComponent<VehicleSpotlightComponent>(tank);
                light.Enabled = enabled;
                server.EntMan.Dirty(tank, light);
            });
            await pair.RunTicksSync(10);
            await client.WaitAssertion(() =>
            {
                var uid = client.EntMan.GetEntity(net);
                var sprite = client.EntMan.GetComponent<SpriteComponent>(uid);
                Assert.That(client.System<SpriteSystem>().TryGetLayer((uid, sprite), "headlights", out var layer, false), Is.True);
                Assert.That(layer!.Visible, Is.EqualTo(enabled));
            });
        }
        await server.WaitPost(() => server.EntMan.DeleteEntity(tank));
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task BuggyHeadlightsFollowReplicatedSpotlight()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var player = await PlaceRiderOnTestGrid(pair);
        EntityUid buggy = default;
        await server.WaitPost(() =>
        {
            var coords = server.EntMan.GetComponent<TransformComponent>(player).Coordinates;
            buggy = server.EntMan.SpawnEntity("LuaMVehicleBuggy", coords.Offset(Vector2.UnitX));
        });

        foreach (var enabled in new[] { true, false, true })
        {
            await server.WaitPost(() =>
            {
                var light = server.EntMan.GetComponent<VehicleSpotlightComponent>(buggy);
                light.Enabled = enabled;
                server.EntMan.Dirty(buggy, light);
            });
            await pair.RunTicksSync(10);

            var netBuggy = server.EntMan.GetNetEntity(buggy);
            await client.WaitAssertion(() =>
            {
                var vehicle = client.EntMan.GetEntity(netBuggy);
                var sprites = client.System<SpriteSystem>();
                using var children = client.EntMan.GetComponent<TransformComponent>(vehicle).ChildEnumerator;
                while (children.MoveNext(out var child))
                {
                    if (!client.EntMan.TryGetComponent<SpriteComponent>(child, out var sprite) ||
                        !sprites.TryGetLayer((child, sprite), "headlights", out var layer, false))
                        continue;

                    Assert.That(layer.Visible, Is.EqualTo(enabled));
                    return;
                }

                Assert.Fail("Buggy overlay has no headlights layer.");
            });
        }

        await server.WaitPost(() => server.EntMan.DeleteEntity(buggy));
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [TestCase("VehicleLuaMMotorcycle")]
    [TestCase("VehicleLuaMHoverbike")]
    [TestCase("VehicleLuaMATV")]
    [TestCase("VehicleLuaMJanicart")]
    public async Task SmallVehicleSpritesKeepCardinalFrames(string proto)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        var entMan = client.ResolveDependency<IEntityManager>();

        await client.WaitAssertion(() =>
        {
            var sprites = entMan.System<SpriteSystem>();
            var vehicle = entMan.SpawnEntity(proto, MapCoordinates.Nullspace);
            var sprite = entMan.GetComponent<SpriteComponent>(vehicle);
            Assert.DoesNotThrow(() => sprites.GetLocalBounds((vehicle, sprite)));
            Assert.That(sprite.NoRotation, Is.True);
            Assert.That(sprite.SnapCardinals, Is.False);
            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HoverVehicleIsPredictedForLocalDriver()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var server = pair.Server;
        var client = pair.Client;
        var entMan = server.ResolveDependency<IEntityManager>();
        var clientEntMan = client.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();

        var player = await PlaceRiderOnTestGrid(pair);
        EntityUid bike = default;
        NetEntity netBike = default;
        await server.WaitAssertion(() =>
        {
            bike = entMan.SpawnEntity("VehicleLuaMHoverbike", entMan.GetComponent<TransformComponent>(player).Coordinates);
            netBike = entMan.GetNetEntity(bike);
            var slots = entMan.GetComponent<StrapSlotsComponent>(bike);
            slots.Requested[player] = 0;
            Assert.That(buckle.TryBuckle(player, player, bike), Is.True);
            slots.Requested.Remove(player);
        });

        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            var clientBike = clientEntMan.GetEntity(netBike);
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientBike).Predict, Is.True);
        });

        await server.WaitAssertion(() => buckle.Unbuckle(player, player));
        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate * 3);

        await client.WaitAssertion(() =>
        {
            var clientBike = clientEntMan.GetEntity(netBike);
            Assert.That(clientEntMan.GetComponent<VehicleSeatsComponent>(clientBike).Driver, Is.Null);
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientBike).Predict, Is.False);
        });

        await server.WaitPost(() => entMan.DeleteEntity(bike));
        await pair.CleanReturnAsync();
    }

    internal static async Task<EntityUid> PlaceRiderOnTestGrid(Content.IntegrationTests.Pair.TestPair pair)
    {
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var maps = server.System<SharedMapSystem>();
        var minds = server.System<SharedMindSystem>();
        EntityUid rider = default;
        await server.WaitPost(() =>
        {
            for (var x = -3; x <= 3; x++)
            for (var y = -3; y <= 3; y++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            var gravity = entities.EnsureComponent<Content.Shared.Gravity.GravityComponent>(map.Grid);
            gravity.Enabled = true;
            gravity.Inherent = true;
            entities.Dirty(map.Grid, gravity);

            // -- Сущность игрока в пуле может остаться призраком или с камерой, повёрнутой под прежний грид
            var session = server.ResolveDependency<IPlayerManager>().Sessions.Single();
            rider = entities.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            Assert.That(minds.TryGetMind(session.UserId, out var mindId, out var mind), Is.True);
            minds.TransferTo(mindId!.Value, rider, mind: mind);
        });
        return rider;
    }

    private static T? Find<T>(Control control) where T : Control
    {
        if (control is T found)
            return found;

        foreach (var child in control.Children)
        {
            if (Find<T>(child) is { } result)
                return result;
        }

        return null;
    }
}
