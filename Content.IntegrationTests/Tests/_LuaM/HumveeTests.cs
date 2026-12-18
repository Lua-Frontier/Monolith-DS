using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components; // LuaM
using Content.Shared._LuaM.Buckle;
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared._LuaM.Weapons;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Content.Shared.Standing;
using Content.Shared.Stunnable; // LuaM
using Content.Shared._White.Standing;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Explosion;
using Content.Server.Strip;
using Content.Shared.Strip.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Pulling.Events;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Actions;
using Content.Shared.IdentityManagement;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Storage.EntitySystems;
// LuaM-start
using Content.Shared.Storage;
using Content.Shared.Interaction;
using Content.Shared.CombatMode;
using Content.Shared.SprayPainter;
using Content.Shared.SprayPainter.Components;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
// LuaM-end
using Content.Shared.Throwing;
using Content.Shared.Tiles;
using Content.Shared.Verbs;
using Robust.Shared.Localization;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events; // LuaM
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Audio.Components; // LuaM
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class HumveeTests
{
    // LuaM-start
    [TestCase("LuaMVehicleHumvee", true)]
    [TestCase("LuaMVehicleSPPVanOneMan", true)]
    [TestCase("LuaMVehicleTank", true)]
    [TestCase("LuaMVehicleBuggy", false)]
    public async Task CrewProtectionFollowsSeat(string proto, bool protectedCrew)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var strip = server.System<StrippableSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entities.SpawnEntity(proto, map.GridCoords);
            var driver = Seat(entities, buckle, vehicle, 0);
            var rider = Seat(entities, buckle, vehicle, 1);
            var outsider = entities.SpawnEntity("MobHuman", map.GridCoords);
            var target = entities.GetComponent<StrippableComponent>(rider);

            float Exposure(EntityUid uid)
            {
                var ev = new GetExplosionResistanceEvent("Default");
                entities.EventBus.RaiseLocalEvent(uid, ref ev);
                return ev.DamageCoefficient;
            }

            Assert.That(strip.TryOpenStrippingUi(outsider, (rider, target), true), Is.False);
            Assert.That(strip.CanAccessStrip(driver, rider), Is.True);
            Assert.That(Exposure(vehicle), Is.Positive);
            Assert.That(Exposure(rider), Is.EqualTo(protectedCrew ? 0f : 1f));
            buckle.Unbuckle(rider, null);
            Assert.That(strip.CanAccessStrip(outsider, rider), Is.True);
            Assert.That(Exposure(rider), Is.Positive);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HoverProtectionIsIndependentOfMovement()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var bike = entities.SpawnEntity("VehicleLuaMHoverbike", map.GridCoords);
            var rider = Seat(entities, buckle, bike, 0);
            var outsider = entities.SpawnEntity("MobHuman", map.GridCoords);
            Assert.That(entities.HasComponent<VehicleCrewProtectionComponent>(bike), Is.False);
            var protection = entities.EnsureComponent<VehicleCrewProtectionComponent>(bike);
            protection.ExplosionDamageCoefficient = 0.25f;
            protection.Modifiers = new DamageModifierSet();
            protection.Modifiers.Coefficients["Blunt"] = 0.5f;

            var explosion = new GetExplosionResistanceEvent("Default");
            entities.EventBus.RaiseLocalEvent(rider, ref explosion);
            Assert.That(explosion.DamageCoefficient, Is.EqualTo(0.25f));

            FixedPoint2 BluntFrom(EntityUid source)
            {
                var damage = new DamageSpecifier();
                damage.DamageDict["Blunt"] = 10;
                var ev = new DamageModifyEvent(damage, source);
                entities.EventBus.RaiseLocalEvent(rider, ev);
                return ev.Damage.GetTotal();
            }

            Assert.That(BluntFrom(outsider), Is.EqualTo(FixedPoint2.New(5)));
            Assert.That(BluntFrom(rider), Is.EqualTo(FixedPoint2.New(10)));
            buckle.Unbuckle(rider, null);
            Assert.That(BluntFrom(outsider), Is.EqualTo(FixedPoint2.New(10)));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FullVehicleCannotReplaceDriverAndEmptyCrewUnlocksDoors()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var seats = server.System<VehicleSeatsSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entities.SpawnEntity("LuaMVehicleBuggyOneMan", map.GridCoords);
            var driver = Seat(entities, buckle, vehicle, 0);
            var passenger = Seat(entities, buckle, vehicle, 1);
            var outsider = entities.SpawnEntity("MobHuman", map.GridCoords);
            var layout = entities.GetComponent<VehicleSeatsComponent>(vehicle);
            Assert.That(buckle.TryBuckle(outsider, outsider, vehicle), Is.False);
            Assert.That(layout.Driver, Is.EqualTo(driver));

            // LuaM-start
            // Место успели занять после открытия меню.
            var engine = entities.GetComponent<VehicleEngineComponent>(vehicle);
            engine.EngineOn = true;
            seats.RequestSwitchSeat((vehicle, layout), driver, 1);
            Assert.That(engine.EngineOn, Is.True);
            Assert.That(engine.Exiting, Is.Null);
            // LuaM-end
            buckle.Unbuckle(passenger, null);
            Assert.That(seats.SwitchSeat((vehicle, layout), outsider, 1), Is.False);
            entities.EventBus.RaiseLocalEvent(vehicle, new VehicleLockActionEvent { Performer = driver });
            Assert.That(layout.Locked, Is.True);
            Assert.That(seats.SwitchSeat((vehicle, layout), driver, 1), Is.True);
            Assert.That(layout.Locked, Is.False);
            Assert.That(layout.Driver, Is.Null);
            Assert.That(layout.Gunner, Is.Null);
        });

        await pair.CleanReturnAsync();
    }

    // LuaM-start
    [Test]
    public async Task VehicleTrunksAndBuggyMount()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var factory = server.ResolveDependency<IComponentFactory>();
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            foreach (var proto in prototypes.EnumeratePrototypes<EntityPrototype>())
            {
                if (proto.Abstract || !proto.TryComp<VehicleSeatsComponent>(out _, factory))
                    continue;

                var large = proto.ID == "LuaMVehicleHumveeTransport" || proto.ID.StartsWith("LuaMVehicleTank");
                Assert.That(proto.TryComp<StorageComponent>(out var trunk, factory), Is.True, proto.ID);
                Assert.That(trunk!.Grid, Is.EqualTo(new[] { new Box2i(0, 0, large ? 15 : 9, 7) }), proto.ID);
                Assert.That(trunk.ClickInsert || trunk.OpenOnActivate, Is.False, proto.ID);
            }

            var buggy = entities.SpawnEntity("LuaMVehicleBuggy", map.GridCoords);
            var module = entities.SpawnEntity("LuaMBuggyTurretGunnery", map.GridCoords);
            var containers = server.System<SharedContainerSystem>();
            var mount = containers.GetContainer(buggy, "turret");
            var item = entities.GetComponent<HardpointItemComponent>(module);
            Assert.That(item.Family, Is.EqualTo(entities.GetComponent<HardpointSlotsComponent>(buggy).Family));
            Assert.That(containers.Insert(module, mount), Is.True);
            Assert.That(server.System<HardpointSystem>().TryGetWeapon(buggy, HardpointType.Cannon, out var selected, out _), Is.True);
            Assert.That(selected, Is.EqualTo(module));
            Assert.That(entities.GetComponent<BallisticAmmoProviderComponent>(module).Count, Is.Positive);
            Assert.That(entities.GetComponent<StorageComponent>(buggy).StoredItems, Is.Empty);

            var gunner = Seat(entities, server.System<SharedBuckleSystem>(), buggy, 1);
            var selection = new LuaMGetGunEvent();
            entities.EventBus.RaiseLocalEvent(gunner, ref selection);
            Assert.That(selection.Gun, Is.EqualTo(module));
            Assert.That(entities.GetComponent<GunComponent>(module).SelectedMode, Is.EqualTo(SelectiveFire.Burst));

            var rider = Seat(entities, server.System<SharedBuckleSystem>(), buggy, 0);
            var eye = entities.GetComponent<EyeComponent>(rider);
            Assert.That(eye.PvsScale, Is.GreaterThan(entities.GetComponent<VehicleSeatsComponent>(buggy).Zoom.X));
            server.System<SharedContentEyeSystem>().UpdatePvsScale(rider);
            Assert.That(eye.PvsScale, Is.GreaterThan(1.5f));
            server.System<SharedBuckleSystem>().Unbuckle(rider, rider);
            Assert.That(eye.PvsScale, Is.EqualTo(1f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TrunkClosesWhenLeavingVehicle()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var player = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var map = pair.TestMap!;
        var ui = server.System<SharedUserInterfaceSystem>();
        var key = StorageComponent.StorageUiKey.Key;
        EntityUid car = default;
        await server.WaitAssertion(() =>
        {
            car = entities.SpawnEntity("LuaMVehicleHumveeTransport", new EntityCoordinates(map.Grid, 2f, 0.5f));
            var cargo = entities.SpawnEntity("Crowbar", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(car, cargo, out _), Is.True);
        });
        await pair.RunTicksSync(10);
        var netCar = entities.GetNetEntity(car);
        var netPlayer = entities.GetNetEntity(player);
        await server.WaitAssertion(() =>
        {
            var open = server.ResolveDependency<ILocalizationManager>().GetString("luam-vehicle-trunk-open");
            var verbs = server.System<SharedVerbSystem>().GetLocalVerbs(car, player, typeof(ActivationVerb));
            verbs.Single(v => v.Text == open).Act();
            Assert.That(ui.IsUiOpen(car, key, player), Is.True);
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
            Assert.That(client.System<SharedUserInterfaceSystem>().IsUiOpen(client.EntMan.GetEntity(netCar), key,
                client.EntMan.GetEntity(netPlayer)), Is.True));
        await server.WaitPost(() => server.System<SharedTransformSystem>().SetLocalPosition(player, new Vector2(-2f, 0.5f)));
        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate);
        await server.WaitAssertion(() => Assert.That(ui.IsUiOpen(car, key, player), Is.False));
        await client.WaitAssertion(() =>
            Assert.That(client.System<SharedUserInterfaceSystem>().IsUiOpen(client.EntMan.GetEntity(netCar), key,
                client.EntMan.GetEntity(netPlayer)), Is.False));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SportsCarWindowsAndDriverControls()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var buckle = server.System<SharedBuckleSystem>();
        var actions = server.System<SharedActionsSystem>();
        EntityUid car = default;
        await server.WaitAssertion(() =>
        {
            car = entities.SpawnEntity("LuaMVehicleSport", entities.GetComponent<TransformComponent>(driver).Coordinates);
            Assert.That(buckle.TryBuckle(driver, driver, car));
            var passenger = Seat(entities, buckle, car, 1);
            void CheckWindows(EntityUid user, bool open)
            {
                var blast = new GetExplosionResistanceEvent("Default");
                entities.EventBus.RaiseLocalEvent(user, ref blast);
                Assert.That(blast.DamageCoefficient, Is.EqualTo(open ? 1f : 0.75f));
                var gun = new LuaMGetGunEvent();
                entities.EventBus.RaiseLocalEvent(user, ref gun);
                Assert.That(gun.BlockFallback, Is.EqualTo(!open));
                var melee = new GetMeleeWeaponEvent();
                entities.EventBus.RaiseLocalEvent(user, melee);
                Assert.That(melee.Handled && melee.Weapon == null);
                Assert.That(actions.GetActions(user).Single(a => a.Comp is InstantActionComponent
                    { Event: VehicleWindowsActionEvent }).Comp.Toggled, Is.EqualTo(open));
            }

            CheckWindows(passenger, false);
            entities.EventBus.RaiseLocalEvent(car, new VehicleWindowsActionEvent { Performer = passenger });
            CheckWindows(driver, true);
            CheckWindows(passenger, true);
            var raise = server.ResolveDependency<ILocalizationManager>().GetString("luam-vehicle-windows-up");
            server.System<SharedVerbSystem>().GetLocalVerbs(car, driver, typeof(Verb)).Single(v => v.Text == raise).Act();
            CheckWindows(passenger, false);

            var (id, action) = actions.GetActions(driver).Single(a => a.Comp is InstantActionComponent
                { Event: VehicleCursorSteeringActionEvent });
            entities.EventBus.RaiseLocalEvent(car, new VehicleCursorSteeringActionEvent { Performer = driver, Action = (id, action) });
            server.System<SharedCombatModeSystem>().SetInCombatMode(driver, true);
        });
        await pair.RunTicksSync(10);
        var netCar = entities.GetNetEntity(car);
        await client.WaitPost(() => client.EntMan.RaisePredictiveEvent(new VehicleSteeringEvent(netCar, MathF.PI / 2)));
        await pair.RunTicksSync(8);
        await server.WaitAssertion(() =>
        {
            StartEngine(entities, server.ResolveDependency<IGameTiming>(), car);
            var seats = entities.GetComponent<VehicleSeatsComponent>(car);
            var input = entities.GetComponent<InputMoverComponent>(driver);
            var mover = server.System<GridVehicleMoverSystem>();
            input.HeldMoveButtons = MoveButtons.Up;
            Assert.That(mover.GetInput(car, seats), Is.EqualTo((1f, 1f, false)));
            input.HeldMoveButtons = MoveButtons.Right | MoveButtons.Walk;
            Assert.That(mover.GetInput(car, seats), Is.EqualTo((0f, -1f, true)));
            server.System<SharedCombatModeSystem>().SetInCombatMode(driver, false);
            input.HeldMoveButtons = MoveButtons.Up;
            Assert.That(mover.GetInput(car, seats), Is.EqualTo((1f, 0f, false)));
            buckle.Unbuckle(driver, null);
            Assert.That(seats.CursorSteering, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("LuaMVehicleSport", 1.26f)]
    [TestCase("LuaMVehicleCoupe", 1.12f)]
    public async Task SportsCarStartsWithCrewAndReplicatesPaint(string proto, float pitch)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var buckle = server.System<SharedBuckleSystem>();
        var tint = Color.FromHex("#CC3366");
        EntityUid car = default;
        EntityUid tool = default;
        await server.WaitAssertion(() =>
        {
            var coords = entities.GetComponent<TransformComponent>(driver).Coordinates;
            car = entities.SpawnEntity(proto, coords.Offset(new Vector2(1.25f, 0)));
            tool = entities.SpawnEntity("SprayPainter", coords);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(driver, tool, checkActionBlocker: false));
            var painter = entities.GetComponent<SprayPainterComponent>(tool);
            painter.SelectedDecalColor = Color.Green;
            painter.VehicleSprayTime = TimeSpan.FromSeconds(0.1);
            Assert.That(server.System<SharedUserInterfaceSystem>().TryOpenUi(tool, SprayPainterUiKey.Key, driver));
        });

        await pair.RunTicksSync(10);
        var netCar = entities.GetNetEntity(car);
        var netTool = entities.GetNetEntity(tool);
        await client.WaitPost(() => client.System<SharedUserInterfaceSystem>().ClientSendUiMessage(
            client.EntMan.GetEntity(netTool), SprayPainterUiKey.Key, new SprayPainterVehicleColorMessage("CC3366")));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() =>
        {
            var use = new InteractUsingEvent(driver, tool, car, entities.GetComponent<TransformComponent>(car).Coordinates);
            entities.EventBus.RaiseLocalEvent(car, use);
            Assert.That(use.Handled);
        });
        await pair.RunTicksSync(20);
        await server.WaitPost(() =>
        {
            var damage = new DamageSpecifier();
            damage.DamageDict["Blunt"] = 350;
            server.System<DamageableSystem>().TryChangeDamage(car, damage, ignoreResistances: true);
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            var uid = client.EntMan.GetEntity(netCar);
            var sprite = client.EntMan.GetComponent<Robust.Client.GameObjects.SpriteComponent>(uid);
            var sprites = client.System<Robust.Client.GameObjects.SpriteSystem>();
            Assert.That(sprite.Scale, Is.EqualTo(new Vector2(1.1f)));
            using var children = client.EntMan.GetComponent<TransformComponent>(uid).ChildEnumerator;
            var interiorScale = Vector2.Zero;
            while (children.MoveNext(out var child))
            {
                if (client.EntMan.GetComponent<MetaDataComponent>(child).EntityPrototype?.ID == "LuaMVehicleInteriorVisual")
                    interiorScale = client.EntMan.GetComponent<Robust.Client.GameObjects.SpriteComponent>(child).Scale;
            }
            Assert.That(interiorScale, Is.EqualTo(sprite.Scale));
            foreach (var key in new[] { "damaged", "damaged-cover" })
            {
                Assert.That(sprites.TryGetLayer((uid, sprite), key, out var overlay, false), Is.True);
                Assert.That(overlay!.Visible, Is.True, key);
            }
            foreach (var key in new[] { "paint", "cover_paint", "door_paint", "accent", "cover_accent" })
            {
                Assert.That(sprites.TryGetLayer((uid, sprite), key, out var layer, false), Is.True);
                var expected = key.EndsWith("accent") ? Color.InterpolateBetween(Color.White, tint, 0.75f) : tint;
                Assert.That(layer!.Color.WithAlpha(1f), Is.EqualTo(expected), key);
            }
        });

        await server.WaitAssertion(() =>
        {
            entities.DeleteEntity(tool);
            Assert.That(buckle.TryBuckle(driver, driver, car), Is.True);
            var engine = entities.GetComponent<VehicleEngineComponent>(car);
            Assert.That(engine.EngineOn, Is.True);
            Assert.That(engine.StartStream, Is.Not.Null);
            var start = entities.GetComponent<AudioComponent>(engine.StartStream!.Value);
            Assert.That(start.Params.Pitch, Is.EqualTo(pitch).Within(0.001f));
            var passenger = Seat(entities, buckle, car, 1);
            Assert.That(entities.GetComponent<VehicleOccupantComponent>(passenger).Role, Is.EqualTo(VehicleSeatRole.Passenger));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("LuaMVehicleHumvee")]
    [TestCase("LuaMVehicleBuggy")]
    public async Task BrakeLightsFollowDriverAndSpotlight(string proto)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var player = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var entities = server.ResolveDependency<IEntityManager>();
        EntityUid vehicle = default;
        EntityUid driver = default;
        await server.WaitPost(() =>
        {
            var coords = entities.GetComponent<TransformComponent>(player).Coordinates;
            vehicle = entities.SpawnEntity(proto, coords.Offset(new Vector2(1.5f, 0f)));
            driver = Seat(entities, server.System<SharedBuckleSystem>(), vehicle, 0);
            StartEngine(entities, server.ResolveDependency<IGameTiming>(), vehicle);
        });

        async Task Check(bool lights, MoveButtons input, float speed, float expectedAlpha)
        {
            await server.WaitPost(() =>
            {
                var light = entities.GetComponent<VehicleSpotlightComponent>(vehicle);
                light.Enabled = lights;
                entities.Dirty(vehicle, light);
                entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = input;
                var mover = entities.GetComponent<GridVehicleMoverComponent>(vehicle);
                mover.CurrentSpeed = speed;
                entities.Dirty(vehicle, mover);
            });

            await pair.RunTicksSync(10);
            var netVehicle = entities.GetNetEntity(vehicle);
            await client.WaitAssertion(() =>
            {
                var uid = client.EntMan.GetEntity(netVehicle);
                var sprites = client.System<Robust.Client.GameObjects.SpriteSystem>();
                if (proto == "LuaMVehicleBuggy")
                {
                    using var children = client.EntMan.GetComponent<TransformComponent>(uid).ChildEnumerator;
                    while (children.MoveNext(out var child))
                    {
                        if (client.EntMan.GetComponent<MetaDataComponent>(child).EntityPrototype?.ID != "LuaMVehicleBuggyOverlayVisual")
                            continue;

                        uid = child;
                        break;
                    }
                }

                var sprite = client.EntMan.GetComponent<Robust.Client.GameObjects.SpriteComponent>(uid);
                Assert.That(sprites.TryGetLayer((uid, sprite), "headlights", out var front, false), Is.True);
                Assert.That(sprites.TryGetLayer((uid, sprite), "taillights", out var rear, false), Is.True);
                Assert.That(front!.Visible, Is.EqualTo(lights));
                Assert.That(rear!.Visible, Is.EqualTo(expectedAlpha > 0f));
                if (expectedAlpha > 0f)
                    Assert.That(rear.Color.A, Is.EqualTo(expectedAlpha).Within(0.01f));
            });
        }

        await Check(false, MoveButtons.None, 0f, 0f);
        await Check(true, MoveButtons.None, 0f, 0.36f);
        await Check(true, MoveButtons.Walk, 0f, 1f);
        await Check(true, MoveButtons.None, 0f, 0.36f);
        await Check(false, MoveButtons.Walk, 0f, 1f);
        await Check(false, MoveButtons.None, 0f, 0f);
        await Check(false, MoveButtons.None, 5f, 1f);

        await server.WaitPost(() =>
        {
            entities.DeleteEntity(vehicle);
            entities.DeleteEntity(driver);
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    // LuaM-start
    [TestCase(false)]
    [TestCase(true)]
    public async Task HumveeCrossesGridEdgeInOneTick(bool nextGrid)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var transforms = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();
        var destination = map.MapUid;
        EntityUid vehicle = default;

        await server.WaitPost(() =>
        {
            void EnableGravity(EntityUid grid)
            {
                var gravity = entities.EnsureComponent<GravityComponent>(grid);
                gravity.Enabled = gravity.Inherent = true;
                entities.Dirty(grid, gravity);
            }

            EnableGravity(map.Grid);
            if (nextGrid)
            {
                // Соседние тайлы в мире, сильно разные локальные координаты.
                var maps = server.System<SharedMapSystem>();
                var other = maps.CreateGridEntity(map.MapId);
                destination = other.Owner;
                transforms.SetWorldPosition(destination, new Vector2(80f, 0f));
                maps.SetTile(destination, other.Comp, new Vector2i(-80, -1), map.Tile.Tile);
                EnableGravity(destination);
            }

            vehicle = entities.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, 0.5f, 0.01f));
            entities.GetComponent<GridVehicleMoverComponent>(vehicle).CurrentSpeed = 6f;
        });

        await pair.RunTicksSync(1);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(vehicle);
            var position = transforms.GetWorldPosition(vehicle);
            Assert.That(entities.GetComponent<TransformComponent>(vehicle).ParentUid, Is.EqualTo(destination));
            Assert.That(position.X, Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(position.Y, Is.InRange(-0.6f, 0f));
            Assert.That(mover.Floating, Is.EqualTo(!nextGrid));
            if (nextGrid)
                Assert.That(mover.CurrentSpeed, Is.GreaterThan(4f));
            else
                Assert.That(entities.GetComponent<PhysicsComponent>(vehicle).LinearVelocity.Y, Is.LessThan(-4f));

            entities.DeleteEntity(vehicle);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HumveeSoundsBothRailingsInOneImpact()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();
        EntityUid vehicle = default;
        EntityUid left = default;
        EntityUid right = default;

        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            vehicle = entities.SpawnEntity("LuaMVehicleHumvee", map.GridCoords);
            left = entities.SpawnEntity("Railing", new EntityCoordinates(map.Grid, -0.5f, -1.5f));
            right = entities.SpawnEntity("Railing", new EntityCoordinates(map.Grid, 0.5f, -1.5f));
            entities.GetComponent<GridVehicleMoverComponent>(vehicle).CurrentSpeed = 8f;
        });

        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate / 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(left), Is.False);
            Assert.That(entities.EntityExists(right), Is.False);
            var impacts = new List<float>();
            var query = entities.EntityQueryEnumerator<AudioComponent, TransformComponent>();
            while (query.MoveNext(out _, out var audio, out var transform))
            {
                var file = audio.FileName;
                if (transform.GridUid == map.Grid.Owner && file.Contains("/vehicle_crash_"))
                    impacts.Add(transform.LocalPosition.X);
            }

            Assert.That(impacts, Is.EquivalentTo(new[] { -0.5f, 0.5f }));
            entities.DeleteEntity(vehicle);
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task HandbrakeAllowsThrottleInBothDirectionsAndCoastsToStop()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var timing = server.ResolveDependency<IGameTiming>();
        EntityUid driver = default, car = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            car = entities.SpawnEntity("LuaMVehicleSport", new EntityCoordinates(map.Grid, Vector2.Zero));
            driver = Seat(entities, server.System<SharedBuckleSystem>(), car, 0);
            StartEngine(entities, timing, car);
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Walk | MoveButtons.Up | MoveButtons.Left;
        });

        var first = timing.TickRate / 3;
        await pair.RunTicksSync(first);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            Assert.That(mover.CurrentSpeed, Is.Positive);
            Assert.That(mover.DriftDegrees, Is.Zero);
        });
        await pair.RunTicksSync(timing.TickRate - first);
        var speed = 0f;
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            speed = mover.CurrentSpeed;
            Assert.That(speed, Is.InRange(3.5f, mover.Acceleration * 0.8f));
            Assert.That(MathF.Abs(mover.AngularVelocityDegrees), Is.LessThanOrEqualTo(mover.MaxRotationSpeedDegrees));
            Assert.That(MathF.Abs(mover.DriftDegrees), Is.InRange(0.1f, 25f));
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Walk;
        });
        await pair.RunTicksSync(1);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            Assert.That(mover.CurrentSpeed, Is.InRange(0.1f, speed - 0.001f));
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Walk | MoveButtons.Down;
        });
        await pair.RunTicksSync(timing.TickRate * 2);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            Assert.That(mover.CurrentSpeed, Is.InRange(-mover.MaxReverseSpeed * 0.75f, -0.5f));
            Assert.That(mover.DriftDegrees, Is.Zero);

            // На полном ходу ручник должен гасить скорость даже под газом, но без рывка.
            mover.CurrentSpeed = mover.MaxSpeed;
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Walk | MoveButtons.Up;
        });
        await pair.RunTicksSync(first);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            Assert.That(mover.CurrentSpeed, Is.InRange(mover.MaxSpeed * 0.8f, mover.MaxSpeed - 0.5f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HumveeReversesAfterDriftingIntoWallAt45Degrees()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();
        EntityUid vehicle = default;
        EntityUid driver = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            vehicle = entities.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            driver = Seat(entities, buckle, vehicle, 0);
            for (var x = -6; x <= 6; x++)
                entities.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, new Vector2(x + 0.5f, -2.5f)));

            server.System<SharedTransformSystem>().SetLocalRotation(vehicle, Angle.FromDegrees(45));
            StartEngine(entities, timing, vehicle);
            var mover = entities.GetComponent<GridVehicleMoverComponent>(vehicle);
            mover.CurrentSpeed = 12f;
            mover.DriftDegrees = 40f;
        });

        await pair.RunTicksSync(timing.TickRate / 2);
        var stopped = 0f;
        await server.WaitAssertion(() =>
        {
            stopped = entities.GetComponent<TransformComponent>(vehicle).LocalPosition.Y;
            var front = HullVertices(entities, vehicle).Min(p => Angle.FromDegrees(45).RotateVec(p).Y);
            var gap = stopped + front + 2f;
            Assert.That(gap, Is.InRange(0f, entities.GetComponent<GridVehicleMoverComponent>(vehicle).ProbeStep + 2f * PhysicsConstants.PolygonRadius));
            Assert.That(entities.GetComponent<GridVehicleMoverComponent>(vehicle).CurrentSpeed, Is.Zero);
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Down;
        });

        await pair.RunTicksSync(timing.TickRate);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TransformComponent>(vehicle).LocalPosition.Y, Is.GreaterThan(stopped + 0.5f));
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task BaseHumveeHasNoTurret()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var hardpoints = server.System<HardpointSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            Assert.That(hardpoints.GetSlotItem(vehicle, "turret"), Is.Null);
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out _, out _), Is.False);
            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    // LuaM-start
    [TestCase("LuaMVehicleHumveeARC", 1, 4, 1.5f)]
    [TestCase("LuaMVehicleSPPVan", 1, 2, 1.5f)]
    [TestCase("LuaMVehicleTank", 2, 1, 2f)]
    public async Task ProtectedCrewCanOnlyFireSelectedTurret(string proto, int passengerSeat, int gunnerSeat, float maxMuzzle)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var hardpoints = server.System<HardpointSystem>();
        var xformSys = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity(proto, new MapCoordinates(Vector2.Zero, map.MapId));
            var passenger = Seat(entMan, buckle, vehicle, passengerSeat);
            var gunner = Seat(entMan, buckle, vehicle, gunnerSeat);
            var target = new EntityCoordinates(map.MapUid, new Vector2(10f, 0f));

            var personal = entMan.SpawnEntity("WeaponPistolViper", map.GridCoords);
            var personalGun = entMan.GetComponent<GunComponent>(personal);
            foreach (var user in new[] { passenger, gunner })
            {
                var shot = new ShotAttemptedEvent { User = user, Used = (personal, personalGun) };
                entMan.EventBus.RaiseLocalEvent(user, ref shot);
                Assert.That(shot.Cancelled, Is.True);
            }

            var passengerEv = new LuaMGetShootOriginEvent(personal, target);
            entMan.EventBus.RaiseLocalEvent(passenger, ref passengerEv);
            Assert.That(passengerEv.Origin, Is.Null);
            var selection = new LuaMGetGunEvent();
            entMan.EventBus.RaiseLocalEvent(passenger, ref selection);
            Assert.That(selection.BlockFallback, Is.True);
            Assert.That(selection.Gun, Is.Null);

            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var cannon, out var gun), Is.True);
            var attempt = new ShotAttemptedEvent { User = passenger, Used = (cannon!.Value, gun!) };
            entMan.EventBus.RaiseLocalEvent(passenger, ref attempt);
            Assert.That(attempt.Cancelled, Is.True);
            var allowed = new ShotAttemptedEvent { User = gunner, Used = attempt.Used };
            entMan.EventBus.RaiseLocalEvent(gunner, ref allowed);
            Assert.That(allowed.Cancelled, Is.False);
            // LuaM-end
            var gunnerEv = new LuaMGetShootOriginEvent(cannon!.Value, target);
            entMan.EventBus.RaiseLocalEvent(gunner, ref gunnerEv);
            Assert.That(gunnerEv.Origin, Is.Not.Null);
            var muzzle = xformSys.ToMapCoordinates(gunnerEv.Origin!.Value).Position;
            Assert.That(muzzle, Is.Not.EqualTo(xformSys.GetWorldPosition(gunner)));
            Assert.That(muzzle.Length(), Is.LessThan(maxMuzzle));

            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("LuaMVehicleTank", 0, false, false)]
    [TestCase("LuaMVehicleTank", 2, false, false)]
    [TestCase("LuaMVehicleTankOneMan", 0, false, false)]
    [TestCase("LuaMVehicleHumvee", 1, true, false)]
    [TestCase("LuaMVehicleBuggy", 1, true, true)]
    public async Task OccupantHandsAndMelee(string proto, int seat, bool hasFreeHand, bool canMelee)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var hands = server.System<SharedHandsSystem>();
        var melee = server.System<SharedMeleeWeaponSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity(proto, new MapCoordinates(Vector2.Zero, map.MapId));
            var occupant = Seat(entMan, buckle, vehicle, seat);

            var free = 0;
            foreach (var hand in hands.EnumerateHands(occupant))
            {
                if (hand.HeldEntity == null)
                    free++;
            }

            Assert.That(free > 0, Is.EqualTo(hasFreeHand));
            Assert.That(melee.TryGetWeapon(occupant, out _, out _), Is.EqualTo(canMelee));

            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TankMuzzleSitsOnDrawnBarrel()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var hardpoints = server.System<HardpointSystem>();
        var xformSys = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity("LuaMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            var gunner = Seat(entMan, buckle, vehicle, 1);
            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            turret.Rotation = new Angle(MathF.PI / 2f);
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var cannon, out _), Is.True);

            // -- Корпус смотрит на юг (ось башни -1, 0 px), ствол на восток: в ракурсе East дуло нарисовано в 40, 6 px от центра башни
            var expected = new Vector2(39f, 6f) / 32f;

            var flash = new LuaMGetMuzzleFlashOriginEvent();
            entMan.EventBus.RaiseLocalEvent(cannon!.Value, ref flash);
            Assert.That(flash.Origin, Is.Not.Null);
            Assert.That(Vector2.Distance(xformSys.ToMapCoordinates(flash.Origin!.Value).Position, expected), Is.LessThan(0.01f));

            var shot = new LuaMGetShootOriginEvent(cannon.Value, new EntityCoordinates(map.MapUid, new Vector2(10f, 0.2f)));
            entMan.EventBus.RaiseLocalEvent(gunner, ref shot);
            Assert.That(shot.Origin, Is.Not.Null);
            Assert.That(Vector2.Distance(xformSys.ToMapCoordinates(shot.Origin!.Value).Position, expected), Is.LessThan(0.01f));

            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TurretHoldsAimWhileHullMovesAndTurns()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var turretSys = server.System<VehicleTurretSystem>();
        var xformSys = server.System<SharedTransformSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        Angle aimed = default;

        await server.WaitPost(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            turretSys.AimAt((vehicle, turret), new MapCoordinates(new Vector2(6f, 0f), map.MapId));
        });

        await pair.RunTicksSync(timing.TickRate * 2);

        await server.WaitPost(() =>
        {
            aimed = turretSys.GetWorldRotation(vehicle, entMan.GetComponent<VehicleTurretComponent>(vehicle));
            Assert.That(Math.Abs(Angle.ShortestDistance(aimed, new Vector2(1f, 0f).ToWorldAngle()).Degrees), Is.LessThan(2));
            xformSys.SetWorldPositionRotation(vehicle, new Vector2(0f, 3f), new Angle(MathF.PI / 2f));
        });

        await pair.RunTicksSync(timing.TickRate);

        await server.WaitAssertion(() =>
        {
            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            Assert.That(Math.Abs(Angle.ShortestDistance(turretSys.GetWorldRotation(vehicle, turret), aimed).Degrees), Is.LessThan(3));
            Assert.That(turretSys.IsAligned((vehicle, turret), new MapCoordinates(new Vector2(6f, 3f), map.MapId)), Is.True);
            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TurretKeepsWorldAimWhenVehicleChangesParent()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var turretSys = server.System<VehicleTurretSystem>();
        var xformSys = server.System<SharedTransformSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        MapCoordinates target = default;

        await server.WaitPost(() =>
        {
            xformSys.SetLocalRotation(map.Grid, new Angle(MathF.PI / 2f));
            vehicle = entMan.SpawnEntity("LuaMVehicleTank", map.GridCoords);
            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            target = new MapCoordinates(xformSys.GetWorldPosition(vehicle) + new Vector2(6f, 0f), map.MapId);
            turretSys.AimAt((vehicle, turret), target);
        });

        await pair.RunTicksSync(timing.TickRate * 2);

        await server.WaitPost(() =>
        {
            Assert.That(turretSys.IsAligned((vehicle, entMan.GetComponent<VehicleTurretComponent>(vehicle)), target), Is.True);
            xformSys.SetParent(vehicle, map.MapUid);
        });

        await pair.RunTicksSync(timing.TickRate);

        await server.WaitAssertion(() =>
        {
            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            Assert.That(entMan.GetComponent<TransformComponent>(vehicle).ParentUid, Is.EqualTo(map.MapUid));
            Assert.That(turretSys.IsAligned((vehicle, turret), target), Is.True);
            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("MobSyndicateNavalOperatorVoid")]
    [TestCase("MobVoidBaseTSFD")]
    public async Task ArcTurretFiresAtHostiles(string hostile)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var hardpoints = server.System<HardpointSystem>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        EntityUid cannon = default;
        var before = 0;

        await server.WaitAssertion(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleHumveeARC", new MapCoordinates(Vector2.Zero, map.MapId));
            var deploy = entMan.GetComponent<VehicleDeployableComponent>(vehicle);
            deploy.Deployed = true;
            entMan.Dirty(vehicle, deploy);
            Seat(entMan, buckle, vehicle, 0);

            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var weapon, out _), Is.True);
            cannon = weapon!.Value;
            before = entMan.GetComponent<BallisticAmmoProviderComponent>(cannon).Count;

            entMan.SpawnEntity(hostile, new MapCoordinates(new Vector2(4f, 0f), map.MapId));
        });

        await pair.RunTicksSync(timing.TickRate * 3);

        await server.WaitAssertion(() =>
        {
            var after = entMan.GetComponent<BallisticAmmoProviderComponent>(cannon).Count;
            Assert.That(after, Is.LessThan(before));
        });

        await pair.CleanReturnAsync();
    }

    // LuaM-start
    [TestCase(0)]
    [TestCase(90)]
    public async Task BuggyExitsAwayFromBlockedDoor(int degrees)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var buckle = server.System<SharedBuckleSystem>();
        var transforms = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();
        var turn = Angle.FromDegrees(degrees);
        EntityUid buggy = default;
        EntityUid driver = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            buggy = entities.SpawnEntity("LuaMVehicleBuggy", map.GridCoords);
            transforms.SetLocalRotation(buggy, turn);
            driver = Seat(entities, buckle, buggy, 0);
            for (var y = -2; y <= 1; y++)
                entities.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, turn.RotateVec(new Vector2(1.5f, y + 0.5f))));
        });
        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate);
        await server.WaitAssertion(() =>
        {
            Assert.That(buckle.TryUnbuckle(driver, driver), Is.True);
            var delta = transforms.GetWorldPosition(driver) - transforms.GetWorldPosition(buggy);
            Assert.That((-turn).RotateVec(delta).X, Is.LessThan(-1f));
            Assert.That(entities.GetComponent<BuckleComponent>(driver).Buckled, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BlockedBuggyKeepsDriverUntilThereIsRoomToExit()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var buckle = server.System<SharedBuckleSystem>();
        var map = await pair.CreateTestMap();
        EntityUid buggy = default;
        EntityUid driver = default;
        var walls = new List<EntityUid>();
        EntityUid passenger = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            buggy = entities.SpawnEntity("LuaMVehicleBuggy", map.GridCoords);
            driver = Seat(entities, buckle, buggy, 0);
            passenger = Seat(entities, buckle, buggy, 1);
            for (var x = -2; x <= 1; x++)
            for (var y = -3; y <= 2; y++)
            {
                if (x is -1 or 0 && y is >= -2 and <= 1)
                    continue;

                var uid = entities.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, x + 0.5f, y + 0.5f));
                if (x == 1 && y is -1 or 0)
                    walls.Add(uid);
            }
        });
        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate);
        await server.WaitAssertion(() =>
        {
            int DoorSounds()
            {
                var count = 0;
                var sounds = entities.EntityQueryEnumerator<AudioComponent, TransformComponent>();
                while (sounds.MoveNext(out _, out var sound, out var transform))
                {
                    var file = sound.FileName;
                    if (transform.GridUid == map.Grid.Owner && file.EndsWith("vehicle_door_close.ogg"))
                        count++;
                }
                return count;
            }

            Assert.That(buckle.TryUnbuckle(driver, driver), Is.False);
            Assert.That(entities.GetComponent<BuckleComponent>(driver).BuckledTo, Is.EqualTo(buggy));
            var text = server.ResolveDependency<ILocalizationManager>().GetString("luam-vehicle-verb-eject",
                ("target", Identity.Entity(passenger, entities)));
            var eject = server.System<SharedVerbSystem>().GetLocalVerbs(passenger, driver, typeof(AlternativeVerb))
                .Single(v => v.Text == text);
            eject.Act();
            Assert.That(entities.GetComponent<BuckleComponent>(passenger).BuckledTo, Is.EqualTo(buggy));
            Assert.That(DoorSounds(), Is.Zero);
            foreach (var wall in walls)
                entities.DeleteEntity(wall);

            Assert.That(buckle.TryUnbuckle(driver, driver), Is.True);
            Assert.That(DoorSounds(), Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task DriverExitsAfterEngineStops()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        EntityUid driver = default;
        TimeSpan exitDelay = default;

        await server.WaitPost(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            driver = Seat(entMan, buckle, vehicle, 0);
        });

        await pair.RunTicksSync(timing.TickRate);

        await server.WaitAssertion(() =>
        {
            var engine = entMan.GetComponent<VehicleEngineComponent>(vehicle);
            engine.EngineOn = true;
            exitDelay = engine.ExitDelay;

            Assert.That(buckle.TryUnbuckle(driver, driver), Is.False);
            Assert.That(engine.Exiting, Is.EqualTo(driver));
            Assert.That(engine.EngineOn, Is.False);
        });

        await pair.RunTicksSync((int) (timing.TickRate * exitDelay.TotalSeconds * 0.5));
        await server.WaitAssertion(() =>
            Assert.That(entMan.GetComponent<BuckleComponent>(driver).Buckled, Is.True));

        await pair.RunTicksSync((int) (timing.TickRate * exitDelay.TotalSeconds * 0.5) + 5);
        await server.WaitAssertion(() =>
            Assert.That(entMan.GetComponent<BuckleComponent>(driver).Buckled, Is.False));

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DriverSeatSwitchWaitsForEngineStop()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var seats = server.System<VehicleSeatsSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        EntityUid driver = default;
        TimeSpan exitDelay = default;

        await server.WaitPost(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            driver = Seat(entMan, buckle, vehicle, 0);
        });

        await pair.RunTicksSync(timing.TickRate);

        await server.WaitAssertion(() =>
        {
            var engine = entMan.GetComponent<VehicleEngineComponent>(vehicle);
            engine.EngineOn = true;
            exitDelay = engine.ExitDelay;

            seats.RequestSwitchSeat((vehicle, entMan.GetComponent<VehicleSeatsComponent>(vehicle)), driver, 1);
            Assert.That(entMan.GetComponent<VehicleOccupantComponent>(driver).Seat, Is.EqualTo(0));
            Assert.That(engine.Exiting, Is.EqualTo(driver));
            Assert.That(buckle.TryUnbuckle(driver, driver), Is.False);
        });

        await pair.RunTicksSync((int) (timing.TickRate * exitDelay.TotalSeconds) + 5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<BuckleComponent>(driver).Buckled, Is.True);
            Assert.That(entMan.GetComponent<VehicleOccupantComponent>(driver).Seat, Is.EqualTo(1));
            Assert.That(entMan.GetComponent<VehicleSeatsComponent>(vehicle).Driver, Is.Null);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("MobHuman")]
    [TestCase("MobVoidBaseTSFD")]
    public async Task RamKnocksDownAndThrowsMob(string proto)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var standing = server.System<StandingStateSystem>();
        var xformSys = server.System<SharedTransformSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid mob = default;
        var start = Vector2.Zero;

        await server.WaitPost(() =>
        {
            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            gravity.Enabled = true;
            gravity.Inherent = true;
            entMan.Dirty(map.Grid, gravity);
            var mapSys = entMan.System<SharedMapSystem>();
            for (var x = -3; x <= 3; x++)
            {
                for (var y = -8; y <= 3; y++)
                {
                    mapSys.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            var vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", map.GridCoords);
            var forward = Angle.Zero.ToWorldVec();
            mob = entMan.SpawnEntity(proto, map.GridCoords.Offset(forward * 2.2f));
            start = xformSys.GetWorldPosition(mob);

            var mover = entMan.GetComponent<GridVehicleMoverComponent>(vehicle);
            mover.CurrentSpeed = 10f;
            mover.IsMoving = true;
        });

        await pair.RunTicksSync(timing.TickRate / 2);

        await server.WaitAssertion(() =>
        {
            if (entMan.HasComponent<LayingDownComponent>(mob))
                Assert.That(standing.IsDown(mob), Is.True);

            Assert.That((xformSys.GetWorldPosition(mob) - start).Length(), Is.GreaterThan(1.5f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TankCannonSwitchesLoadsAndFiresShells()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var hardpoints = server.System<HardpointSystem>();
        var shells = server.System<VehicleShellSystem>();
        var gunSys = server.System<SharedGunSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        EntityUid gunner = default;
        EntityUid cannon = default;

        await server.WaitPost(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            gunner = Seat(entMan, buckle, vehicle, 1);
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var weapon, out _), Is.True);
            cannon = weapon!.Value;
            var mag = entMan.GetComponent<VehicleShellMagazineComponent>(cannon);
            Assert.That(mag.Counts, Is.EqualTo(new[] { 12, 12, 12 }));

            var ev = new VehicleSwitchShellActionEvent { Performer = gunner };
            entMan.EventBus.RaiseLocalEvent(vehicle, ev);
            Assert.That(mag.Selected, Is.EqualTo(1));

            Assert.That(shells.TryFindShellTarget(vehicle, "TankShellHEAT", out _, out _), Is.False);
            mag.Counts[2] = 4;
            Assert.That(shells.TryFindShellTarget(vehicle, "TankShellHEAT", out var target, out var index), Is.True);
            Assert.That(index, Is.EqualTo(2));
            Assert.That(shells.AddShells(target, index, 100), Is.EqualTo(8));
        });

        await pair.RunTicksSync(timing.TickRate * 5);

        await server.WaitAssertion(() =>
        {
            var gun = entMan.GetComponent<GunComponent>(cannon);
            gunSys.AttemptShoot(gunner, cannon, gun, new EntityCoordinates(map.MapUid, new Vector2(0f, -10f)));
            var mag = entMan.GetComponent<VehicleShellMagazineComponent>(cannon);
            Assert.That(mag.Counts, Is.EqualTo(new[] { 12, 11, 12 }));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MisalignedTurretKeepsReload()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var hardpoints = server.System<HardpointSystem>();
        var gunSys = server.System<SharedGunSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        EntityUid gunner = default;

        await server.WaitPost(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            gunner = Seat(entMan, buckle, vehicle, 1);
        });

        await pair.RunTicksSync(timing.TickRate * 5);

        await server.WaitAssertion(() =>
        {
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var cannon, out var gun), Is.True);
            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            turret.Rotation = Angle.Zero;
            var mag = entMan.GetComponent<VehicleShellMagazineComponent>(cannon!.Value);
            var before = mag.Counts[mag.Selected];
            var sideways = new EntityCoordinates(map.MapUid, new Vector2(10f, 0f));
            var behind = new EntityCoordinates(map.MapUid, new Vector2(0f, 10f));

            gunSys.AttemptShoot(gunner, cannon.Value, gun!, sideways);
            gunSys.AttemptShoot(gunner, cannon.Value, gun!, behind);

            Assert.That(mag.Counts[mag.Selected], Is.EqualTo(before));
            Assert.That(gun!.NextFire, Is.LessThanOrEqualTo(timing.CurTime));
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("LuaMVehicleTank")]
    [TestCase("LuaMVehicleSPPVan")]
    public async Task ExplosionThrowDoesNotMoveVehicle(string proto)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var throwing = server.System<ThrowingSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity(proto, new MapCoordinates(Vector2.Zero, map.MapId));
            throwing.TryThrow(vehicle, new Vector2(5f, 0f), 20f);
            Assert.That(entMan.GetComponent<PhysicsComponent>(vehicle).LinearVelocity.Length(), Is.LessThan(0.01f));
            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FuelBurnsAndEngineStallsWhenEmpty()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var fuelSys = server.System<VehicleFuelSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        await server.WaitPost(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            var fuel = entMan.GetComponent<VehicleFuelComponent>(vehicle);
            fuel.ConsumptionPerMinute = 600f;
            entMan.GetComponent<VehicleEngineComponent>(vehicle).EngineOn = true;
        });

        await pair.RunTicksSync(timing.TickRate * 4);

        await server.WaitAssertion(() =>
        {
            var fuel = entMan.GetComponent<VehicleFuelComponent>(vehicle);
            Assert.That(fuelSys.GetFuel(vehicle, fuel), Is.LessThan(FixedPoint2.New(250)));
            Assert.That(solutions.TryGetSolution(vehicle, fuel.Solution, out var soln, out _), Is.True);
            solutions.RemoveAllSolution(soln!.Value);
        });

        await pair.RunTicksSync(timing.TickRate * 4);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<VehicleEngineComponent>(vehicle).EngineOn, Is.False);
            var canMove = new VehicleCanMoveEvent();
            entMan.EventBus.RaiseLocalEvent(vehicle, ref canMove);
            Assert.That(canMove.Cancelled, Is.True);
        });

        await pair.CleanReturnAsync();
    }

    // LuaM-start
    [Test]
    public async Task HoverFuelTracksThrustAndCoasting()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var fuelSystem = server.System<VehicleFuelSystem>();
        var map = await pair.CreateTestMap();
        EntityUid bike = default;
        EntityUid driver = default;
        var initial = 0f;
        var afterThrust = 0f;

        await server.WaitAssertion(() =>
        {
            bike = entities.SpawnEntity("VehicleLuaMHoverbike", map.GridCoords);
            driver = Seat(entities, server.System<SharedBuckleSystem>(), bike, 0);
            var fuel = entities.GetComponent<VehicleFuelComponent>(bike);
            fuel.ConsumptionPerMinute = 60f;
            fuel.UpdateInterval = 0.1f;
            initial = fuelSystem.GetFuel(bike, fuel).Float();
            StartEngine(entities, timing, bike);
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up;
        });

        await pair.RunTicksSync(timing.TickRate);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(bike);
            Assert.That(mover.Floating, Is.True);
            Assert.That(mover.EngineLoad, Is.EqualTo(1f));
            afterThrust = fuelSystem.GetFuel(bike, entities.GetComponent<VehicleFuelComponent>(bike)).Float();
            Assert.That(initial - afterThrust, Is.GreaterThan(0.7f));
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.None;
        });

        await pair.RunTicksSync(timing.TickRate);
        await server.WaitAssertion(() =>
        {
            var fuel = entities.GetComponent<VehicleFuelComponent>(bike);
            Assert.That(entities.GetComponent<PhysicsComponent>(bike).LinearVelocity.Length(), Is.Positive);
            Assert.That(entities.GetComponent<GridVehicleMoverComponent>(bike).EngineLoad, Is.Zero);
            Assert.That(afterThrust - fuelSystem.GetFuel(bike, fuel).Float(), Is.InRange(0.15f, 0.5f));
        });

        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task FuelTankRejectsOtherReagents()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            var fuelCan = entMan.SpawnEntity("JerryCanWeldingFuel", new MapCoordinates(Vector2.Zero, map.MapId));
            var waterCan = entMan.SpawnEntity("JerryCanWeldingFuel", new MapCoordinates(Vector2.Zero, map.MapId));
            var solutions = entMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(waterCan, "tank", out var tank, out _), Is.True);
            solutions.RemoveAllSolution(tank!.Value);
            solutions.TryAddReagent(tank.Value, "Water", FixedPoint2.New(50), out _);

            var ok = new SolutionTransferAttemptEvent(fuelCan, vehicle);
            entMan.EventBus.RaiseLocalEvent(vehicle, ref ok);
            Assert.That(ok.CancelReason, Is.Null);

            var bad = new SolutionTransferAttemptEvent(waterCan, vehicle);
            entMan.EventBus.RaiseLocalEvent(vehicle, ref bad);
            Assert.That(bad.CancelReason, Is.Not.Null);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FlechettePiercesMobsAndStopsAtWalls()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var projectiles = server.System<Content.Server.Projectiles.ProjectileSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var pos = new MapCoordinates(new Vector2(3f, 0f), map.MapId);
            var first = entMan.SpawnEntity("MobHuman", pos);
            var second = entMan.SpawnEntity("MobHuman", pos);
            var wall = entMan.SpawnEntity("WallSolid", pos);

            var shard = entMan.SpawnEntity("LuaMShrapnelTankFlechette", pos);
            var proj = entMan.GetComponent<ProjectileComponent>(shard);
            var body = entMan.GetComponent<PhysicsComponent>(shard);

            projectiles.ProjectileCollide((shard, proj, body), first);
            Assert.That(proj.ProjectileSpent, Is.False);

            projectiles.ProjectileCollide((shard, proj, body), second);
            Assert.That(proj.ProjectileSpent, Is.False);
            Assert.That(entMan.GetComponent<DamageableComponent>(second).TotalDamage, Is.GreaterThan(FixedPoint2.Zero));

            projectiles.ProjectileCollide((shard, proj, body), wall);
            Assert.That(proj.ProjectileSpent, Is.True);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("VehicleLuaMMotorcycle", 1)]
    [TestCase("VehicleLuaMATV", 2)]
    public async Task BikeCrashThrowsRidersOff(string proto, int seats)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        var riders = new List<EntityUid>();
        await server.WaitPost(() =>
        {
            var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
            gravity.Enabled = true;
            gravity.Inherent = true;
            entMan.Dirty(map.Grid, gravity);
            var mapSys = entMan.System<SharedMapSystem>();
            for (var x = -3; x <= 3; x++)
            {
                for (var y = -8; y <= 3; y++)
                {
                    mapSys.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            var bike = entMan.SpawnEntity(proto, map.GridCoords);
            Assert.That(entMan.GetComponent<StrapSlotsComponent>(bike).Offsets, Has.Count.EqualTo(seats));
            for (var i = 0; i < seats; i++)
            {
                riders.Add(Seat(entMan, buckle, bike, i));
            }

            entMan.SpawnEntity("WallSolid", map.GridCoords.Offset(Angle.Zero.ToWorldVec() * 2f));
            var mover = entMan.GetComponent<GridVehicleMoverComponent>(bike);
            mover.CurrentSpeed = 14f;
            mover.IsMoving = true;
        });

        await pair.RunTicksSync(timing.TickRate);

        await server.WaitAssertion(() =>
        {
            foreach (var rider in riders)
            {
                Assert.That(entMan.GetComponent<BuckleComponent>(rider).Buckled, Is.False);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task VehicleKeepsMomentumWhenWeightless()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid vehicle = default;
        await server.WaitPost(() =>
        {
            vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", map.GridCoords);
            var mover = entMan.GetComponent<GridVehicleMoverComponent>(vehicle);
            mover.CurrentSpeed = 6f;
            mover.IsMoving = true;
            mover.ImpactVelocity = new Vector2(4f, 0f); // LuaM
            mover.ImpactSpinDegrees = 90f; // LuaM
        });

        await pair.RunTicksSync(timing.TickRate / 2);

        await server.WaitAssertion(() =>
        {
            var mover = entMan.GetComponent<GridVehicleMoverComponent>(vehicle);
            Assert.That(mover.Floating, Is.True);
            Assert.That(mover.CurrentSpeed, Is.EqualTo(0f));
            // LuaM-start
            var velocity = entMan.GetComponent<PhysicsComponent>(vehicle).LinearVelocity;
            Assert.That(velocity.Length(), Is.GreaterThan(3f));
            Assert.That(velocity.X, Is.GreaterThan(1f));
            Assert.That(mover.ImpactVelocity, Is.EqualTo(Vector2.Zero));
            Assert.That(mover.ImpactSpinDegrees, Is.Zero);
            // LuaM-end
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OnlyGhostsCanPullVehicles()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var pos = new MapCoordinates(Vector2.Zero, map.MapId);
            var vehicle = entMan.SpawnEntity("LuaMVehicleTank", pos);
            var human = entMan.SpawnEntity("MobHuman", pos);
            var aghost = entMan.SpawnEntity("AdminObserver", pos);

            var byHuman = new BeingPulledAttemptEvent(human, vehicle);
            entMan.EventBus.RaiseLocalEvent(vehicle, byHuman);
            Assert.That(byHuman.Cancelled, Is.True);

            var byGhost = new BeingPulledAttemptEvent(aghost, vehicle);
            entMan.EventBus.RaiseLocalEvent(vehicle, byGhost);
            Assert.That(byGhost.Cancelled, Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("VehicleHoverbikeMailcarrier")]
    [TestCase("VehicleHoverbikeNfsd")]
    [TestCase("VehicleHoverbikePirate")]
    [TestCase("VehicleHoverbikeSyndicate")]
    [TestCase("VehicleLuaMHoverbike")]
    public async Task HoverbikesUseNewVehicleSystem(string proto)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var bike = entMan.SpawnEntity(proto, new MapCoordinates(Vector2.Zero, map.MapId));
            Assert.That(entMan.HasComponent<GridVehicleMoverComponent>(bike), Is.True);
            Assert.That(entMan.HasComponent<HoverVehicleComponent>(bike), Is.True);
            Assert.That(entMan.GetComponent<CEZPhysicsComponent>(bike).GravityMultiplier, Is.Zero); // LuaM
            Assert.That(entMan.HasComponent<VehicleFuelComponent>(bike), Is.True);
            entMan.DeleteEntity(bike);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("LuaMVehicleHumveeOneMan")]
    [TestCase("LuaMVehicleTankOneMan")]
    [TestCase("LuaMVehicleSPPVanOneMan")]
    public async Task OneManDriverAlsoGuns(string proto)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var turrets = server.System<VehicleTurretSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity(proto, new MapCoordinates(Vector2.Zero, map.MapId));
            var seats = entMan.GetComponent<VehicleSeatsComponent>(vehicle);
            Assert.That(seats.DriverIsGunner, Is.True);

            var driver = Seat(entMan, buckle, vehicle, 0);
            Assert.That(seats.Driver, Is.EqualTo(driver));
            Assert.That(seats.Gunner, Is.EqualTo(driver));

            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            var gun = new LuaMGetGunEvent();
            entMan.EventBus.RaiseLocalEvent(driver, ref gun);
            if (turrets.TryGetSelectedWeapon(vehicle, turret, out var weapon, out _))
                Assert.That(gun.Gun, Is.EqualTo(weapon));
            else
                Assert.That(gun.Gun, Is.Null);

            buckle.Unbuckle(driver, null);
            Assert.That(seats.Gunner, Is.Null);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TankCannonHeldFireDoesNotSkipReload()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var hardpoints = server.System<HardpointSystem>();
        var gunSys = server.System<SharedGunSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid gunner = default;
        EntityUid cannon = default;
        var target = new EntityCoordinates(map.MapUid, new Vector2(0f, -10f));

        await server.WaitPost(() =>
        {
            var vehicle = entMan.SpawnEntity("LuaMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            gunner = Seat(entMan, buckle, vehicle, 1);
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var weapon, out _), Is.True);
            cannon = weapon!.Value;
        });

        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
            gunSys.AttemptShoot(gunner, cannon, entMan.GetComponent<GunComponent>(cannon), target));

        await pair.RunTicksSync(timing.TickRate * 4 + 5);

        await server.WaitAssertion(() =>
        {
            var gun = entMan.GetComponent<GunComponent>(cannon);
            gun.ShotCounter = 1;
            gunSys.AttemptShoot(gunner, cannon, gun, target);
            var mag = entMan.GetComponent<VehicleShellMagazineComponent>(cannon);
            Assert.That(mag.Counts[mag.Selected], Is.EqualTo(10), "a held trigger fires as soon as the shell is loaded");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AtvUsesNewVehicleSystem()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var atv = entMan.SpawnEntity("VehicleLuaMATV", new MapCoordinates(Vector2.Zero, map.MapId));
            Assert.That(entMan.HasComponent<GridVehicleMoverComponent>(atv), Is.True);
            Assert.That(entMan.HasComponent<HoverVehicleComponent>(atv), Is.False);
            Assert.That(entMan.GetComponent<VehicleFuelComponent>(atv).Enabled, Is.True);
            Assert.That(entMan.System<ItemSlotsSystem>().TryGetSlot(atv, "bag", out _), Is.True);
            entMan.DeleteEntity(atv);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task JanicartKeepsCleaningKitWithoutFuel()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var coords = new MapCoordinates(Vector2.Zero, map.MapId);
            var cart = entMan.SpawnEntity("VehicleLuaMJanicart", coords);
            var mop = entMan.SpawnEntity("MopItem", coords);
            var bag = entMan.SpawnEntity("TrashBag", coords);
            var waterCan = entMan.SpawnEntity("JerryCanWeldingFuel", coords);
            var driver = entMan.SpawnEntity("MobHuman", coords);
            var slots = entMan.System<ItemSlotsSystem>();
            var solutions = entMan.System<SharedSolutionContainerSystem>();

            Assert.That(entMan.HasComponent<GridVehicleMoverComponent>(cart), Is.True);
            Assert.That(slots.TryInsert(cart, "mop_slot", mop, null), Is.True);
            Assert.That(slots.TryInsert(cart, "trashbag_slot", bag, null), Is.True);

            var start = new VehicleEngineStartAttemptEvent(driver);
            entMan.EventBus.RaiseLocalEvent(cart, ref start);
            Assert.That(start.Cancelled, Is.False);

            Assert.That(solutions.TryGetSolution(waterCan, "tank", out var tank, out _), Is.True);
            solutions.RemoveAllSolution(tank!.Value);
            solutions.TryAddReagent(tank.Value, "Water", FixedPoint2.New(50), out _);
            var pour = new SolutionTransferAttemptEvent(waterCan, cart);
            entMan.EventBus.RaiseLocalEvent(cart, ref pour);
            Assert.That(pour.CancelReason, Is.Null);

            Assert.That(solutions.TryGetRefillableSolution(cart, out _, out var bucket), Is.True);
            Assert.That(bucket!.MaxVolume, Is.EqualTo(FixedPoint2.New(800)));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LyingMobCannotTakeSeat()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var standing = server.System<StandingStateSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity("LuaMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            var mob = entMan.SpawnEntity("MobHuman", entMan.GetComponent<TransformComponent>(vehicle).Coordinates);
            Assert.That(standing.Down(mob), Is.True);
            Assert.That(buckle.TryBuckle(mob, mob, vehicle), Is.False);
            Assert.That(entMan.GetComponent<BuckleComponent>(mob).Buckled, Is.False);

            Assert.That(standing.Stand(mob), Is.True);
            Assert.That(buckle.TryBuckle(mob, mob, vehicle), Is.True);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("LuaMBulletTankHEAT", "LuaMPelletTankHEAT")]
    [TestCase("LuaMBulletTankFlechette", "LuaMShrapnelTankFlechette")]
    public async Task ShellFragmentsDoNotPointAtTheDeletedShell(string shellProto, string fragmentProto)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var trigger = server.System<Content.Server.Explosion.EntitySystems.TriggerSystem>();
        var map = await pair.CreateTestMap();

        EntityUid gunner = default;
        EntityUid shell = default;
        await server.WaitPost(() =>
        {
            gunner = entMan.SpawnEntity("MobHuman", new MapCoordinates(new Vector2(-5f, 0f), map.MapId));
            shell = entMan.SpawnEntity(shellProto, new MapCoordinates(Vector2.Zero, map.MapId));
            var projectile = entMan.GetComponent<ProjectileComponent>(shell);
            projectile.Shooter = gunner;
            projectile.Weapon = gunner;
            trigger.Trigger(shell);
            entMan.QueueDeleteEntity(shell);
        });

        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.Deleted(shell), Is.True);
            var fragments = 0;
            var query = entMan.EntityQueryEnumerator<ProjectileComponent, MetaDataComponent>();
            while (query.MoveNext(out _, out var projectile, out var meta))
            {
                if (meta.EntityPrototype?.ID != fragmentProto)
                    continue;

                fragments++;
                Assert.That(projectile.Shooter, Is.EqualTo(gunner));
                Assert.That(projectile.Weapon, Is.EqualTo(gunner));
            }

            Assert.That(fragments, Is.GreaterThan(0));
        });

        await pair.CleanReturnAsync();
    }

    private static readonly Vector2i[] JamWalls =
    {
        new(-1, -1),
        new(0, -2), new(1, -2),
        new(-2, 0), new(-2, 1),
    };

    // -- Хамви по диагонали залез серединой борта в угол стены, спереди и сзади тоже стены: раньше он вставал намертво
    [TestCase(MoveButtons.Up | MoveButtons.Left, MoveButtons.Down | MoveButtons.Right)]
    [TestCase(MoveButtons.Down | MoveButtons.Left, MoveButtons.Up | MoveButtons.Right)]
    public async Task HumveeWedgedOnWallCornerCanDriveOut(MoveButtons first, MoveButtons second)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var xforms = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();

        var startPos = new Vector2(0.438f, 0.438f);
        var startRot = Angle.FromDegrees(225);
        Vector2[] corners = [];
        EntityUid humvee = default;
        EntityUid driver = default;

        await server.WaitPost(() =>
        {
            PrepareFloor(entMan, map);
            humvee = entMan.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            driver = Seat(entMan, buckle, humvee, 0);

            foreach (var tile in JamWalls)
            {
                entMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, new Vector2(tile.X + 0.5f, tile.Y + 0.5f)));
            }

            xforms.SetLocalPositionRotation(humvee, startPos, startRot);
            StartEngine(entMan, timing, humvee);
            corners = HullVertices(entMan, humvee);
            Assert.That(OverlapsWalls(corners, startPos, startRot), Is.True, "the humvee starts wedged into the wall corner");
        });

        await pair.RunTicksSync(2);
        await server.WaitPost(() => entMan.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = first);
        await pair.RunTicksSync(timing.TickRate);

        var freedAt = Vector2.Zero;
        await server.WaitAssertion(() =>
        {
            var xform = entMan.GetComponent<TransformComponent>(humvee);
            Assert.That(OverlapsWalls(corners, xform.LocalPosition, xform.LocalRotation), Is.False, "the humvee was pushed out of the wall");
            Assert.That((xform.LocalPosition - startPos).Length(), Is.LessThan(0.6f), "it was only nudged out, not thrown around");
            freedAt = xform.LocalPosition;
            entMan.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = second;
        });

        await pair.RunTicksSync(timing.TickRate * 2);

        await server.WaitAssertion(() =>
        {
            var xform = entMan.GetComponent<TransformComponent>(humvee);
            var moved = (xform.LocalPosition - freedAt).Length();
            Assert.That(moved, Is.GreaterThan(0.1f), $"the humvee can drive again (moved {moved:0.00})");
            Assert.That(OverlapsWalls(corners, xform.LocalPosition, xform.LocalRotation), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    // -- Ткнувшись носом в стену под углом, машина встаёт, а не уезжает вдоль неё
    [TestCase(20, false)]
    [TestCase(74, true)]
    [TestCase(74, true, true)]
    public async Task HumveeSlidesOnlyAtGrazingAngles(int degrees, bool glancing, bool knockback = false)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var xforms = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();

        var startRot = Angle.FromDegrees(degrees);
        EntityUid humvee = default;
        EntityUid driver = default;

        await server.WaitPost(() =>
        {
            PrepareFloor(entMan, map);
            humvee = entMan.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            driver = Seat(entMan, buckle, humvee, 0);
            for (var x = -12; x <= 28; x++)
            {
                entMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, new Vector2(x + 0.5f, -3.5f)));
            }

            xforms.SetLocalPositionRotation(humvee, knockback ? new Vector2(0, -2f) : Vector2.Zero, startRot);
            StartEngine(entMan, timing, humvee);
            if (knockback)
                entMan.GetComponent<GridVehicleMoverComponent>(humvee).ImpactVelocity = startRot.ToWorldVec();
        });

        await pair.RunTicksSync(2);
        if (!knockback)
            await server.WaitPost(() => entMan.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up);
        await pair.RunTicksSync(timing.TickRate * 3);

        await server.WaitAssertion(() =>
        {
            var xform = entMan.GetComponent<TransformComponent>(humvee);
            var mover = entMan.GetComponent<GridVehicleMoverComponent>(humvee);
            Assert.That(xform.LocalPosition.Y, Is.LessThan(-0.5f), "it drove up to the wall");
            if (glancing)
            {
                Assert.That(xform.LocalPosition.X, Is.GreaterThan(knockback ? 0.4f : 15f));
                Assert.That(xform.LocalPosition.Y, Is.InRange(-2.2f, -1.9f));
                if (!knockback)
                    Assert.That(mover.CurrentSpeed, Is.GreaterThan(10f));
                Assert.That(entMan.GetComponent<DamageableComponent>(humvee).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
                return;
            }

            Assert.That(MathF.Abs(xform.LocalPosition.X), Is.LessThan(1f), $"it did not slide along the wall (x {xform.LocalPosition.X:0.00})");
            Assert.That(mover.CurrentSpeed, Is.EqualTo(0f).Within(0.5f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RamCooldownSurvivesOtherVehicleRemoval()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();

        EntityUid humvee = default;
        EntityUid wall = default;
        var firstHit = FixedPoint2.Zero;

        await server.WaitPost(() =>
        {
            PrepareFloor(entMan, map);
            humvee = entMan.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            wall = entMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, new Vector2(0.5f, -2.5f)));
            entMan.GetComponent<GridVehicleMoverComponent>(humvee).CurrentSpeed = 10f;
        });

        await pair.RunTicksSync(12);

        await server.WaitPost(() =>
        {
            firstHit = entMan.GetComponent<DamageableComponent>(wall).TotalDamage;
            Assert.That(firstHit, Is.GreaterThan(FixedPoint2.Zero));

            var other = entMan.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, new Vector2(20f, 0f)));
            entMan.DeleteEntity(other);
            entMan.GetComponent<GridVehicleMoverComponent>(humvee).CurrentSpeed = 10f;
        });

        await pair.RunTicksSync(3);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<DamageableComponent>(wall).TotalDamage, Is.EqualTo(firstHit));
            entMan.DeleteEntity(humvee);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task HumveeSmashesTableUnlessGridProtected(bool protectedGrid)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid humvee = default;
        EntityUid driver = default;
        EntityUid table = default;

        await server.WaitPost(() =>
        {
            PrepareFloor(entMan, map);
            if (protectedGrid)
                entMan.EnsureComponent<ProtectedGridComponent>(map.Grid).PreventExplosions = true;

            humvee = entMan.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            driver = Seat(entMan, buckle, humvee, 0);
            table = entMan.SpawnEntity("Table", new EntityCoordinates(map.Grid, new Vector2(0.5f, -2.5f)));

            var mover = entMan.GetComponent<GridVehicleMoverComponent>(humvee);
            mover.SpeedLimit = 2f / mover.MaxSpeed;
            StartEngine(entMan, timing, humvee);
        });

        await pair.RunTicksSync(2);
        await server.WaitPost(() => entMan.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up);
        await pair.RunTicksSync(timing.TickRate * 3);

        await server.WaitAssertion(() =>
        {
            var y = entMan.GetComponent<TransformComponent>(humvee).LocalPosition.Y;
            if (protectedGrid)
            {
                Assert.That(entMan.EntityExists(table), Is.True, "a protected grid keeps its table");
                Assert.That(y, Is.GreaterThan(-1.5f), $"the humvee stopped at the table (y {y:0.00})");
            }
            else
            {
                Assert.That(entMan.EntityExists(table), Is.False, "the table rule smashed the table");
                Assert.That(y, Is.LessThan(-3f), $"the humvee drove on through (y {y:0.00})");
            }

            entMan.DeleteEntity(humvee);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HumveeSmashesLooseClosetAndKeepsWhoIsInside()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var storage = server.System<SharedEntityStorageSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid humvee = default;
        EntityUid driver = default;
        EntityUid closet = default;
        EntityUid hidden = default;

        await server.WaitPost(() =>
        {
            PrepareFloor(entMan, map);
            humvee = entMan.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            driver = Seat(entMan, buckle, humvee, 0);
            closet = entMan.SpawnEntity("ClosetTool", new EntityCoordinates(map.Grid, new Vector2(0.5f, -2.5f)));
            hidden = entMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, new Vector2(0.5f, -2.5f)));
            Assert.That(storage.Insert(hidden, closet), Is.True);
            Assert.That(entMan.GetComponent<TransformComponent>(closet).Anchored, Is.False);

            var mover = entMan.GetComponent<GridVehicleMoverComponent>(humvee);
            mover.SpeedLimit = 2f / mover.MaxSpeed;
            StartEngine(entMan, timing, humvee);
        });

        await pair.RunTicksSync(2);
        await server.WaitPost(() => entMan.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up);
        await pair.RunTicksSync(timing.TickRate * 3);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.EntityExists(closet), Is.False, "the closet rule smashed the loose closet");
            Assert.That(entMan.EntityExists(hidden), Is.True, "whoever hid inside fell out instead of being deleted");
            entMan.DeleteEntity(humvee);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HeadOnRamDoesNotDependOnSpawnOrder()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var cars = new EntityUid[2];
        var bikes = new EntityUid[2];

        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            for (var i = 0; i < 2; i++)
            {
                EntityUid Spawn(bool bike)
                {
                    var uid = entities.SpawnEntity(bike ? "VehicleLuaMMotorcycle" : "LuaMVehicleHumvee",
                        new EntityCoordinates(map.Grid, 10f * i, bike ? -1.72f : 0f));
                    if (bike)
                        server.System<SharedTransformSystem>().SetLocalRotation(uid, Angle.FromDegrees(180));
                    entities.GetComponent<GridVehicleMoverComponent>(uid).CurrentSpeed = 6f;
                    return uid;
                }

                var first = Spawn(i == 1);
                var second = Spawn(i == 0);
                (cars[i], bikes[i]) = i == 0 ? (first, second) : (second, first);
            }
        });

        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            void Check(EntityUid[] vehicles, int direction)
            {
                var damage = entities.GetComponent<DamageableComponent>(vehicles[0]).TotalDamage;
                Assert.That(damage, Is.GreaterThan(FixedPoint2.Zero));
                Assert.That(entities.GetComponent<DamageableComponent>(vehicles[1]).TotalDamage, Is.EqualTo(damage));
                foreach (var uid in vehicles)
                {
                    var mover = entities.GetComponent<GridVehicleMoverComponent>(uid);
                    Assert.That(mover.CurrentSpeed, Is.Zero);
                    Assert.That(mover.ImpactVelocity.Y * direction, Is.Positive);
                }
            }

            Check(cars, 1);
            Check(bikes, -1);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(1.5f)]
    [TestCase(12f)]
    public async Task PushAndRamAcrossRotatedDock(float speed)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var xforms = server.System<SharedTransformSystem>();
        var map = await pair.CreateTestMap();
        EntityUid target = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            var bus = maps.CreateGridEntity(map.MapId);
            xforms.SetWorldPosition(bus, new Vector2(8f, -31f));
            xforms.SetLocalRotation(bus, Angle.FromDegrees(90));
            for (var x = -8; x < 0; x++)
            for (var y = 4; y < 12; y++)
                maps.SetTile(bus, bus.Comp, new Vector2i(x, y), map.Tile.Tile);

            var gravity = entities.EnsureComponent<GravityComponent>(bus);
            gravity.Enabled = gravity.Inherent = true;
            entities.Dirty(bus, gravity);
            var car = entities.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, 0.5f, -29.7f));
            target = entities.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(bus, -1.17f, 7.5f));
            xforms.SetLocalRotation(target, Angle.FromDegrees(-90));
            entities.GetComponent<GridVehicleMoverComponent>(car).CurrentSpeed = speed;
        });

        await pair.RunTicksSync(8);
        await server.WaitAssertion(() =>
        {
            var pos = xforms.GetWorldPosition(target);
            Assert.That(pos.X, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(-32.17f - pos.Y, Is.GreaterThan(speed > 3f ? 0.1f : 0.005f));
            var damage = entities.GetComponent<DamageableComponent>(target).TotalDamage;
            Assert.That(damage > FixedPoint2.Zero, Is.EqualTo(speed > 3f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SimultaneousPedestriansTakeTheSameHitNearThreshold()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid left = default, right = default, car = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            car = entities.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            left = entities.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, -0.45f, -1.46f));
            right = entities.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.45f, -1.46f));
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            mover.Deceleration = 0f;
            mover.CurrentSpeed = 3.2f;
        });

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            var damage = entities.GetComponent<DamageableComponent>(left).TotalDamage;
            Assert.That(damage, Is.GreaterThan(FixedPoint2.Zero));
            Assert.That(entities.GetComponent<DamageableComponent>(right).TotalDamage, Is.EqualTo(damage));
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            Assert.That(mover.CurrentSpeed, Is.EqualTo(3.2f * 0.9f * 0.9f).Within(0.001f));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("VehicleLuaMMotorcycle", 1.95f, 2f)]
    [TestCase("LuaMVehicleHumvee", 0.45f, 0.5f)]
    [TestCase("LuaMVehicleSPPVan", 0.2f, 0.25f)]
    [TestCase("LuaMVehicleTank", 0f, 0f)]
    [TestCase("VehicleLuaMMotorcycle", 0.35f, 0.6f, true)]
    public async Task RammedVehicleSlidesAwayAndSettles(string target, float minTravel, float maxTravel, bool wall = false)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();
        var start = new Vector2(0.5f, -3f);
        EntityUid rammer = default;
        EntityUid struck = default;

        await server.WaitPost(() =>
        {
            PrepareFloor(entMan, map);
            // Удар по танку смещён от центра, чтобы проверить и закрутку.
            var x = target == "LuaMVehicleTank" ? 0f : start.X;
            rammer = entMan.SpawnEntity("LuaMVehicleHumvee", new EntityCoordinates(map.Grid, x, 0f));
            struck = entMan.SpawnEntity(target, new EntityCoordinates(map.Grid, start));
            if (wall)
                entMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f, -4.5f));

            entMan.GetComponent<GridVehicleMoverComponent>(rammer).CurrentSpeed = 12f;
        });

        await pair.RunTicksSync(timing.TickRate * 3);
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<DamageableComponent>(rammer).TotalDamage, Is.GreaterThan(FixedPoint2.Zero));
            var pose = entMan.GetComponent<TransformComponent>(struck);
            Assert.That(start.Y - pose.LocalPosition.Y, Is.InRange(minTravel, maxTravel));
            Assert.That(pose.LocalPosition.X, Is.EqualTo(start.X).Within(0.001f));
            if (target == "LuaMVehicleTank")
                Assert.That(pose.LocalRotation, Is.EqualTo(Angle.Zero));

            foreach (var uid in new[] { rammer, struck })
            {
                var mover = entMan.GetComponent<GridVehicleMoverComponent>(uid);
                Assert.That(mover.ImpactVelocity, Is.EqualTo(Vector2.Zero));
                Assert.That(mover.ImpactSpinDegrees, Is.Zero);
            }

            entMan.DeleteEntity(rammer);
            entMan.DeleteEntity(struck);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CrewLocksDoorsAndThrowsOutOccupants()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var verbs = server.System<SharedVerbSystem>();
        var actions = server.System<SharedActionsSystem>();
        var loc = server.ResolveDependency<ILocalizationManager>();
        var mobState = server.System<MobStateSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            PrepareFloor(entMan, map);
            var coords = new EntityCoordinates(map.Grid, Vector2.Zero);
            var humvee = entMan.SpawnEntity("LuaMVehicleHumvee", coords);
            var driver = Seat(entMan, buckle, humvee, 0);
            var passenger = Seat(entMan, buckle, humvee, 1);
            var gunner = Seat(entMan, buckle, humvee, 4);
            var seats = entMan.GetComponent<VehicleSeatsComponent>(humvee);

            foreach (var bike in new[] { "VehicleLuaMMotorcycle", "VehicleLuaMATV", "VehicleLuaMHoverbike" })
            {
                var open = entMan.SpawnEntity(bike, coords);
                Assert.That(entMan.GetComponent<VehicleSeatsComponent>(open).Lockable, Is.False, $"{bike} has no doors to lock");
                entMan.DeleteEntity(open);
            }

            Verb EjectVerb(EntityUid user, EntityUid target)
            {
                var text = loc.GetString("luam-vehicle-verb-eject", ("target", Identity.Entity(target, entMan)));
                return verbs.GetLocalVerbs(target, user, typeof(AlternativeVerb)).FirstOrDefault(v => v.Text == text);
            }

            foreach (var crew in new[] { driver, gunner })
            {
                Assert.That(actions.GetActions(crew).Any(a => a.Comp is InstantActionComponent { Event: VehicleLockActionEvent }),
                    "driver and gunner get the door lock");
            }

            Assert.That(actions.GetActions(passenger).Any(a => a.Comp is InstantActionComponent { Event: VehicleLockActionEvent }), Is.False);

            entMan.EventBus.RaiseLocalEvent(humvee, new VehicleLockActionEvent { Performer = gunner });
            Assert.That(seats.Locked, Is.True);

            var outsider = entMan.SpawnEntity("MobHuman", coords);
            Assert.That(buckle.TryBuckle(outsider, outsider, humvee), Is.False, "nobody gets into a locked vehicle");

            Assert.That(EjectVerb(passenger, driver), Is.Null, "a passenger throws nobody out");
            Assert.That(EjectVerb(gunner, driver), Is.Null, "the gunner cannot throw the driver out");

            var ejectPassenger = EjectVerb(gunner, passenger);
            Assert.That(ejectPassenger, Is.Not.Null);
            // LuaM-start
            entMan.EnsureComponent<StunnedComponent>(gunner);
            Assert.That(EjectVerb(gunner, passenger), Is.Null);
            Assert.That(verbs.GetLocalVerbs(humvee, gunner, typeof(AlternativeVerb)).Any(v => v.Text == ejectPassenger.Text), Is.False);
            ejectPassenger.Act();
            Assert.That(entMan.GetComponent<BuckleComponent>(passenger).Buckled, Is.True);
            entMan.RemoveComponent<StunnedComponent>(gunner);
            // LuaM-end
            ejectPassenger.Act();
            Assert.That(entMan.GetComponent<BuckleComponent>(passenger).Buckled, Is.False);
            Assert.That(buckle.TryBuckle(passenger, passenger, humvee), Is.False, "the thrown out cannot get back in");

            var ejectGunner = EjectVerb(driver, gunner);
            Assert.That(ejectGunner, Is.Not.Null, "the driver can throw the gunner out");
            ejectGunner.Act();
            Assert.That(entMan.GetComponent<BuckleComponent>(gunner).Buckled, Is.False);

            entMan.EventBus.RaiseLocalEvent(humvee, new VehicleLockActionEvent { Performer = driver });
            Assert.That(seats.Locked, Is.False);
            Assert.That(buckle.TryBuckle(outsider, outsider, humvee), Is.True, "unlocked doors let people in again");

            var newGunner = Seat(entMan, buckle, humvee, 4);
            entMan.EventBus.RaiseLocalEvent(humvee, new VehicleLockActionEvent { Performer = driver });
            mobState.ChangeMobState(driver, MobState.Dead);
            Assert.That(seats.Locked, Is.True, "the gunner still holds the lock after the driver dies");

            buckle.Unbuckle((newGunner, null), newGunner);
            Assert.That(seats.Locked, Is.False, "the doors open once no able crew is left");

            entMan.DeleteEntity(humvee);
        });

        await pair.CleanReturnAsync();
    }

    private static void PrepareFloor(IEntityManager entMan, TestMapData map)
    {
        var gravity = entMan.EnsureComponent<GravityComponent>(map.Grid);
        gravity.Enabled = true;
        gravity.Inherent = true;
        entMan.Dirty(map.Grid, gravity);
        var mapSys = entMan.System<SharedMapSystem>();
        for (var x = -30; x <= 30; x++)
        {
            for (var y = -30; y <= 30; y++)
            {
                mapSys.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
            }
        }
    }

    private static void StartEngine(IEntityManager entMan, IGameTiming timing, EntityUid vehicle)
    {
        var engine = entMan.GetComponent<VehicleEngineComponent>(vehicle);
        engine.EngineOn = true;
        engine.ReadyAt = timing.CurTime;
    }

    private static Vector2[] HullVertices(IEntityManager entities, EntityUid vehicle)
        => ((PolygonShape) entities.GetComponent<FixturesComponent>(vehicle).Fixtures["hull"].Shape).Vertices;

    private static bool OverlapsWalls(Vector2[] corners, Vector2 pos, Angle rot)
    {
        var hull = new Vector2[corners.Length];
        for (var i = 0; i < corners.Length; i++)
        {
            hull[i] = pos + rot.RotateVec(corners[i]);
        }

        foreach (var tile in JamWalls)
        {
            var wall = new[] { new Vector2(tile.X, tile.Y), new Vector2(tile.X + 1, tile.Y), new Vector2(tile.X + 1, tile.Y + 1), new Vector2(tile.X, tile.Y + 1) };
            if (Separation(hull, wall) < -0.005f)
                return true;
        }

        return false;
    }

    private static float Separation(Vector2[] a, Vector2[] b)
    {
        var best = float.MinValue;
        foreach (var poly in new[] { a, b })
        {
            for (var i = 0; i < poly.Length; i++)
            {
                var edge = poly[(i + 1) % poly.Length] - poly[i];
                var axis = Vector2.Normalize(new Vector2(edge.Y, -edge.X));
                float minA = float.MaxValue, maxA = float.MinValue, minB = float.MaxValue, maxB = float.MinValue;
                foreach (var p in a)
                {
                    var d = Vector2.Dot(p, axis);
                    minA = Math.Min(minA, d);
                    maxA = Math.Max(maxA, d);
                }

                foreach (var p in b)
                {
                    var d = Vector2.Dot(p, axis);
                    minB = Math.Min(minB, d);
                    maxB = Math.Max(maxB, d);
                }

                best = Math.Max(best, Math.Max(minB - maxA, minA - maxB));
            }
        }

        return best;
    }

    private static EntityUid Seat(IEntityManager entMan, SharedBuckleSystem buckle, EntityUid vehicle, int seat)
    {
        var mob = entMan.SpawnEntity("MobHuman", entMan.GetComponent<TransformComponent>(vehicle).Coordinates);
        var slots = entMan.GetComponent<StrapSlotsComponent>(vehicle);
        slots.Requested[mob] = seat;
        Assert.That(buckle.TryBuckle(mob, mob, vehicle), Is.True);
        slots.Requested.Remove(mob);
        Assert.That(entMan.GetComponent<VehicleOccupantComponent>(mob).Seat, Is.EqualTo(seat));
        return mob;
    }
}
