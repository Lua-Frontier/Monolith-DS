#nullable enable
using System.Linq;
using System.Numerics;
using Content.Client._SCM.Vehicles; // SCM
using Content.Client._SCM.Vehicles.Dashboard;
using Content.Client.Effects; // SCM
using Content.Client.UserInterface.Systems.Alerts.Controls;
using Content.Client.UserInterface.Systems.Alerts.Widgets;
using Content.Shared._SCM.Buckle;
using Content.Shared._Mono.PersonalShield; // SCM
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared._WG.Liquids; // SCM
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components; // SCM
using Robust.Client.Graphics; // SCM
using Robust.Shared.Audio.Components; // SCM
using Content.Shared.Mind;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Projectiles; // SCM
using Content.Shared.Tiles;
using Content.Shared.Weapons.Ranged.Systems; // SCM
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Input; // SCM
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class VehicleClientTests
{
    [TestCase("SCMVehicleTank", 0f)]
    [TestCase("SCMVehicleTankLongstreet", 600f)]
    public async Task HudFollowsSeatAndBuckleAlertShows(string proto, float shieldCapacity)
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
            tank = entMan.SpawnEntity(proto, entMan.GetComponent<TransformComponent>(player).Coordinates);
            var slots = entMan.GetComponent<StrapSlotsComponent>(tank);
            slots.Requested[player] = 0;
            Assert.That(buckle.TryBuckle(player, player, tank), Is.True);
            slots.Requested.Remove(player);
        });

        await pair.RunTicksSync(10);

        // SCM-start
        var netPlayer = entMan.GetNetEntity(player);
        var netTank = entMan.GetNetEntity(tank);
        VehicleDashboard panel = default!;
        await client.WaitAssertion(() =>
        {
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netTank)).Predict, Is.True);
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netPlayer)).Predict, Is.False);
            // SCM-end
            var driver = Find<VehicleDashboard>(clientUi.ActiveScreen!);
            var gunner = Find<VehicleGunnerPanel>(clientUi.ActiveScreen!);
            Assert.That(driver, Is.Not.Null);
            Assert.That(gunner, Is.Not.Null);
            Assert.That(driver!.Visible, Is.True);
            Assert.That(gunner!.Visible, Is.False);
            Assert.That(driver.Title, Is.Not.Empty);
            panel = driver; // SCM
            Assert.That(panel.ShieldCapacity, Is.EqualTo(shieldCapacity));
            Assert.That(panel.ShieldCharge, Is.EqualTo(shieldCapacity));

            // SCM-start
            var hud = clientUi.GetUIController<VehicleDashboardUIController>();
            if (shieldCapacity == 0f)
            {
                // Та же панель могла остаться от машины с активным щитом.
                panel.ShieldCapacity = panel.ShieldCharge = 600f;
                panel.ShieldUp = true;
                hud.FrameUpdate(new FrameEventArgs(1f / 60f));
                Assert.That(panel.ShieldCapacity, Is.Zero);
                Assert.That(panel.ShieldCharge, Is.Zero);
                Assert.That(panel.ShieldUp, Is.False);
            }

            var hull = clientEntMan.GetEntity(netTank);
            if (clientEntMan.HasComponent<HoverVehicleComponent>(hull))
            {
                var mover = clientEntMan.GetComponent<GridVehicleMoverComponent>(hull);
                var physics = client.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>();
                var forward = client.System<SharedTransformSystem>().GetWorldRotation(hull).ToWorldVec();
                var floating = mover.Floating;
                var velocity = clientEntMan.GetComponent<PhysicsComponent>(hull).LinearVelocity;
                mover.Floating = true;
                foreach (var (speed, gear) in new[] { (-2f, "R"), (0f, "N"), (2f, "D") })
                {
                    physics.SetLinearVelocity(hull, forward * speed);
                    hud.FrameUpdate(new FrameEventArgs(1f / 60f));
                    Assert.That(panel.Gear, Is.EqualTo(gear));
                }
                physics.SetLinearVelocity(hull, velocity);
                mover.Floating = floating;
            }
            // SCM-end

            var alerts = Find<AlertsUI>(clientUi.ActiveScreen!);
            Assert.That(alerts, Is.Not.Null);
            var ids = alerts!.AlertContainer.Children.OfType<AlertControl>().Select(c => c.Alert.ID).ToArray();
            Assert.That(ids, Does.Contain("Buckled"));
        });

        // SCM-start
        var cfg = client.CfgMan;
        var oldScale = cfg.GetCVar(Robust.Shared.CVars.DisplayUIScale);
        var autoScale = cfg.GetCVar(Robust.Shared.CVars.ResAutoScaleEnabled);
        async Task ClickSlider(float x, BoundKeyState state)
        {
            var point = new Vector2(x, 31f);
            var pixel = (panel.GlobalPosition + point) * panel.UIScale;
            await client.DoGuiEvent(panel, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, state,
                new ScreenCoordinates(pixel, WindowId.Main), true, point, pixel - panel.GlobalPixelPosition));
        }

        try
        {
            await client.WaitPost(() => cfg.SetCVar(Robust.Shared.CVars.ResAutoScaleEnabled, false));
            foreach (var scale in new[] { 1f, 1.25f, 1.5f })
            {
                await client.WaitPost(() => cfg.SetCVar(Robust.Shared.CVars.DisplayUIScale, scale));
                await ClickSlider(210f, BoundKeyState.Down);
                Assert.That(panel.UIScale, Is.EqualTo(scale));
                Assert.That(panel.DraggingLimit, Is.True);
                Assert.That(panel.SpeedLimit, Is.EqualTo(0.55f).Within(0.02f));
                await ClickSlider(210f, BoundKeyState.Up);
                await ClickSlider(312f, BoundKeyState.Down);
                Assert.That(panel.SpeedLimit, Is.EqualTo(1f));
                await ClickSlider(312f, BoundKeyState.Up);
            }
        }
        finally
        {
            await client.WaitPost(() =>
            {
                cfg.SetCVar(Robust.Shared.CVars.ResAutoScaleEnabled, autoScale);
                cfg.SetCVar(Robust.Shared.CVars.DisplayUIScale, oldScale);
            });
        }

        // Кнопка всё ещё зажата, когда водитель пересаживается к орудию.
        await ClickSlider(210f, BoundKeyState.Down);
        Assert.That(panel.DraggingLimit, Is.True);
        // SCM-end

        await server.WaitAssertion(() =>
        {
            // SCM-start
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
            // SCM-end
            Assert.That(entMan.GetComponent<VehicleOccupantComponent>(player).Role, Is.EqualTo(VehicleSeatRole.Gunner));
        });

        // SCM-start
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
            Assert.That(Find<VehicleGunnerPanel>(clientUi.ActiveScreen!)!.Visible, Is.False));
        await server.WaitPost(() => entMan.EventBus.RaiseLocalEvent(tank, new VehicleTurretControlActionEvent { Performer = player }));
        // SCM-end

        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            var driver = Find<VehicleDashboard>(clientUi.ActiveScreen!);
            var gunner = Find<VehicleGunnerPanel>(clientUi.ActiveScreen!);
            Assert.That(driver!.Visible, Is.False);
            Assert.That(driver.DraggingLimit, Is.False); // SCM
            Assert.That(gunner!.Visible, Is.True);
            Assert.That(gunner.Title, Is.EqualTo(panel.Title)); // SCM
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netTank)).Predict, Is.False); // SCM
            Assert.That(gunner.Shells, Has.Count.EqualTo(3));
            Assert.That(gunner.Ammo, Is.GreaterThan(0));
        });

        await server.WaitAssertion(() => buckle.Unbuckle(player, player));
        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            Assert.That(Find<VehicleDashboard>(clientUi.ActiveScreen!)!.Visible, Is.False);
            Assert.That(Find<VehicleGunnerPanel>(clientUi.ActiveScreen!)!.Visible, Is.False);
            Assert.That(clientEntMan.GetComponent<PhysicsComponent>(clientEntMan.GetEntity(netPlayer)).Predict, Is.True); // SCM
        });

        await server.WaitPost(() => entMan.DeleteEntity(tank));
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [TestCase("FloraRockSolid", 6f, 8f)]
    [TestCase("FloraTree", 6f, 8f)]
    [TestCase("FloraTreeLarge", 0f, 0f)]
    [TestCase("WindowReinforcedDirectional", 0f, 0f)]
    [TestCase("RMCStreetlight", 7.6f, 9.6f)]
    [TestCase("AU14PropTrafficDirector1", 7.6f, 9.6f)]
    [TestCase("N14WindowStoreMiddleVertical", 7.6f, 9.6f)]
    [TestCase("WallSolid", 13.5f, 14f)]
    [TestCase("VehicleSCMMotorcycle", 0f, 0f)]
    [TestCase("MobHuman", 12f, 12.5f)]
    [TestCase("Table", 13f, 14f)]
    [TestCase("SCMVehicleHumvee", 0f, 0f)]
    public async Task DriverPredictsRamBeforeServerResponse(string prototype, float minSpeed, float maxSpeed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var entities = server.EntMan;
        var pushing = prototype == "SCMVehicleHumvee";
        var grazing = prototype == "WallSolid";
        var obstacleY = pushing ? -1.97f : -2.5f;
        EntityUid car = default;
        EntityUid obstacle = default;
        await server.WaitAssertion(() =>
        {
            // Угол Sport перекрывает край стены на 0,072 тайла. До контакта проходят два сетевых тика.
            car = entities.SpawnEntity(pushing ? "SCMVehicleHumvee" : "SCMVehicleSport",
                new EntityCoordinates(map.Grid, grazing ? 0.39f : 0.5f, grazing ? 0.7f : 0.5f));
            obstacle = entities.SpawnEntity(prototype, new EntityCoordinates(map.Grid, grazing ? 1.5f : 0.5f, obstacleY));
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));
        });

        await pair.RunTicksSync(12);
        var netCar = entities.GetNetEntity(car);
        var netObstacle = entities.GetNetEntity(obstacle);
        await server.WaitPost(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            // Большое дерево ломается от урона ниже порога сквозного сноса.
            mover.CurrentSpeed = pushing ? 1.5f : prototype == "FloraTreeLarge" ? 10f : 16f;
            entities.Dirty(car, mover);
        });

        // Оставляем клиент без новых состояний сервера на время контакта.
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() => Assert.That(entities.EntityExists(obstacle)));
        var predictedSpeed = 0f;
        var predictedPosition = Vector2.Zero;
        var pushedY = obstacleY;
        var slowUntil = TimeSpan.Zero;
        await client.WaitRunTicks(4);
        await client.WaitAssertion(() =>
        {
            var uid = client.EntMan.GetEntity(netCar);
            var mover = client.EntMan.GetComponent<GridVehicleMoverComponent>(uid);
            predictedSpeed = mover.CurrentSpeed;
            Assert.That(predictedSpeed, Is.InRange(minSpeed, maxSpeed));
            if (prototype is "FloraTreeLarge" or "WindowReinforcedDirectional")
            {
                Assert.That(!client.EntMan.TryGetEntity(netObstacle, out var target) ||
                    client.EntMan.GetComponent<TransformComponent>(target.Value).MapID == MapId.Nullspace, Is.True);
            }

            // Во время интерполяции LocalPosition ещё показывает начало шага водителя.
            var xform = client.EntMan.GetComponent<TransformComponent>(uid);
            predictedPosition = xform.ActivelyLerping && xform.PredictedLerp && xform.LerpParent == xform.ParentUid
                ? xform.NextPosition ?? xform.LocalPosition
                : xform.LocalPosition;
            if (pushing)
            {
                pushedY = client.EntMan.GetComponent<TransformComponent>(client.EntMan.GetEntity(netObstacle)).LocalPosition.Y;
                Assert.That(pushedY, Is.LessThan(obstacleY - 0.01f));
            }
            if (prototype == "Table")
            {
                slowUntil = client.EntMan.GetComponent<VehicleRamContactsComponent>(uid).SmashSlowUntil;
                Assert.That(slowUntil, Is.GreaterThan(client.ResolveDependency<IGameTiming>().CurTime));
            }
        });

        // За первый синхронный тик клиент ещё не получил скорость. Сравниваем обе стороны после пяти тиков хода.
        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            if (pushing)
                Assert.That(entities.GetComponent<TransformComponent>(obstacle).LocalPosition.Y, Is.EqualTo(pushedY).Within(0.005f));
            else if (grazing)
            {
                Assert.That(predictedPosition.X, Is.InRange(0.18f, 0.32f));
                Assert.That(predictedPosition.Y, Is.LessThan(-0.9f));
                Assert.That(entities.GetComponent<DamageableComponent>(obstacle).TotalDamage.Float(), Is.Zero);
            }
            else if (prototype == "VehicleSCMMotorcycle")
                Assert.That(entities.GetComponent<TransformComponent>(obstacle).LocalPosition.Y, Is.LessThan(obstacleY));
            else if (prototype != "MobHuman")
                Assert.That(entities.EntityExists(obstacle), Is.False);
            if (prototype == "Table")
                Assert.That(entities.GetComponent<VehicleRamContactsComponent>(car).SmashSlowUntil, Is.EqualTo(slowUntil));

            Assert.That(entities.GetComponent<GridVehicleMoverComponent>(car).CurrentSpeed, Is.EqualTo(predictedSpeed).Within(0.01f));
            var position = entities.GetComponent<TransformComponent>(car).LocalPosition;
            Assert.That(Vector2.Distance(position, predictedPosition), Is.LessThan(0.01f));
        });

        // Доставляем задержанные состояния и даём клиенту переиграть ввод.
        if (grazing || pushing || prototype is "Table" or "MobHuman")
        {
            await pair.RunTicksSync(grazing ? 3 : 5);
            await client.WaitAssertion(() =>
            {
                if (grazing)
                {
                    var vehicle = client.EntMan.GetEntity(netCar);
                    Assert.That(client.EntMan.GetComponent<GridVehicleMoverComponent>(vehicle).CurrentSpeed, Is.Positive);
                    Assert.That(client.EntMan.GetComponent<TransformComponent>(vehicle).LocalPosition.X, Is.EqualTo(predictedPosition.X).Within(0.01f));
                    return;
                }

                if (pushing)
                {
                    var target = client.EntMan.GetEntity(netObstacle);
                    Assert.That(client.EntMan.GetComponent<TransformComponent>(target).LocalPosition.Y, Is.EqualTo(pushedY).Within(0.005f));
                    return;
                }

                var contacts = client.EntMan.GetComponent<VehicleRamContactsComponent>(client.EntMan.GetEntity(netCar));
                if (prototype == "Table")
                    Assert.That(contacts.SmashSlowUntil, Is.EqualTo(slowUntil));
                else
                    Assert.That(contacts.Hits.ContainsKey(netObstacle), Is.True);
            });
        }
        await pair.CleanReturnAsync();
    }

    [TestCase("RMCStreetlight", true)]
    [TestCase("Table", true)]
    [TestCase("Table", false)]
    [TestCase("Table", false, true)]
    public async Task DriverPredictsBlockedRam(string prototype, bool protectedGrid, bool adjacentTable = false)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var entities = server.EntMan;
        EntityUid car = default, obstacle = default, adjacent = default;
        await server.WaitAssertion(() =>
        {
            car = entities.SpawnEntity("SCMVehicleSport", new EntityCoordinates(map.Grid, adjacentTable ? 0f : 0.5f, 0.5f));
            obstacle = entities.SpawnEntity(prototype, new EntityCoordinates(map.Grid, 0.5f, -2.5f));
            if (adjacentTable)
                adjacent = entities.SpawnEntity("Table", new EntityCoordinates(map.Grid, -0.5f, -2.5f));
            if (protectedGrid)
            {
                var protection = entities.EnsureComponent<ProtectedGridComponent>(map.Grid);
                protection.PreventExplosions = true;
                entities.Dirty(map.Grid, protection);
            }
            else
                entities.EnsureComponent<GodmodeComponent>(obstacle);

            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));
        });

        await pair.RunTicksSync(12);
        var netCar = entities.GetNetEntity(car);
        var netObstacle = entities.GetNetEntity(obstacle);
        await server.WaitPost(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            mover.CurrentSpeed = 16f;
            entities.Dirty(car, mover);
        });

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() => Assert.That(entities.GetComponent<GridVehicleMoverComponent>(car).CurrentSpeed, Is.GreaterThan(8f)));

        Vector2 CheckStop(IEntityManager manager, EntityUid vehicle, EntityUid target)
        {
            Assert.That(manager.GetComponent<GridVehicleMoverComponent>(vehicle).CurrentSpeed, Is.Zero);
            Assert.That(manager.GetComponent<TransformComponent>(target).GridUid, Is.Not.Null);
            if (manager.TryGetComponent<DamageableComponent>(target, out var damage))
                Assert.That(damage.TotalDamage.Float(), Is.Zero);
            // Замедление появляется только при сносе второго, обычного стола.
            var slowed = manager.TryGetComponent<VehicleRamContactsComponent>(vehicle, out var contacts) &&
                         contacts.SmashSlowUntil > TimeSpan.Zero;
            Assert.That(slowed, Is.EqualTo(adjacentTable));

            var pose = manager.GetComponent<TransformComponent>(vehicle);
            return pose.ActivelyLerping && pose.PredictedLerp && pose.LerpParent == pose.ParentUid
                ? pose.NextPosition ?? pose.LocalPosition
                : pose.LocalPosition;
        }

        // Машина должна остановиться на клиенте до получения ответа об ударе.
        await client.WaitRunTicks(4);
        var predicted = Vector2.Zero;
        await client.WaitAssertion(() =>
        {
            var manager = client.EntMan;
            predicted = CheckStop(manager, manager.GetEntity(netCar), manager.GetEntity(netObstacle));
            Assert.That(predicted.Y, Is.InRange(-1.1f, -0.4f));
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            if (adjacentTable)
                Assert.That(entities.EntityExists(adjacent), Is.False);
            Assert.That(Vector2.Distance(CheckStop(entities, car, obstacle), predicted), Is.LessThan(0.01f));
            Assert.That(entities.GetComponent<DamageableComponent>(car).TotalDamage.Float(), Is.Positive);
        });

        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            var manager = client.EntMan;
            var corrected = CheckStop(manager, manager.GetEntity(netCar), manager.GetEntity(netObstacle));
            Assert.That(Vector2.Distance(corrected, predicted), Is.LessThan(0.01f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ReplayingDriverTickRepeatsSuccessfulUnstick()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var start = new Vector2(0.5f, 1.05f);
        EntityUid car = default;
        await server.WaitAssertion(() =>
        {
            car = server.EntMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, start));
            server.EntMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f, -0.5f));
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));
        });

        await pair.RunTicksSync(12);
        var netCar = server.EntMan.GetNetEntity(car);
        await client.WaitAssertion(() =>
        {
            var uid = client.EntMan.GetEntity(netCar);
            var mover = client.EntMan.GetComponent<GridVehicleMoverComponent>(uid);
            var xform = client.EntMan.GetComponent<TransformComponent>(uid);
            var timing = client.ResolveDependency<Robust.Client.Timing.IClientGameTiming>();
            using var replay = timing.StartPastPredictionArea();
            Vector2 Replay()
            {
                client.System<SharedTransformSystem>().SetLocalPositionNoLerp(uid, start, xform);
                mover.CurrentSpeed = 1f;
                client.System<GridVehicleMoverSystem>().Update(1f / 60f);
                return xform.LocalPosition;
            }

            var first = Replay();
            Assert.That(first.Y, Is.GreaterThan(start.Y + 0.1f));
            Assert.That(Replay(), Is.EqualTo(first));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("SCMVehicleSport")]
    [TestCase("SCMVehicleCoupe")]
    // SCM-start
    [TestCase("SCMVehicleHumvee")]
    [TestCase("SCMVehicleHumveeMedical")]
    [TestCase("SCMVehicleHumveeTransport")]
    // SCM-end
    public async Task LoweredWindowsRevealCrewWithoutHover(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        EntityUid car = default, passenger = default;
        await server.WaitAssertion(() =>
        {
            var coords = server.EntMan.GetComponent<TransformComponent>(driver).Coordinates;
            car = server.EntMan.SpawnEntity(prototype, coords);
            passenger = server.EntMan.SpawnEntity("MobHuman", coords);
            var buckle = server.System<SharedBuckleSystem>();
            Assert.That(buckle.TryBuckle(driver, driver, car));
            Assert.That(buckle.TryBuckle(passenger, passenger, car));
        });

        var riders = new[] { server.EntMan.GetNetEntity(driver), server.EntMan.GetNetEntity(passenger) };
        async Task Check(bool open)
        {
            await pair.RunTicksSync(12);
            await client.WaitAssertion(() =>
            {
                client.System<VehicleVisualsSystem>().FrameUpdate(0.5f);
                foreach (var rider in riders)
                    Assert.That(client.EntMan.GetComponent<SpriteComponent>(client.EntMan.GetEntity(rider)).Visible,
                        Is.EqualTo(open));
            });
        }

        await Check(false);
        await server.WaitPost(() => server.EntMan.EventBus.RaiseLocalEvent(car, new VehicleWindowsActionEvent { Performer = passenger }));
        await Check(true);
        await server.WaitPost(() => server.EntMan.EventBus.RaiseLocalEvent(car, new VehicleWindowsActionEvent { Performer = driver }));
        await Check(false);
        await pair.CleanReturnAsync();
    }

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
            vehicle = entities.SpawnEntity("SCMVehicleHumvee", entities.GetComponent<TransformComponent>(player).Coordinates);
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
    // SCM-end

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
            bike = entMan.SpawnEntity("VehicleSCMMotorcycle", entMan.GetComponent<TransformComponent>(player).Coordinates);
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

    // SCM-start
    // SCM-start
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
            buggy = server.EntMan.SpawnEntity("SCMVehicleBuggy", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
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

    // SCM-end

    // SCM-start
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
                var car = server.EntMan.SpawnEntity("SCMVehicleBuggy", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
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

    [TestCase("SCMVehicleTank")]
    [TestCase("SCMVehicleTankSyndicate")]
    [TestCase("SCMVehicleTankFV150H")] // SCM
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
    // SCM-end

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
            buggy = server.EntMan.SpawnEntity("SCMVehicleBuggy", coords.Offset(Vector2.UnitX));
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
    // SCM-end

    [TestCase("VehicleSCMMotorcycle")]
    [TestCase("VehicleSCMHoverbike")]
    [TestCase("VehicleSCMATV")]
    [TestCase("VehicleSCMJanicart")]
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

    // SCM-start
    [Test]
    public async Task DriverPredictsOceanStallBeforeServerResponse()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var entities = server.EntMan;
        EntityUid car = default;
        await server.WaitAssertion(() =>
        {
            entities.EnsureComponent<WGSwimSurfaceComponent>(map.Grid);
            var sea = new Tile(server.ResolveDependency<ITileDefinitionManager>()["WGSea"].TileId);
            for (var x = -3; x <= 3; x++)
            for (var y = -8; y < 0; y++)
                server.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(x, y), sea);
            car = entities.SpawnEntity("SCMVehicleBuggy", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));
        });
        await pair.RunTicksSync(12);
        var netCar = entities.GetNetEntity(car);
        await server.WaitPost(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            mover.CurrentSpeed = 14f;
            entities.Dirty(car, mover);
        });

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() => Assert.That(entities.GetComponent<VehicleEngineComponent>(car).EngineOn));
        // Keep the server on the beach while the client crosses the last support under its own prediction.
        await client.WaitRunTicks(6);
        var predicted = Vector2.Zero;
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netCar);
            Assert.That(client.EntMan.GetComponent<GridVehicleMoverComponent>(local).CurrentSpeed, Is.Zero);
            Assert.That(client.EntMan.GetComponent<VehicleEngineComponent>(local).EngineOn, Is.False);
            predicted = client.EntMan.GetComponent<TransformComponent>(local).LocalPosition;
            Assert.That(predicted.Y, Is.LessThan(-1f));
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<GridVehicleMoverComponent>(car).CurrentSpeed, Is.Zero);
            Assert.That(entities.GetComponent<VehicleEngineComponent>(car).EngineOn, Is.False);
            Assert.That(Vector2.Distance(entities.GetComponent<TransformComponent>(car).LocalPosition, predicted),
                Is.LessThan(0.01f));
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netCar);
            Assert.That(Vector2.Distance(client.EntMan.GetComponent<TransformComponent>(local).LocalPosition, predicted),
                Is.LessThan(0.01f));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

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
            bike = entMan.SpawnEntity("VehicleSCMHoverbike", entMan.GetComponent<TransformComponent>(player).Coordinates);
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

    // SCM-start
    // У всех тестовых клиентов один DummyAudioSource, поэтому параллельные удары меняют общую Occlusion.
    [NonParallelizable]
    [TestCase("driver", -6.5f)]
    [TestCase("driver", -2.5f)]
    [TestCase("passenger", -6.5f)]
    [TestCase("spectator", -6.5f)]
    [TestCase("driver", -2.5f, "Railing")]
    [TestCase("passenger", -2.5f, "Railing")]
    [TestCase("driver", -2.5f, "WallSolid")]
    [TestCase("driver", -2.5f, "WindowReinforcedDirectional")]
    [TestCase("driver", -2.5f, "Railing", "SCMVehicleTankLongstreetOneMan")]
    public async Task SportRamPlaysEachImpactOnce(string role, float firstY,
        string prototype = "N14BarricadeSandbagSingle", string vehicle = "SCMVehicleSport")
    {
        var driving = role == "driver";
        var railing = prototype == "Railing";
        var wall = prototype == "WallSolid" || railing;
        var window = prototype == "WindowReinforcedDirectional";
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var rider = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var entities = server.EntMan;
        EntityUid car = default;
        var obstacles = new NetEntity[wall || window ? 1 : 2];
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var x = -3; x <= 3; x++)
            for (var y = -14; y < -3; y++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            var start = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            car = entities.SpawnEntity(vehicle, start);
            var buckle = server.System<SharedBuckleSystem>();
            if (!driving)
            {
                var driver = entities.SpawnEntity("MobHuman", start);
                Assert.That(buckle.TryBuckle(driver, driver, car));
            }
            if (role == "spectator")
                server.System<SharedTransformSystem>().SetCoordinates(rider, new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            else
                Assert.That(buckle.TryBuckle(rider, rider, car));

            Assert.That(entities.GetComponent<VehicleSeatsComponent>(car).Driver == rider, Is.EqualTo(driving));
            for (var i = 0; i < obstacles.Length; i++)
            {
                var coords = new EntityCoordinates(map.Grid, 0.5f, firstY - i * 2);
                var obstacle = entities.SpawnEntity(prototype, coords);
                if (railing)
                    entities.EnsureComponent<GodmodeComponent>(obstacle);
                obstacles[i] = entities.GetNetEntity(obstacle);
            }
        });

        await pair.RunTicksSync(16);
        await server.WaitPost(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            mover.CurrentSpeed = MathF.Min(16f, mover.MaxSpeed);
            entities.Dirty(car, mover);
        });

        var crashes = new System.Collections.Generic.HashSet<EntityUid>();
        var breaks = new System.Collections.Generic.HashSet<EntityUid>();
        var local = client.EntMan;
        var grid = local.GetEntity(entities.GetNetEntity(map.Grid));
        for (var tick = 0; tick < 40; tick++)
        {
            await pair.RunTicksSync(1);
            await client.WaitAssertion(() =>
            {
                var sounds = local.EntityQueryEnumerator<AudioComponent, TransformComponent>();
                while (sounds.MoveNext(out var uid, out var audio, out var transform))
                {
                    if (transform.GridUid != grid)
                        continue;

                    var path = audio.FileName;
                    if (path.Contains("/vehicle_crash_"))
                        crashes.Add(uid);
                    else if (path.Contains(railing ? "/metal_break" : window ? "/window_shatter" : "/wood_destroy"))
                        breaks.Add(uid);
                    else
                        continue;

                    Assert.That(local.GetNetEntity(uid).IsClientSide(), Is.EqualTo(driving));
                    var spatial = client.System<Content.Client._SCM.Audio.SpatialAudioSystem>();
                    var position = client.System<SharedTransformSystem>().GetMapCoordinates(uid);
                    spatial.ProcessStream(uid, audio, transform, position);
                    var muffled = role != "spectator" && (railing || !path.Contains("/vehicle_crash_"));
                    Assert.That(audio.Occlusion, Is.EqualTo(muffled ? 4f : 0f), path);
                }

                // Проверяем каждый тик, в том числе повтор предсказания и подтверждение сервера.
                var hidden = obstacles.Count(net => !local.TryGetEntity(net, out var uid) ||
                    !local.TryGetComponent<TransformComponent>(uid, out var xform) || xform.MapID == MapId.Nullspace);
                if (!wall)
                    Assert.That(crashes.Count, Is.EqualTo(hidden), $"Impact, tick {tick}");
                Assert.That(breaks.Count, Is.EqualTo(hidden), $"Destruction, tick {tick}");
            });
        }

        Assert.That(crashes.Count, Is.EqualTo(obstacles.Length));
        Assert.That(breaks.Count, Is.EqualTo(wall ? 0 : obstacles.Length));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task VoidCaptainFiresAtOccupiedVehicle()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var server = pair.Server;
        var rider = await PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        EntityUid car = default, npc = default;
        await server.WaitAssertion(() =>
        {
            var grid = pair.TestMap!.Grid;
            car = entities.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(grid, 0.5f, -1.5f));
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(rider, rider, car));
            npc = entities.SpawnEntity("MobSyndicateNavalCaptainVoid", new EntityCoordinates(grid, 0.5f, 2.5f));
            server.System<Content.Server.NPC.Systems.NPCSystem>().WakeNPC(npc);
            var combat = server.System<Content.Server.NPC.Systems.NPCCombatSystem>();
            var guns = server.System<SharedGunSystem>();
            Assert.That(guns.TryGetGun(npc, out var gun, out var component), Is.True);
            Assert.That(combat.InRangeGoodTarget((gun, component), npc, rider, 8f, 0f), Is.True);
            // Поперечное движение на земле и по инерции в космосе даёт одинаковое упреждение.
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            var physics = server.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>();
            var forward = server.System<SharedTransformSystem>().GetWorldRotation(car).ToWorldVec();
            var across = new Vector2(-forward.Y, forward.X);
            mover.CurrentSpeed = 12f;
            var point = combat.VehicleAimPoint(rider, gun, 20f, Vector2.Zero, across * 4f);
            Assert.That(Vector2.Distance(point, across * 4f + forward * 3f), Is.LessThan(0.001f));
            mover.CurrentSpeed = 0f;
            physics.SetLinearVelocity(car, forward * 12f);
            Assert.That(Vector2.Distance(combat.VehicleAimPoint(rider, gun, 20f, Vector2.Zero, across * 4f), point),
                Is.LessThan(0.001f));
            physics.SetLinearVelocity(car, Vector2.Zero);
            var wall = entities.SpawnEntity("WallSolid", new EntityCoordinates(grid, 0.5f, 0.5f));
            Assert.That(combat.InRangeGoodTarget((gun, component), npc, rider, 8f, 0f), Is.False);
            entities.DeleteEntity(wall);
        });

        await pair.RunTicksSync(5 * server.Timing.TickRate);
        await server.WaitAssertion(() =>
            Assert.That(entities.GetComponent<DamageableComponent>(car).Damage.DamageDict["Piercing"].Float(), Is.Positive));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CursorTurnRestoresConfirmedDirectionBeforeReplay()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        EntityUid tank = default;
        await server.WaitAssertion(() =>
        {
            tank = entities.SpawnEntity("SCMVehicleTank", entities.GetComponent<TransformComponent>(driver).Coordinates);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, tank));
            var engine = entities.GetComponent<VehicleEngineComponent>(tank);
            engine.EngineOn = true;
            engine.ReadyAt = server.ResolveDependency<IGameTiming>().CurTime;
            entities.Dirty(tank, engine);
            var (id, action) = server.System<Content.Shared.Actions.SharedActionsSystem>().GetActions(driver)
                .Single(a => a.Comp is Content.Shared.Actions.InstantActionComponent { Event: VehicleCursorSteeringActionEvent });
            entities.EventBus.RaiseLocalEvent(tank, new VehicleCursorSteeringActionEvent { Performer = driver, Action = (id, action) });
            server.System<Content.Shared.CombatMode.SharedCombatModeSystem>().SetInCombatMode(driver, true);
        });
        await pair.RunTicksSync(10);

        var vehicle = entities.GetNetEntity(tank);
        await client.WaitPost(() => client.EntMan.RaisePredictiveEvent(new VehicleSteeringEvent(vehicle, MathF.PI / 2)));
        await pair.RunTicksSync(8);
        await client.WaitAssertion(() =>
        {
            var uid = client.EntMan.GetEntity(vehicle);
            var seats = client.EntMan.GetComponent<VehicleSeatsComponent>(uid);
            float Steering() => client.System<GridVehicleMoverSystem>().GetInput(uid, seats).Steering;
            Assert.That(Steering(), Is.Positive);
            Assert.That(client.EntMan.GetComponent<GridVehicleMoverComponent>(uid).AngularVelocityDegrees, Is.Positive);

            // Правая команда ещё в пути. При откате на подтверждённый тик руль должен смотреть влево.
            client.EntMan.RaisePredictiveEvent(new VehicleSteeringEvent(vehicle, -MathF.PI / 2));
            Assert.That(Steering(), Is.Negative);
            client.ResolveDependency<Robust.Client.GameStates.IClientGameStateManager>().ResetPredictedEntities();
            Assert.That(Steering(), Is.Positive);
        });

        await pair.RunTicksSync(8);
        await client.WaitAssertion(() =>
        {
            var uid = client.EntMan.GetEntity(vehicle);
            var seats = client.EntMan.GetComponent<VehicleSeatsComponent>(uid);
            Assert.That(client.System<GridVehicleMoverSystem>().GetInput(uid, seats).Steering, Is.Negative);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task SportPassesOverLooseItemsWithoutPushingThem()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var entities = server.EntMan;
        EntityUid car = default, resting = default, sliding = default;
        const float itemY = -0.75f;
        await server.WaitAssertion(() =>
        {
            car = entities.SpawnEntity("SCMVehicleSport", new EntityCoordinates(map.Grid, 0.5f, 1.5f));
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));
            resting = entities.SpawnEntity("Crowbar", new EntityCoordinates(map.Grid, 0.12f, itemY));
            sliding = entities.SpawnEntity("Crowbar", new EntityCoordinates(map.Grid, 0.88f, itemY));
            // Спящий предмет с CollisionWake сам отключил бы столкновения до наезда.
            entities.RemoveComponent<CollisionWakeComponent>(resting);
        });
        await pair.RunTicksSync(16);
        var carId = entities.GetNetEntity(car);
        var restingId = entities.GetNetEntity(resting);
        var slidingId = entities.GetNetEntity(sliding);
        await server.WaitPost(() =>
        {
            server.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>().SetLinearVelocity(sliding, -Vector2.UnitX);
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            mover.CurrentSpeed = 11f;
            entities.Dirty(car, mover);
        });

        void Check(IEntityManager world, bool passed)
        {
            Vector2 Position(NetEntity id) => world.GetComponent<TransformComponent>(world.GetEntity(id)).LocalPosition;
            Assert.That(Vector2.Distance(Position(restingId), new Vector2(0.12f, itemY)), Is.LessThan(0.001f));
            Assert.That(Position(slidingId).Y, Is.EqualTo(itemY).Within(0.001f));
            if (passed)
            {
                Assert.That(Position(carId).Y, Is.LessThan(itemY - 1.5f));
                Assert.That(Position(slidingId).X, Is.LessThan(0.87f));
            }
        }

        for (var tick = 1; tick <= 20; tick++)
        {
            await pair.RunTicksSync(1);
            await server.WaitAssertion(() => Check(entities, tick == 20));
            await client.WaitAssertion(() => Check(client.EntMan, tick == 20));
        }

        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase("SCMVehicleSport", 600)]
    [TestCase("SCMVehicleTankLongstreet", 5000)]
    public async Task WreckStopsEngineAndRepairRestartsItWithDriver(string proto, int damageAtWreck)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var car = EntityUid.Invalid;
        await server.WaitAssertion(() =>
        {
            car = entities.SpawnEntity(proto, entities.GetComponent<TransformComponent>(driver).Coordinates);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));
        });

        var net = entities.GetNetEntity(car);
        async Task CheckEngine(bool running)
        {
            await pair.RunTicksSync(60);
            await client.WaitAssertion(() =>
            {
                var vehicle = client.EntMan.GetEntity(net);
                Assert.That(client.EntMan.GetComponent<VehicleEngineComponent>(vehicle).EngineOn, Is.EqualTo(running));
                if (proto == "SCMVehicleTankLongstreet")
                {
                    var sprite = client.EntMan.GetComponent<SpriteComponent>(vehicle);
                    var sprites = client.System<SpriteSystem>();
                    var landedOffset = 3f / VehicleTurretSystem.PixelsPerMeter;
                    Assert.That(sprite.Offset.Length(), Is.EqualTo(running ? 0f : landedOffset).Within(0.001f));
                    Assert.That(sprites.TryGetLayer((vehicle, sprite), "shadow", out var shadow, false));
                    Assert.That(shadow!.Offset.Length(), Is.EqualTo(running ? 0.25f : 0f).Within(0.001f));
                    Assert.That(sprites.TryGetLayer((vehicle, sprite), "exhaust", out var jets, false));
                    Assert.That(jets!.Visible, Is.EqualTo(running));
                }
                var loops = client.EntMan.EntityQueryEnumerator<AudioComponent, TransformComponent>();
                var audible = false;
                while (loops.MoveNext(out _, out var audio, out var xform))
                    audible |= xform.ParentUid == vehicle && audio.Params.Loop && float.IsFinite(audio.Params.Volume);

                Assert.That(audible, Is.EqualTo(running));
            });
        }

        void Damage(int amount)
        {
            var damage = new DamageSpecifier();
            damage.DamageDict["Blunt"] = amount;
            server.System<DamageableSystem>().TryChangeDamage(car, damage, ignoreResistances: true);
        }

        await CheckEngine(true);
        await server.WaitAssertion(() =>
        {
            Damage(damageAtWreck);
            Assert.That(entities.GetComponent<VehicleIntegrityComponent>(car).Wrecked);
            server.System<VehicleEngineSystem>().TryStart(car);
        });
        await CheckEngine(false);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<VehicleSeatsComponent>(car).Driver, Is.EqualTo(driver));
            Damage(-100);
            Assert.That(entities.GetComponent<VehicleEngineComponent>(car).EngineOn);
        });
        await CheckEngine(true);
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task EngineReleasesClientLoopsWhenVehicleIsDeleted()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var player = await PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var local = client.EntMan;
        var car = EntityUid.Invalid;
        await server.WaitPost(() =>
        {
            car = entities.SpawnEntity("VehicleSCMJanicart", entities.GetComponent<TransformComponent>(player).Coordinates);
            var engine = entities.GetComponent<VehicleEngineComponent>(car);
            engine.EngineOn = true;
            engine.ReadyAt = server.Timing.CurTime;
            entities.Dirty(car, engine);
        });
        await pair.RunTicksSync(16);

        var net = entities.GetNetEntity(car);
        var loops = new System.Collections.Generic.List<EntityUid>();
        await client.WaitAssertion(() =>
        {
            var vehicle = local.GetEntity(net);
            var query = local.EntityQueryEnumerator<AudioComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var audio, out var xform))
            {
                if (xform.ParentUid != vehicle || !audio.Params.Loop)
                    continue;

                Assert.That(float.IsNegativeInfinity(audio.Params.Volume), Is.False);
                loops.Add(uid);
            }
            Assert.That(loops, Is.Not.Empty);
        });
        await server.WaitPost(() => entities.DeleteEntity(car));
        await pair.RunTicksSync(8);
        await client.WaitAssertion(() => Assert.That(loops.Any(uid => local.EntityExists(uid)), Is.False));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase("SCMVehicleSPPVanOneMan", "SCMSPPVanMuzzleFlash", 5.5f, -4f)]
    [TestCase("SCMVehicleBuggyOneMan", "MuzzleFlashEffect", 5.5f, 13f)]
    // M34A2 едет на запад и стреляет на восток. Опора (6, 10), срез в 88 пикселях от оси.
    [TestCase("SCMVehicleTankLongstreetOneMan", "MuzzleFlashEffect", 94f, 10f)]
    [TestCase("SCMVehicleTankTyphoonAceOneMan", "MuzzleFlashEffect", 88f, 10f)]
    [TestCase("SCMVehicleTankSSP2BastionRailgunOneMan", "MuzzleFlashEffect", 94f, 10f)]
    public async Task MovingTurretFiresFromVisibleBarrel(string prototype, string flashId, float barrelX, float barrelY)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        // Опережение корпуса на экране водителя превышает старую отсечку в два тайла.
        var hoverTank = prototype.StartsWith("SCMVehicleTank");
        var ringOffset = barrelX - 88f;
        var bias = hoverTank ? 0.24f : 0.12f;
        await client.WaitPost(() => client.CfgMan.SetCVar(Robust.Shared.CVars.NetPredictLagBias, bias));
        var em = server.EntMan;
        var ce = client.EntMan;
        var cx = client.System<SharedTransformSystem>();
        var visuals = client.System<VehicleVisualsSystem>();
        var guns = server.System<SharedGunSystem>();
        EntityUid car = default;
        NetEntity netCar = default;
        await server.WaitAssertion(() =>
        {
            var map = pair.TestMap!;
            for (var x = -12; x < -3; x++)
            for (var y = -2; y <= 2; y++)
                server.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);

            var coords = em.GetComponent<TransformComponent>(driver).Coordinates;
            car = em.SpawnEntity(prototype, coords);
            if (prototype == "SCMVehicleBuggyOneMan")
            {
                var slots = server.System<Robust.Shared.Containers.SharedContainerSystem>();
                Assert.That(slots.Insert(em.SpawnEntity("SCMBuggyTurretGunnery", coords), slots.GetContainer(car, "turret")));
            }

            em.GetComponent<StrapSlotsComponent>(car).Requested[driver] = 0;
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));
            em.GetComponent<StrapSlotsComponent>(car).Requested.Remove(driver);
            em.EventBus.RaiseLocalEvent(car, new VehicleTurretControlActionEvent { Performer = driver });
            if (hoverTank)
            {
                // На первом кадре выстрела стрелок уже навёл башню и видит боковой ракурс.
                server.System<SharedTransformSystem>().SetLocalRotationNoLerp(car, Direction.West.ToAngle());
                var turret = em.GetComponent<VehicleTurretComponent>(car);
                turret.Rotation = Direction.East.ToAngle();
                em.Dirty(car, turret);
            }
            netCar = em.GetNetEntity(car);
        });
        await pair.RunTicksSync(16);
        await server.WaitAssertion(() =>
        {
            // Корпус едет на запад.
            var tr = em.GetComponent<TransformComponent>(car);
            server.System<SharedTransformSystem>().SetLocalRotationNoLerp(car, Angle.FromDegrees(-90));
            var mover = em.GetComponent<GridVehicleMoverComponent>(car);
            var engine = em.GetComponent<VehicleEngineComponent>(car);
            engine.EngineOn = true;
            engine.ReadyAt = server.Timing.CurTime;
            em.Dirty(car, engine);
            var input = em.GetComponent<Content.Shared.Movement.Components.InputMoverComponent>(driver);
            input.HeldMoveButtons = Content.Shared.Movement.Systems.MoveButtons.Up;
            em.Dirty(driver, input);
            mover.CurrentSpeed = mover.MaxSpeed;
            em.Dirty(car, mover);
            var turret = em.GetComponent<VehicleTurretComponent>(car);
            turret.Rotation = hoverTank ? Direction.East.ToAngle() : Angle.Zero;
            turret.AimOffset = server.System<VehicleTurretSystem>().GetAimPivot((car, turret), tr) +
                               turret.Rotation.ToWorldVec() * 8f;
            em.Dirty(car, turret);
            Assert.That(guns.TryGetGun(driver, out var gun, out var weapon));
            guns.AttemptShoot(driver, gun, weapon!, tr.Coordinates.Offset(turret.AimOffset.Value));
            var shots = em.EntityQueryEnumerator<ProjectileComponent>();
            while (shots.MoveNext(out var uid, out var shot))
            {
                if (shot.Weapon != gun)
                    continue;

                var sx = server.System<SharedTransformSystem>();
                var origin = sx.GetWorldPosition(uid) - sx.GetWorldPosition(car);
                Assert.That(Vector2.Distance(origin, new Vector2(barrelX, barrelY) / 32f), Is.LessThan(0.001f));
                return;
            }
            Assert.Fail("No projectile");
        });

        var flashed = false;
        var traced = false;
        for (var i = 0; i < 10 && (!flashed || !traced); i++)
        {
            await pair.RunTicksSync(1);
            await client.WaitAssertion(() =>
            {
                var vehicle = ce.GetEntity(netCar);
                var shots = ce.EntityQueryEnumerator<ProjectileComponent>();
                while (!traced && shots.MoveNext(out var uid, out var shot))
                {
                    var shift = visuals.GetTracerShift(uid, out var start);
                    if (start == null)
                        continue;

                    var (pos, rotation) = cx.GetWorldPositionRotation(uid);
                    var sprite = ce.GetComponent<SpriteComponent>(uid);
                    Assert.That(Vector2.Distance(rotation.RotateVec(sprite.Offset), shift), Is.LessThan(0.001f));
                    Assert.That(shot.Weapon, Is.Not.Null);
                    Assert.That(visuals.TryGetVisualMuzzle(vehicle, shot.Weapon!.Value, out var muzzle));
                    Assert.That(Vector2.Distance(start.Value, cx.ToMapCoordinates(muzzle).Position), Is.LessThan(0.001f));
                    var direction = (rotation - shot.Angle).ToWorldVec();
                    Assert.That(Vector2.Dot(pos + shift - start.Value, new Vector2(-direction.Y, direction.X)),
                        Is.EqualTo(0f).Within(0.001f));
                    // Дополнительные кадры между сетевыми тиками не должны уводить пулю вбок.
                    Assert.That(shift.Length(), Is.GreaterThan(2f));
                    visuals.FrameUpdate(1f / 60f);
                    visuals.FrameUpdate(1f / 120f);
                    Assert.That(visuals.GetTracerShift(uid, out _), Is.EqualTo(shift));
                    traced = true;
                }

                var effects = ce.EntityQueryEnumerator<EffectVisualsComponent, TransformComponent>();
                while (!flashed && effects.MoveNext(out var flash, out _, out var tr))
                {
                    if (ce.GetComponent<MetaDataComponent>(flash).EntityPrototype?.ID != flashId)
                        continue;

                    var turret = ce.GetComponent<VehicleTurretComponent>(vehicle);
                    Assert.That(client.System<VehicleTurretSystem>().TryGetSelectedWeapon(vehicle, turret, out var gun, out _));
                    // Сменить ракурс корпуса и башни, пока та же вспышка ещё жива.
                    turret.Rotation = Angle.FromDegrees(50);
                    cx.SetLocalRotationNoLerp(vehicle, Angle.FromDegrees(46));
                    visuals.FrameUpdate(1f / 60f);
                    Assert.That(visuals.TryGetVisualMuzzle(vehicle, gun!.Value, out var rotated));
                    if (hoverTank)
                    {
                        var hull = ce.GetComponent<SpriteComponent>(vehicle);
                        Assert.That(hull.Offset.Length(), Is.InRange(0.001f, 0.249f));
                        var pivot = (Vector2.UnitY * ringOffset + Angle.FromDegrees(-46).RotateVec(Vector2.UnitY * 10f)) /
                                    VehicleTurretSystem.PixelsPerMeter;
                        var visual = ce.GetComponent<TransformComponent>(rotated.EntityId);
                        Assert.That(Vector2.Distance(visual.LocalPosition, pivot + hull.Offset), Is.LessThan(0.001f));
                    }
                    Assert.That(tr.ParentUid, Is.EqualTo(rotated.EntityId));
                    Assert.That(Vector2.Distance(cx.GetWorldPosition(flash), cx.ToMapCoordinates(rotated).Position), Is.LessThan(0.001f));
                    Assert.That(Math.Abs(Angle.ShortestDistance(tr.LocalRotation, Angle.FromDegrees(-90)).Degrees), Is.LessThan(0.01));
                    flashed = true;
                }
            });
        }
        Assert.That(flashed, Is.True, "Muzzle flash");
        Assert.That(traced, Is.True, "Projectile tracer");
        if (hoverTank)
        {
            await client.WaitAssertion(() =>
            {
                var vehicle = ce.GetEntity(netCar);
                var hull = ce.GetComponent<SpriteComponent>(vehicle);
                var turret = ce.GetComponent<VehicleTurretComponent>(vehicle);
                Assert.That(client.System<VehicleTurretSystem>().TryGetSelectedWeapon(vehicle, turret, out var gun, out _));
                visuals.FrameUpdate(1.5f);
                foreach (var angle in new[] { 0, 44, 46, 90, 136, 180, 270 })
                {
                    var rotation = Angle.FromDegrees(angle);
                    cx.SetLocalRotationNoLerp(vehicle, rotation);
                    turret.Rotation = rotation;
                    visuals.FrameUpdate(1f / 60f);
                    Assert.That(hull.Offset.Length(), Is.LessThan(0.001f));
                    Assert.That(visuals.TryGetVisualMuzzle(vehicle, gun!.Value, out var muzzle));
                    var pivot = ce.GetComponent<TransformComponent>(muzzle.EntityId).LocalPosition;
                    var expected = rotation.RotateVec(Vector2.UnitY * ringOffset) + Vector2.UnitY * 10f;
                    Assert.That(Vector2.Distance(rotation.RotateVec(pivot) * 32f, expected), Is.LessThan(0.001f));
                    Assert.That(Vector2.Distance(muzzle.Position, -Vector2.UnitY * 2.75f), Is.LessThan(0.001f));
                }

                // При опережении на семь тайлов в космосе ствол догоняет только основной снаряд.
                var origin = new Content.Shared._SCM.Weapons.SCMGetMuzzleFlashOriginEvent();
                ce.EventBus.RaiseLocalEvent(gun!.Value, ref origin);
                var pos = cx.ToMapCoordinates(origin.Origin!.Value).Offset(-Vector2.UnitY);
                EntityUid SpawnRound(string id)
                {
                    var shot = ce.CreateEntityUninitialized(id, pos);
                    ce.GetComponent<ProjectileComponent>(shot).Weapon = gun;
                    ce.InitializeAndStartEntity(shot, pos.MapId);
                    return shot;
                }

                var shell = SpawnRound("SCMBulletTankFlechette");
                var shard = SpawnRound("SCMShrapnelTankFlechette");
                var pellet = SpawnRound("SCMPelletTankHEAT");
                ce.GetComponent<GridVehicleMoverComponent>(vehicle).Floating = true;
                var current = ce.GetComponent<TransformComponent>(vehicle).LocalPosition;
                cx.SetLocalPositionNoLerp(vehicle, current + 7f * Vector2.UnitX);
                visuals.FrameUpdate(1.5f);
                Assert.That(visuals.GetTracerShift(shell, out _).Length(), Is.GreaterThan(5.5f));
                foreach (var fragment in new[] { shard, pellet })
                {
                    Assert.That(visuals.GetTracerShift(fragment, out var start), Is.EqualTo(Vector2.Zero));
                    Assert.That(start, Is.Null);
                }
                ce.DeleteEntity(shell);
                ce.DeleteEntity(shard);
                ce.DeleteEntity(pellet);
            });
        }
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task HoverTankLoadoutsMatchTheirSeatsAndHardpoints()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var mounts = server.System<HardpointSystem>();
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var platform = em.SpawnEntity("SCMVehicleTankPlatformOneMan", map.GridCoords);
            Assert.That(em.GetComponent<StrapSlotsComponent>(platform).Offsets, Has.Count.EqualTo(8));
            Assert.That(em.GetComponent<VehicleSeatsComponent>(platform).GunnerSeat, Is.EqualTo(-1));
            Assert.That(em.GetComponent<VehicleSeatsComponent>(platform).DriverIsGunner, Is.True);
            Assert.That(em.GetComponent<VehicleTurretComponent>(platform).FixedState, Is.EqualTo("repair_turret"));
            Assert.That(em.HasComponent<PersonalShieldComponent>(platform), Is.False);
            Assert.That(State(platform, "armor"), Is.EqualTo("plow"));
            Assert.That(mounts.GetSlotItem(platform, "support"), Is.Null);
            em.DeleteEntity(platform);

            var light = em.SpawnEntity("SCMVehicleTankFV150H", map.GridCoords);
            var containers = server.System<Robust.Shared.Containers.SharedContainerSystem>();
            Assert.That(containers.HasContainer(light, "wheel", null), Is.False);
            Assert.That(mounts.EnumerateSlots(light).Any(m => m.Slot.Type == HardpointType.Wheel), Is.False);
            Assert.That(mounts.HasRequiredWheels(light));
            var lightTurret = mounts.GetSlotItem(light, "turret")!.Value;
            Assert.That(State(lightTurret, "turret-cannon"), Is.EqualTo("heavy_autocannon_0"));
            Assert.That(containers.Insert(em.SpawnEntity("SCMTankTWEPlow", map.GridCoords), containers.GetContainer(light, "support")));
            var mover = em.GetComponent<GridVehicleMoverComponent>(light);
            Assert.That(mover.ModuleSpeedMultiplier, Is.EqualTo(0.7f));
            var hover = em.GetComponent<HoverVehicleComponent>(light);
            Assert.That(mover.MaxSpeed * 3.6f, Is.EqualTo(25f).Within(0.001f));
            Assert.That(hover.MaxSpeed * 3.6f, Is.EqualTo(70f).Within(0.001f));
            em.DeleteEntity(light);

            string? State(EntityUid hull, string id)
            {
                var item = mounts.GetSlotItem(hull, id);
                return em.GetComponent<HardpointItemComponent>(item!.Value).VisualState;
            }

            foreach (var (suffix, state) in new[]
                     {
                         ("Longstreet", "cannon"), ("LongstreetMinigun", "minigun"), ("LongstreetAce", "ace"),
                         ("LongstreetDrgn", "drgn"), ("Typhoon", "cannon"), ("TyphoonMinigun", "minigun"),
                         ("TyphoonAce", "ace"), ("TyphoonDrgn", "drgn"), ("SSP2Bastion", "p17702"), ("SSP2BastionRailgun", "railgun"),
                     })
            foreach (var oneMan in new[] { false, true })
            {
                var id = "SCMVehicleTank" + suffix + (oneMan ? "OneMan" : "");
                var hull = em.SpawnEntity(id, map.GridCoords);
                var bastion = suffix.StartsWith("SSP2Bastion");
                Assert.That(em.GetComponent<VehicleSeatsComponent>(hull).DriverIsGunner, Is.EqualTo(oneMan), id);
                Assert.That(em.HasComponent<PersonalShieldComponent>(hull), id);
                Assert.That(em.GetComponent<StrapSlotsComponent>(hull).Offsets, Has.Count.EqualTo(bastion ? 4 : 5), id);
                var turret = mounts.GetSlotItem(hull, "turret")!.Value;
                Assert.That(State(turret, "turret-cannon"), Is.EqualTo(state), id);
                if (bastion)
                    Assert.That(State(turret, "turret-launcher"), Is.EqualTo("t60p3m"), id);
                em.DeleteEntity(hull);
            }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BastionCyclesGunsWithoutHidingOtherMounts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var em = server.EntMan;
        var ce = client.EntMan;
        var containers = server.System<Robust.Shared.Containers.SharedContainerSystem>();
        var mounts = server.System<HardpointSystem>();
        EntityUid tank = default;
        await server.WaitAssertion(() =>
        {
            var coords = em.GetComponent<TransformComponent>(driver).Coordinates;
            tank = em.SpawnEntity("SCMVehicleTankSSP2BastionOneMan", coords);
            Assert.That(containers.Insert(em.SpawnEntity("SCMTankArmorReactive", coords), containers.GetContainer(tank, "armor")));
            Assert.That(containers.Insert(em.SpawnEntity("SCMSSP2Smoke", coords), containers.GetContainer(tank, "support")));
            var paint = em.GetComponent<VehiclePaintComponent>(tank);
            paint.Tint = Color.Red;
            em.Dirty(tank, paint);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, tank));
            em.EventBus.RaiseLocalEvent(tank, new VehicleTurretControlActionEvent { Performer = driver });
            var turret = em.GetComponent<VehicleTurretComponent>(tank);
            Assert.That(turret.Manned);
            foreach (var kind in new[] { HardpointType.Launcher, HardpointType.Support })
            {
                em.EventBus.RaiseLocalEvent(tank, new VehicleSwitchWeaponActionEvent { Performer = driver });
                Assert.That(turret.SelectedWeapon, Is.EqualTo(kind));
            }
        });
        var net = em.GetNetEntity(tank);
        await pair.RunTicksSync(16);
        await client.WaitAssertion(() =>
        {
            var uid = ce.GetEntity(net);
            var hull = ce.GetComponent<SpriteComponent>(uid);
            Assert.That(hull["extraArmor"].Visible && hull["extraArmorTrim"].Visible);
            Assert.That(hull["extraArmor"].Color.WithAlpha(1f), Is.EqualTo(Color.Red));
            Assert.That(hull["extraSupport"].Visible, Is.False);
            var turret = ce.GetComponent<VehicleTurretComponent>(uid);
            Assert.That(client.System<VehicleTurretSystem>().TryGetSelectedWeapon(uid, turret, out var gun, out _));
            var visuals = client.System<VehicleVisualsSystem>();
            visuals.FrameUpdate(1f);
            Assert.That(visuals.TryGetVisualMuzzle(uid, gun!.Value, out var muzzle));
            var top = ce.GetComponent<SpriteComponent>(muzzle.EntityId);
            Assert.That(top[2].RsiState.Name, Is.EqualTo("p17702"));
            Assert.That(top[3].RsiState.Name, Is.EqualTo("t60p3m"));
            Assert.That(top[4].RsiState.Name, Is.EqualTo("smoke"));
        });
        await server.WaitAssertion(() =>
        {
            var mount = mounts.GetSlotItem(tank, "turret")!.Value;
            Assert.That(containers.Remove(mount, containers.GetContainer(tank, "turret")));
            Assert.That(em.GetComponent<VehicleTurretComponent>(tank).Manned, Is.False);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task LongstreetKeepsVisibleAimAcrossRotatedGrid()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        var em = server.EntMan;
        var ce = client.EntMan;
        var turn = Angle.FromDegrees(165);
        EntityUid tank = default;
        await server.WaitAssertion(() =>
        {
            server.System<SharedTransformSystem>().SetLocalRotation(map.Grid, turn);
            tank = em.SpawnEntity("SCMVehicleTankLongstreetOneMan", em.GetComponent<TransformComponent>(driver).Coordinates);
            var paint = em.GetComponent<VehiclePaintComponent>(tank);
            paint.Tint = Color.Red;
            em.Dirty(tank, paint);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, tank));
            em.EventBus.RaiseLocalEvent(tank, new VehicleTurretControlActionEvent { Performer = driver });
        });
        var net = em.GetNetEntity(tank);
        await pair.RunTicksSync(16);
        await client.WaitAssertion(() =>
        {
            var uid = ce.GetEntity(net);
            var tr = ce.GetComponent<TransformComponent>(uid);
            var grid = tr.ParentUid;
            var space = tr.MapUid!.Value;
            var transforms = client.System<SharedTransformSystem>();
            var visuals = client.System<VehicleVisualsSystem>();
            var turrets = client.System<VehicleTurretSystem>();
            var turret = ce.GetComponent<VehicleTurretComponent>(uid);
            Assert.That(turret.Manned);
            Assert.That(turrets.TryGetSelectedWeapon(uid, turret, out var gun, out _));
            Assert.That(visuals.TryGetVisualMuzzle(uid, gun!.Value, out var muzzle));
            visuals.FrameUpdate(1f);
            var hull = ce.GetComponent<SpriteComponent>(uid);
            var top = ce.GetComponent<SpriteComponent>(muzzle.EntityId);
            foreach (var key in new[] { "base", "armor", "drives", "farDrives" })
                Assert.That(hull[key].Color.WithAlpha(1f), Is.EqualTo(Color.Red), key);
            Assert.That(top[0].Color, Is.EqualTo(Color.Red));
            Assert.That(top[1].Visible && top[1].Color == Color.White);
            Assert.That(top[2].Color, Is.EqualTo(Color.White));
            Assert.That(top[2].RsiState.Name, Is.EqualTo("cannon"));

            var bearing = transforms.GetWorldRotation(muzzle.EntityId);
            Assert.That(Math.Abs(Angle.ShortestDistance(turn, transforms.GetWorldRotation(grid)).Degrees), Is.LessThan(0.01));
            // Первый кадр до прихода серверной поправки, в обоих направлениях.
            foreach (var parent in new[] { space, grid })
            {
                transforms.SetParent(uid, parent);
                visuals.FrameUpdate(1f / 60f);
                var actual = transforms.GetWorldRotation(muzzle.EntityId);
                Assert.That(Math.Abs(Angle.ShortestDistance(bearing, actual).Degrees), Is.LessThan(0.01));
            }

            // Пакет из космоса приходит, когда сервер уже видит танк на палубе.
            ce.EntityNetManager.SendSystemNetworkMessage(new VehicleTurretAimEvent(net, ce.GetNetEntity(space), Vector2.UnitX * 5));
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            var offset = em.GetComponent<VehicleTurretComponent>(tank).AimOffset;
            Assert.That(offset, Is.Not.Null);
            Assert.That(Vector2.Distance(turn.RotateVec(offset!.Value), Vector2.UnitX * 5), Is.LessThan(0.001f));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("SCMVehicleSport")]
    [TestCase("VehicleSCMATV")]
    [TestCase("VehicleSCMMotorcycle")]
    public async Task WheelsFreezeOnCurrentFrame(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var player = await PlaceRiderOnTestGrid(pair);
        EntityUid vehicle = default;
        await server.WaitPost(() =>
        {
            var coords = server.EntMan.GetComponent<TransformComponent>(player).Coordinates;
            vehicle = server.EntMan.SpawnEntity(prototype, coords.Offset(new Vector2(1.5f, 0f)));
        });
        var net = server.EntMan.GetNetEntity(vehicle);
        await pair.RunTicksSync(12);

        await client.WaitAssertion(() =>
        {
            var uid = client.EntMan.GetEntity(net);
            var mover = client.EntMan.GetComponent<GridVehicleMoverComponent>(uid);
            var sprite = client.EntMan.GetComponent<SpriteComponent>(uid);
            var wheels = sprite["wheels"];
            var visuals = client.System<VehicleVisualsSystem>();
            var sprites = client.System<SpriteSystem>();
            void Frame()
            {
                const float dt = 1f / 60f;
                visuals.FrameUpdate(dt);
                sprites.ForceUpdate(uid);
                sprites.FrameUpdate(dt);
            }

            Frame();
            Assert.That(wheels.AutoAnimated, Is.False);
            foreach (var speed in new[] { 4f, -3f })
            {
                // Проверяем клиентский кадр между пакетами, пока серверная машина стоит.
                var initial = wheels.AnimationFrame;
                mover.CurrentSpeed = speed;
                for (var i = 0; i < 20 && wheels.AnimationFrame == initial; i++)
                    Frame();
                Assert.That(wheels.AnimationFrame, Is.Not.EqualTo(initial));

                var stopped = wheels.AnimationFrame;
                var phase = wheels.AnimationTime;
                mover.CurrentSpeed = 0f;
                for (var i = 0; i < 90; i++)
                {
                    Frame();
                    Assert.That(wheels.AnimationFrame, Is.EqualTo(stopped));
                }
                Assert.That(wheels.AutoAnimated, Is.False);
                Assert.That(wheels.AnimationTime, Is.EqualTo(phase));
            }
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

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
