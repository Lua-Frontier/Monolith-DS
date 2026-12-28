using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Shared._CE.ZLevels.Core.Components; // SCM
using Content.Shared._SCM.Buckle;
using Content.Shared._SCM.Throwing; // SCM
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared._WG.Liquids; // SCM
using Content.Shared._SCM.Weapons;
// SCM-start
using Content.Server._WG.Planets;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Charges.Components;
using Content.Shared.Interaction.Events;
// SCM-end
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Gravity;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Melee;
using Content.Shared.Standing;
using Content.Shared.Stunnable; // SCM
using Content.Shared._White.Standing;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Explosion;
using Content.Server.Strip;
using Content.Server._SCM.Weapons; // SCM
using Content.Shared.Strip.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Movement.Pulling.Systems; // SCM
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Actions;
using Content.Shared.IdentityManagement;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Storage.EntitySystems;
// SCM-start
using Content.Shared.Storage;
using Content.Shared.Interaction;
using Content.Shared.CombatMode;
using Content.Shared.SprayPainter;
using Content.Shared.SprayPainter.Components;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
// SCM-end
using Content.Shared.Throwing;
using Content.Shared.Tiles;
using Content.Shared.Verbs;
using Robust.Shared.Localization;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events; // SCM
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Audio.Components; // SCM
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Timing;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class HumveeTests
{
    // SCM-start
    [TestCase("SCMVehicleHumvee", true)]
    [TestCase("SCMVehicleSPPVanOneMan", true)]
    [TestCase("SCMVehicleTank", true)]
    [TestCase("SCMVehicleTankLongstreet", true)]
    [TestCase("SCMVehicleBuggy", false)]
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
            var longstreet = proto == "SCMVehicleTankLongstreet";
            Assert.That(Exposure(vehicle), Is.EqualTo(longstreet ? 0.5f : 1f));
            var pressure = server.System<Content.Server.Atmos.EntitySystems.BarotraumaSystem>();
            float FeltPressure(EntityUid mob) => pressure.GetFeltLowPressure(mob,
                entities.GetComponent<Content.Server.Atmos.Components.BarotraumaComponent>(mob), 1f);
            Assert.That(FeltPressure(rider) > 20f, Is.EqualTo(longstreet || proto == "SCMVehicleTank"));
            if (longstreet)
            {
                for (var i = 2; i < 5; i++)
                    Assert.That(FeltPressure(Seat(entities, buckle, vehicle, i)), Is.GreaterThan(20f));
            }
            Assert.That(Exposure(rider), Is.EqualTo(protectedCrew ? 0f : 1f));
            buckle.Unbuckle(rider, null);
            Assert.That(strip.CanAccessStrip(outsider, rider), Is.True);
            Assert.That(Exposure(rider), Is.Positive);
            Assert.That(FeltPressure(rider), Is.LessThan(20f));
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
            var bike = entities.SpawnEntity("VehicleSCMHoverbike", map.GridCoords);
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
            var vehicle = entities.SpawnEntity("SCMVehicleBuggyOneMan", map.GridCoords);
            var driver = Seat(entities, buckle, vehicle, 0);
            var passenger = Seat(entities, buckle, vehicle, 1);
            var outsider = entities.SpawnEntity("MobHuman", map.GridCoords);
            var layout = entities.GetComponent<VehicleSeatsComponent>(vehicle);
            Assert.That(buckle.TryBuckle(outsider, outsider, vehicle), Is.False);
            Assert.That(layout.Driver, Is.EqualTo(driver));

            // SCM-start
            // Место успели занять после открытия меню.
            var engine = entities.GetComponent<VehicleEngineComponent>(vehicle);
            engine.EngineOn = true;
            seats.RequestSwitchSeat((vehicle, layout), driver, 1);
            Assert.That(engine.EngineOn, Is.True);
            Assert.That(engine.Exiting, Is.Null);
            // SCM-end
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

    // SCM-start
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

                var large = proto.ID == "SCMVehicleHumveeTransport" || proto.ID.StartsWith("SCMVehicleTank");
                Assert.That(proto.TryComp<StorageComponent>(out var trunk, factory), Is.True, proto.ID);
                Assert.That(trunk!.Grid, Is.EqualTo(new[] { new Box2i(0, 0, large ? 15 : 9, 7) }), proto.ID);
                Assert.That(trunk.ClickInsert || trunk.OpenOnActivate, Is.False, proto.ID);
            }

            var buggy = entities.SpawnEntity("SCMVehicleBuggy", map.GridCoords);
            var module = entities.SpawnEntity("SCMBuggyTurretGunnery", map.GridCoords);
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
            TakeTurret(entities, buggy, gunner);
            var selection = new SCMGetGunEvent();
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
            car = entities.SpawnEntity("SCMVehicleHumveeTransport", new EntityCoordinates(map.Grid, 2f, 0.5f));
            var cargo = entities.SpawnEntity("Crowbar", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(car, cargo, out _), Is.True);
        });
        await pair.RunTicksSync(10);
        var netCar = entities.GetNetEntity(car);
        var netPlayer = entities.GetNetEntity(player);
        await server.WaitAssertion(() =>
        {
            var open = server.ResolveDependency<ILocalizationManager>().GetString("scm-vehicle-trunk-open");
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

    // SCM-start
    [Test]
    public async Task LockedTrunkOnlyAllowsSeatedUsers()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var ui = server.System<SharedUserInterfaceSystem>();
        var buckle = server.System<SharedBuckleSystem>();
        var storage = server.System<SharedStorageSystem>();
        var key = StorageComponent.StorageUiKey.Key;
        await server.WaitAssertion(() =>
        {
            var car = entities.SpawnEntity("SCMVehicleCoupe", map.GridCoords);
            var driver = Seat(entities, buckle, car, 0);
            var passenger = Seat(entities, buckle, car, 1);
            var outside = entities.SpawnEntity("MobHuman", map.GridCoords);
            var item = entities.SpawnEntity("Crowbar", map.GridCoords);
            Assert.That(ui.TryOpenUi(car, key, outside), Is.True);
            Assert.That(ui.TryOpenUi(car, key, passenger), Is.True);
            void Toggle() => entities.EventBus.RaiseLocalEvent(car, new VehicleLockActionEvent { Performer = driver });
            Toggle();
            Assert.That(ui.IsUiOpen(car, key, outside), Is.False);
            Assert.That(ui.IsUiOpen(car, key, passenger), Is.True);
            Assert.That(ui.TryOpenUi(car, key, outside), Is.False);
            Assert.That(storage.Insert(car, item, out _, user: outside), Is.False);
            var hands = server.System<SharedHandsSystem>();
            Assert.That(hands.TryPickupAnyHand(passenger, item), Is.False);
            Assert.That(storage.Insert(car, item, out _, user: passenger), Is.True);
            Assert.That(hands.TryPickupAnyHand(outside, item), Is.False);
            Assert.That(hands.TryPickupAnyHand(passenger, item), Is.True);
            var target = map.GridCoords.Offset(Vector2.UnitX);
            Assert.That(hands.TryDrop(passenger, item, target), Is.False);
            Assert.That(server.System<PredictedThrowSystem>().ThrowHeldItem(passenger, target), Is.False);
            Assert.That(hands.IsHolding(passenger, item), Is.True);

            var spare = entities.SpawnEntity("Crowbar", new EntityCoordinates(car, Vector2.Zero));
            hands.PickupOrDrop(passenger, spare);
            Assert.That(hands.IsHolding(passenger, spare), Is.True);
            var overflow = entities.SpawnEntity("Crowbar", new EntityCoordinates(car, Vector2.Zero));
            hands.PickupOrDrop(passenger, overflow);
            Assert.That(entities.GetComponent<TransformComponent>(overflow).ParentUid, Is.EqualTo(map.Grid.Owner));
            buckle.Unbuckle(passenger, null);
            Assert.That(hands.TryDrop(passenger, item, target), Is.True);
            Assert.That(hands.TryPickupAnyHand(passenger, item), Is.True);
            Assert.That(ui.IsUiOpen(car, key, passenger), Is.False);
            Toggle();
            Assert.That(ui.TryOpenUi(car, key, outside), Is.True);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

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
            car = entities.SpawnEntity("SCMVehicleSport", entities.GetComponent<TransformComponent>(driver).Coordinates);
            Assert.That(buckle.TryBuckle(driver, driver, car));
            var passenger = Seat(entities, buckle, car, 1);
            void CheckWindows(EntityUid user, bool open)
            {
                var blast = new GetExplosionResistanceEvent("Default");
                entities.EventBus.RaiseLocalEvent(user, ref blast);
                Assert.That(blast.DamageCoefficient, Is.EqualTo(open ? 1f : 0.75f));
                var gun = new SCMGetGunEvent();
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
            var raise = server.ResolveDependency<ILocalizationManager>().GetString("scm-vehicle-windows-up");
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

    [TestCase("SCMVehicleSport", 1.26f)]
    [TestCase("SCMVehicleCoupe", 1.12f)]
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
                if (client.EntMan.GetComponent<MetaDataComponent>(child).EntityPrototype?.ID == "SCMVehicleInteriorVisual")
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

    [TestCase("SCMVehicleHumvee")]
    [TestCase("SCMVehicleBuggy")]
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
                if (proto == "SCMVehicleBuggy")
                {
                    using var children = client.EntMan.GetComponent<TransformComponent>(uid).ChildEnumerator;
                    while (children.MoveNext(out var child))
                    {
                        if (client.EntMan.GetComponent<MetaDataComponent>(child).EntityPrototype?.ID != "SCMVehicleBuggyOverlayVisual")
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
    // SCM-end

    // SCM-start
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

            vehicle = entities.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, 0.5f, 0.01f));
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
            vehicle = entities.SpawnEntity("SCMVehicleHumvee", map.GridCoords);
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
    // SCM-end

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
            car = entities.SpawnEntity("SCMVehicleSport", new EntityCoordinates(map.Grid, Vector2.Zero));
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
            vehicle = entities.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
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
    // SCM-end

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
            var vehicle = entMan.SpawnEntity("SCMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            Assert.That(hardpoints.GetSlotItem(vehicle, "turret"), Is.Null);
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out _, out _), Is.False);
            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    // SCM-start
    [TestCase("SCMVehicleHumvee", 4, 1, 1.5f)]
    [TestCase("SCMVehicleSPPVan", 1, 2, 1.5f)]
    [TestCase("SCMVehicleTank", 2, 1, 2f)]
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
            if (proto == "SCMVehicleHumvee")
            {
                var containers = server.System<SharedContainerSystem>();
                Assert.That(containers.Insert(entMan.SpawnEntity("SCMHumveeTurretArmed", map.GridCoords), containers.GetContainer(vehicle, "turret")));
            }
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

            var passengerEv = new SCMGetShootOriginEvent(personal, target);
            entMan.EventBus.RaiseLocalEvent(passenger, ref passengerEv);
            Assert.That(passengerEv.Origin, Is.Null);
            var selection = new SCMGetGunEvent();
            entMan.EventBus.RaiseLocalEvent(passenger, ref selection);
            Assert.That(selection.BlockFallback, Is.True);
            Assert.That(selection.Gun, Is.Null);

            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var cannon, out var gun), Is.True);
            var attempt = new ShotAttemptedEvent { User = passenger, Used = (cannon!.Value, gun!) };
            entMan.EventBus.RaiseLocalEvent(passenger, ref attempt);
            Assert.That(attempt.Cancelled, Is.True);
            TakeTurret(entMan, vehicle, gunner);
            var allowed = new ShotAttemptedEvent { User = gunner, Used = attempt.Used };
            entMan.EventBus.RaiseLocalEvent(gunner, ref allowed);
            Assert.That(allowed.Cancelled, Is.False);
            // SCM-end
            var gunnerEv = new SCMGetShootOriginEvent(cannon!.Value, target);
            entMan.EventBus.RaiseLocalEvent(gunner, ref gunnerEv);
            Assert.That(gunnerEv.Origin, Is.Not.Null);
            var muzzle = xformSys.ToMapCoordinates(gunnerEv.Origin!.Value).Position;
            Assert.That(muzzle, Is.Not.EqualTo(xformSys.GetWorldPosition(gunner)));
            Assert.That(muzzle.Length(), Is.LessThan(maxMuzzle));

            entMan.DeleteEntity(vehicle);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("SCMVehicleTank", 0, false, false)]
    [TestCase("SCMVehicleTank", 2, false, false)]
    [TestCase("SCMVehicleTankOneMan", 0, true, false)] // SCM
    [TestCase("SCMVehicleHumvee", 1, true, false)]
    [TestCase("SCMVehicleBuggy", 1, true, true)]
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
            var vehicle = entMan.SpawnEntity("SCMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            var gunner = Seat(entMan, buckle, vehicle, 1);
            TakeTurret(entMan, vehicle, gunner); // SCM
            var turret = entMan.GetComponent<VehicleTurretComponent>(vehicle);
            turret.Rotation = new Angle(MathF.PI / 2f);
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var cannon, out _), Is.True);

            // -- Корпус смотрит на юг (ось башни -1, 0 px), ствол на восток: в ракурсе East дуло нарисовано в 40, 6 px от центра башни
            var expected = new Vector2(39f, 6f) / 32f;

            var flash = new SCMGetMuzzleFlashOriginEvent();
            entMan.EventBus.RaiseLocalEvent(cannon!.Value, ref flash);
            Assert.That(flash.Origin, Is.Not.Null);
            Assert.That(Vector2.Distance(xformSys.ToMapCoordinates(flash.Origin!.Value).Position, expected), Is.LessThan(0.01f));

            var shot = new SCMGetShootOriginEvent(cannon.Value, new EntityCoordinates(map.MapUid, new Vector2(10f, 0.2f)));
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
            vehicle = entMan.SpawnEntity("SCMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            TakeTurret(entMan, vehicle, Seat(entMan, server.System<SharedBuckleSystem>(), vehicle, 1)); // SCM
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
            vehicle = entMan.SpawnEntity("SCMVehicleTank", map.GridCoords);
            TakeTurret(entMan, vehicle, Seat(entMan, server.System<SharedBuckleSystem>(), vehicle, 1)); // SCM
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

    // SCM-start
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
            buggy = entities.SpawnEntity("SCMVehicleBuggy", map.GridCoords);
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
            buggy = entities.SpawnEntity("SCMVehicleBuggy", map.GridCoords);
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
            var text = server.ResolveDependency<ILocalizationManager>().GetString("scm-vehicle-verb-eject",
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
    // SCM-end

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
            vehicle = entMan.SpawnEntity("SCMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            driver = Seat(entMan, buckle, vehicle, 0);
        });

        await pair.RunTicksSync(timing.TickRate);

        await server.WaitAssertion(() =>
        {
            var engine = entMan.GetComponent<VehicleEngineComponent>(vehicle);
            engine.EngineOn = true;
            exitDelay = engine.ExitDelay;
            Assert.That(exitDelay, Is.EqualTo(TimeSpan.FromSeconds(1.3))); // SCM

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
            vehicle = entMan.SpawnEntity("SCMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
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

            var vehicle = entMan.SpawnEntity("SCMVehicleHumvee", map.GridCoords);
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

    // SCM-start
    [TestCase("SCMVehicleTank", 1, 12)]
    [TestCase("SCMVehicleTankLongstreet", 1, 24)]
    public async Task TankCannonSwitchesLoadsAndFiresShells(string proto, int seat, int capacity)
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
            vehicle = entMan.SpawnEntity(proto, new MapCoordinates(Vector2.Zero, map.MapId));
            gunner = Seat(entMan, buckle, vehicle, seat);
            TakeTurret(entMan, vehicle, gunner); // SCM
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(hardpoints.TryGetWeapon(vehicle, HardpointType.Cannon, out var weapon, out _), Is.True);
            cannon = weapon!.Value;
            var mag = entMan.GetComponent<VehicleShellMagazineComponent>(cannon);
            Assert.That(mag.Counts, Is.EqualTo(new[] { capacity, capacity, capacity }));

            var ev = new VehicleSwitchShellActionEvent { Performer = gunner };
            entMan.EventBus.RaiseLocalEvent(vehicle, ev);
            Assert.That(mag.Selected, Is.EqualTo(1));

            Assert.That(shells.TryFindShellTarget(vehicle, "TankShellHEAT", out _, out _), Is.False);
            mag.Counts[2] = 4;
            Assert.That(shells.TryFindShellTarget(vehicle, "TankShellHEAT", out var target, out var index), Is.True);
            Assert.That(index, Is.EqualTo(2));
            Assert.That(shells.AddShells(target, index, 100), Is.EqualTo(capacity - 4));
        });

        await pair.RunTicksSync(timing.TickRate * 5);

        await server.WaitAssertion(() =>
        {
            var gun = entMan.GetComponent<GunComponent>(cannon);
            gunSys.AttemptShoot(gunner, cannon, gun, new EntityCoordinates(map.MapUid, new Vector2(0f, -10f)));
            var mag = entMan.GetComponent<VehicleShellMagazineComponent>(cannon);
            Assert.That(mag.Counts, Is.EqualTo(new[] { capacity, capacity - 1, capacity }));
        });

        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task HoverTankFusedRoundsClearMovingHull()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var crews = new List<(EntityUid Tank, EntityUid Driver)>();
        EntityUid target = default;
        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            target = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.5f, -10.5f));
            // На тестовой карте нет кислорода. Сохраняем результат поджога до проверки.
            em.GetComponent<Content.Shared.Atmos.Components.FlammableComponent>(target).CanExtinguish = false;
            Arm(0.5f, "SCMVehicleTankLongstreetDrgnOneMan", null);
            Arm(-15.5f, "SCMVehicleTankLongstreetOneMan", "SCMTankSmoke");
            Arm(16.5f, "SCMVehicleTankTyphoonOneMan", "SCMTankFlare");

            void Arm(float x, string prototype, string support)
            {
                var pos = new EntityCoordinates(map.Grid, x, 0.5f);
                var tank = em.SpawnEntity(prototype, pos);
                var driver = Seat(em, server.System<SharedBuckleSystem>(), tank, 0);
                if (support != null)
                {
                    var containers = server.System<SharedContainerSystem>();
                    Assert.That(containers.Insert(em.SpawnEntity(support, pos), containers.GetContainer(tank, "support")));
                }
                TakeTurret(em, tank, driver);
                if (support != null)
                    em.EventBus.RaiseLocalEvent(tank, new VehicleSwitchWeaponActionEvent { Performer = driver });
                StartEngine(em, server.Timing, tank);
                em.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up;
                crews.Add((tank, driver));
            }
        });

        await pair.RunTicksSync(server.Timing.TickRate / 2);
        await server.WaitAssertion(() =>
        {
            foreach (var (tank, driver) in crews)
            {
                var pos = em.GetComponent<TransformComponent>(tank).Coordinates;
                Assert.That(pos.Position.Y, Is.LessThan(0.5f));
                var turret = em.GetComponent<VehicleTurretComponent>(tank);
                Assert.That(server.System<VehicleTurretSystem>().TryGetSelectedWeapon(tank, turret, out var weapon, out var gun));
                server.System<SharedGunSystem>().AttemptShoot(driver, weapon!.Value, gun!, pos.Offset(-Vector2.UnitY * 16));
            }
        });

        await pair.RunTicksSync(server.Timing.TickRate);
        await server.WaitAssertion(() =>
        {
            bool Landed(string id) => em.EntityQuery<MetaDataComponent, TransformComponent>().Any(e =>
                e.Item1.EntityPrototype?.ID == id && e.Item2.GridUid == map.Grid.Owner && e.Item2.LocalPosition.Y < -6f);

            Assert.That(em.GetComponent<Content.Shared.Atmos.Components.FlammableComponent>(target).OnFire);
            Assert.That(Landed("Smoke"));
            Assert.That(Landed("SCMTankBurningFlare"));
            foreach (var (tank, _) in crews)
                Assert.That(em.GetComponent<DamageableComponent>(tank).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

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
            vehicle = entMan.SpawnEntity("SCMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            gunner = Seat(entMan, buckle, vehicle, 1);
            TakeTurret(entMan, vehicle, gunner); // SCM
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

    [TestCase("SCMVehicleTank")]
    [TestCase("SCMVehicleSPPVan")]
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
            vehicle = entMan.SpawnEntity("SCMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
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

    // SCM-start
    [TestCase("SCMVehicleTankLongstreet")]
    [TestCase("SCMVehicleTankFV150H")]
    public async Task HoverBrakeOnWeightlessDeck(string proto)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            server.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, Vector2i.Zero, map.Tile.Tile);
            var tank = entities.SpawnEntity(proto, new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var driver = Seat(entities, server.System<SharedBuckleSystem>(), tank, 0);
            StartEngine(entities, server.Timing, tank);
            var mover = entities.GetComponent<GridVehicleMoverComponent>(tank);
            var body = entities.GetComponent<PhysicsComponent>(tank);
            var input = entities.GetComponent<InputMoverComponent>(driver);
            var hover = server.System<HoverVehicleSystem>();
            server.System<GridVehicleMoverSystem>().Update(1f / 30f);
            Assert.That(mover.Floating, Is.True);

            float SlowDown(MoveButtons buttons)
            {
                input.HeldMoveButtons = buttons;
                server.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>().SetLinearVelocity(tank, Vector2.UnitX * 6f);
                hover.Update(0.1f);
                return body.LinearVelocity.Length();
            }

            var coast = SlowDown(MoveButtons.None);
            Assert.That(SlowDown(MoveButtons.Walk), Is.LessThan(coast));
            Assert.That(mover.Handbrake, Is.True);
            server.System<VehicleEngineSystem>().Stall(tank);
            hover.Update(0.1f);
            Assert.That(mover.Handbrake, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("VehicleSCMHoverbike")]
    [TestCase("SCMVehicleTankLongstreet")]
    public async Task HoverFuelTracksThrustAndCoasting(string proto)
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
            bike = entities.SpawnEntity(proto, map.GridCoords);
            driver = Seat(entities, server.System<SharedBuckleSystem>(), bike, 0);
            var fuel = entities.GetComponent<VehicleFuelComponent>(bike);
            fuel.ConsumptionPerMinute = 60f;
            fuel.UpdateInterval = 0.1f;
            initial = fuelSystem.GetFuel(bike, fuel).Float();
            StartEngine(entities, timing, bike);
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up | MoveButtons.Left;
        });

        await pair.RunTicksSync(timing.TickRate);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(bike);
            Assert.That(mover.Floating, Is.True);
            if (proto == "SCMVehicleTankLongstreet")
                Assert.That(MathF.Abs(mover.AngularVelocityDegrees), Is.EqualTo(132f).Within(0.1f));
            Assert.That(mover.EngineLoad, Is.EqualTo(1f));
            afterThrust = fuelSystem.GetFuel(bike, entities.GetComponent<VehicleFuelComponent>(bike)).Float();
            Assert.That(initial - afterThrust, Is.GreaterThan(0.7f));
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.None;
        });

        await pair.RunTicksSync(timing.TickRate);
        await server.WaitAssertion(() =>
        {
            var fuel = entities.GetComponent<VehicleFuelComponent>(bike);
            var speed = entities.GetComponent<PhysicsComponent>(bike).LinearVelocity.Length();
            if (proto == "SCMVehicleTankLongstreet")
                Assert.That(speed, Is.Zero);
            else
                Assert.That(speed, Is.Positive);
            Assert.That(entities.GetComponent<GridVehicleMoverComponent>(bike).EngineLoad, Is.Zero);
            Assert.That(entities.GetComponent<GridVehicleMoverComponent>(bike).AngularVelocityDegrees, Is.Zero);
            Assert.That(afterThrust - fuelSystem.GetFuel(bike, fuel).Float(), Is.InRange(0.15f, 0.5f));
        });

        var tank = proto == "SCMVehicleTankLongstreet";
        var limit = (tank ? 90f : 50f) / 3.6f;
        void Input(MoveButtons buttons) => entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = buttons;
        float Speed() => entities.GetComponent<PhysicsComponent>(bike).LinearVelocity.Length();

        await server.WaitPost(() => Input(MoveButtons.Up));
        if (tank)
        {
            await pair.RunTicksSync(3 * timing.TickRate);
            await server.WaitAssertion(() => Assert.That(Speed(), Is.EqualTo(12f).Within(0.25f)));
        }
        await pair.RunTicksSync((tank ? 4 : 5) * timing.TickRate);
        await server.WaitAssertion(() =>
        {
            var ground = entities.GetComponent<GridVehicleMoverComponent>(bike).MaxSpeed;
            Assert.That(ground * 3.6f, Is.EqualTo(tank ? 25f : 35f).Within(0.01f));
            Assert.That(Speed(), Is.EqualTo(limit).Within(0.02f));
            Input(MoveButtons.Up | MoveButtons.Left);
        });
        await pair.RunTicksSync(tank ? timing.TickRate * 3 / 2 : timing.TickRate);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(bike);
            Assert.That(MathF.Abs(mover.DriftDegrees), Is.InRange(35f, 50.01f));
            var rotation = server.System<SharedTransformSystem>().GetWorldRotation(bike);
            var heading = Angle.FromWorldVec(entities.GetComponent<PhysicsComponent>(bike).LinearVelocity);
            Assert.That(Angle.ShortestDistance(heading, rotation).Degrees, Is.EqualTo(mover.DriftDegrees).Within(1));
            Input(MoveButtons.Walk | MoveButtons.Up);
        });
        await pair.RunTicksSync(timing.TickRate / 2);
        await server.WaitAssertion(() => Assert.That(Speed() / limit, Is.InRange(0.5f, 0.65f)));
        await pair.RunTicksSync(timing.TickRate);
        await server.WaitAssertion(() =>
        {
            Assert.That(Speed(), Is.Zero);
            Input(MoveButtons.Up);
        });

        if (tank)
        {
            await pair.RunTicksSync(6 * timing.TickRate);
            await server.WaitPost(() =>
            {
                server.System<VehicleEngineSystem>().Stall(bike);
                Input(MoveButtons.None);
            });
            await pair.RunTicksSync(timing.TickRate);
            await server.WaitAssertion(() => Assert.That(Speed(), Is.GreaterThan(21f)));
        }

        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task FuelTankRejectsOtherReagents()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var vehicle = entMan.SpawnEntity("SCMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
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

            // SCM-start
            solutions.RemoveAllSolution(tank.Value);
            solutions.TryAddReagent(tank.Value, "Plasma", FixedPoint2.New(50), out _);
            foreach (var id in new[] { "SCMVehicleTank", "SCMVehicleTankLongstreetOneMan" })
            {
                var hull = entMan.SpawnEntity(id, map.GridCoords);
                var fuel = entMan.GetComponent<VehicleFuelComponent>(hull);
                Assert.That(fuel.Reagent.Id, Is.EqualTo("Plasma"));
                Assert.That(server.System<VehicleFuelSystem>().GetFuel(hull, fuel).Int(), Is.EqualTo(500));
                var welding = new SolutionTransferAttemptEvent(fuelCan, hull);
                entMan.EventBus.RaiseLocalEvent(hull, ref welding);
                Assert.That(welding.CancelReason, Is.Not.Null);
                var plasma = new SolutionTransferAttemptEvent(waterCan, hull);
                entMan.EventBus.RaiseLocalEvent(hull, ref plasma);
                Assert.That(plasma.CancelReason, Is.Null);
            }
            // SCM-end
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
            // SCM-start
            var wall = entMan.SpawnEntity("WallSolid", pos.Offset(Vector2.UnitX));
            var opposite = entMan.SpawnEntity("WallSolid", pos.Offset(-Vector2.UnitX));
            var shard = entMan.SpawnEntity("SCMShrapnelTankFlechette", pos);
            Assert.That(entMan.GetComponent<Robust.Shared.Spawners.TimedDespawnComponent>(shard).Lifetime, Is.EqualTo(0.75f));
            var fragment = entMan.GetComponent<ShellFragmentComponent>(shard);
            Assert.That(fragment.WallRicochetChance, Is.EqualTo(0.3f));
            fragment.WallRicochetChance = 1f;
            server.System<SharedGunSystem>().ShootProjectile(shard, Vector2.UnitX, Vector2.Zero, map.MapUid);
            // SCM-end
            var proj = entMan.GetComponent<ProjectileComponent>(shard);
            var body = entMan.GetComponent<PhysicsComponent>(shard);

            projectiles.ProjectileCollide((shard, proj, body), first);
            Assert.That(proj.ProjectileSpent, Is.False);

            projectiles.ProjectileCollide((shard, proj, body), second);
            Assert.That(proj.ProjectileSpent, Is.False);
            Assert.That(entMan.GetComponent<DamageableComponent>(second).TotalDamage, Is.GreaterThan(FixedPoint2.Zero));

            // SCM-start
            projectiles.ProjectileCollide((shard, proj, body), wall);
            Assert.That(body.LinearVelocity.X, Is.Negative);
            projectiles.ProjectileCollide((shard, proj, body), opposite);
            Assert.That(body.LinearVelocity.X, Is.Positive);
            // SCM-end
            projectiles.ProjectileCollide((shard, proj, body), wall);
            Assert.That(proj.ProjectileSpent, Is.True);
        });

        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public async Task GrenadePelletsStopButHeatFragmentsCrossWalls()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var guns = server.System<SharedGunSystem>();
        var map = await pair.CreateTestMap();
        var pellets = new List<EntityUid>();
        EntityUid target = default;
        await server.WaitAssertion(() =>
        {
            em.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            target = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 1.65f, 0.5f));
            var cannon = em.SpawnEntity("SCMTankCannon", new EntityCoordinates(map.Grid, -3f, 0.5f));
            var shell = em.SpawnEntity("SCMBulletTankHEAT", new EntityCoordinates(map.Grid, -0.5f, 3f));
            var speed = em.GetComponent<GunComponent>(cannon).ProjectileSpeed;
            guns.ShootProjectile(shell, Vector2.UnitX, Vector2.Zero, cannon, speed: speed);
            Assert.That(em.GetComponent<PhysicsComponent>(shell).LinearVelocity.X, Is.EqualTo(70f));

            foreach (var id in new[] { "PelletClusterLethal", "PelletClusterIncendiary", "PelletClusterRubber", "SCMPelletTankHEAT" })
            {
                var pellet = em.SpawnEntity(id, new EntityCoordinates(map.Grid, -0.3f, 0.5f));
                guns.ShootProjectile(pellet, Vector2.UnitX, Vector2.Zero, cannon);
                if (id != "SCMPelletTankHEAT")
                    pellets.Add(pellet);
            }
        });

        await pair.RunTicksSync(server.ResolveDependency<IGameTiming>().TickRate / 8);

        await server.WaitAssertion(() =>
        {
            foreach (var pellet in pellets)
                Assert.That(em.Deleted(pellet), Is.True);
            Assert.That(em.GetComponent<DamageableComponent>(target).Damage.DamageDict["Piercing"], Is.EqualTo(FixedPoint2.New(54)));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("VehicleSCMMotorcycle", 1, 270, false)]
    [TestCase("VehicleSCMMotorcycle", 1, 280, true)]
    [TestCase("VehicleSCMATV", 2, 0, false)]
    public async Task BikeCrashThrowsRidersOff(string proto, int seats, int initialDamage, bool wrecked)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var riders = new List<EntityUid>();
        EntityUid bike = default;
        await server.WaitAssertion(() =>
        {
            PrepareFloor(entities, map);
            bike = entities.SpawnEntity(proto, new EntityCoordinates(map.Grid, 0.5f, 1.55f));
            Assert.That(entities.GetComponent<StrapSlotsComponent>(bike).Offsets, Has.Count.EqualTo(seats));
            for (var i = 0; i < seats; i++)
                riders.Add(Seat(entities, server.System<SharedBuckleSystem>(), bike, i));

            entities.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            if (initialDamage > 0)
            {
                var damage = new DamageSpecifier();
                damage.DamageDict["Blunt"] = initialDamage;
                server.System<DamageableSystem>().TryChangeDamage(bike, damage, ignoreResistances: true);
            }
        });

        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(bike);
            mover.Deceleration = 0f;
            mover.CurrentSpeed = 7.1f;
            mover.IsMoving = true;
            // До следующего шага физики различаем выброс с импульсом и простое отстёгивание.
            server.System<GridVehicleMoverSystem>().Update(1f / 30f);
            Assert.That(entities.GetComponent<VehicleIntegrityComponent>(bike).Wrecked, Is.EqualTo(wrecked));
            foreach (var rider in riders)
            {
                Assert.That(entities.GetComponent<BuckleComponent>(rider).Buckled, Is.False);
                Assert.That(entities.HasComponent<ThrownItemComponent>(rider), Is.True);
                Assert.That(entities.GetComponent<PhysicsComponent>(rider).LinearVelocity.Y, Is.LessThan(0f));
            }
        });

        await pair.CleanReturnAsync();
    }

    [TestCase(null, 0.5f, 1.2f)]
    [TestCase("Crowbar", 0.5f, 1.2f)]
    [TestCase("BlastDoor", 0.5f, 0.6f)]
    [TestCase("WallSolid", -0.2f, 0.6f)] // Центр проходит мимо угла, край тела пересекает стену.
    public async Task VehiclePushesPedestrianOnlyWhenClear(string obstacle, float y, float expectedX)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid car = default, mob = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            car = entities.SpawnEntity("SCMVehicleSport", new EntityCoordinates(map.Grid, 0.25f, y + 1.7f));
            mob = entities.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.6f, y));
            if (obstacle != null)
                entities.SpawnEntity(obstacle, new EntityCoordinates(map.Grid, 1.5f, 0.5f));
        });

        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            mover.Deceleration = 0f;
            mover.CurrentSpeed = 2f;
            mover.IsMoving = true;
            server.System<GridVehicleMoverSystem>().Update(1f / 60f);
            Assert.That(entities.GetComponent<TransformComponent>(mob).LocalPosition.X, Is.EqualTo(expectedX).Within(0.001f));
        });

        await pair.CleanReturnAsync();
    }
    // SCM-end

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
            vehicle = entMan.SpawnEntity("SCMVehicleHumvee", map.GridCoords);
            var mover = entMan.GetComponent<GridVehicleMoverComponent>(vehicle);
            mover.CurrentSpeed = 6f;
            mover.IsMoving = true;
            mover.ImpactVelocity = new Vector2(4f, 0f); // SCM
            mover.ImpactSpinDegrees = 90f; // SCM
        });

        await pair.RunTicksSync(timing.TickRate / 2);

        await server.WaitAssertion(() =>
        {
            var mover = entMan.GetComponent<GridVehicleMoverComponent>(vehicle);
            Assert.That(mover.Floating, Is.True);
            Assert.That(mover.CurrentSpeed, Is.EqualTo(0f));
            // SCM-start
            var velocity = entMan.GetComponent<PhysicsComponent>(vehicle).LinearVelocity;
            Assert.That(velocity.Length(), Is.GreaterThan(3f));
            Assert.That(velocity.X, Is.GreaterThan(1f));
            Assert.That(mover.ImpactVelocity, Is.EqualTo(Vector2.Zero));
            Assert.That(mover.ImpactSpinDegrees, Is.Zero);
            // SCM-end
        });

        await pair.CleanReturnAsync();
    }

    // SCM-start
    [TestCase("MobDemon")]
    [TestCase("MobHuman")]
    public async Task PullCannotUnseatRider(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var pulling = server.System<PullingSystem>();
        var buckle = server.System<SharedBuckleSystem>();
        await server.WaitAssertion(() =>
        {
            var car = entities.SpawnEntity("SCMVehicleCoupe", map.GridCoords);
            var rider = entities.SpawnEntity(prototype, map.GridCoords);
            var item = entities.SpawnEntity("Crowbar", map.GridCoords.Offset(Vector2.UnitX));
            Assert.That(pulling.TogglePull(item, rider), Is.True);
            Assert.That(buckle.TryBuckle(rider, rider, car), Is.True);
            Assert.That(pulling.IsPulling(rider), Is.False);
            Assert.That(pulling.TogglePull(item, rider), Is.False);
            Assert.That(entities.GetComponent<BuckleComponent>(rider).BuckledTo, Is.EqualTo(car));
            Assert.That(entities.GetComponent<VehicleOccupantComponent>(rider).Vehicle, Is.EqualTo(car));
            Assert.That(pulling.IsPulled(item), Is.False);
            buckle.Unbuckle(rider, null);
            Assert.That(pulling.TogglePull(item, rider), Is.True);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task TowingInSpacePreservesSharedDrift()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var pos = new EntityCoordinates(map.MapUid, 20f, 20f);
            var tank = entities.SpawnEntity("SCMVehicleTankLongstreet", pos);
            var human = entities.SpawnEntity("MobHuman", pos.Offset(new Vector2(1.75f, 0f)));
            Assert.That(server.System<PullingSystem>().TogglePull(tank, human), Is.True);
            var physics = server.System<Robust.Shared.Physics.Systems.SharedPhysicsSystem>();
            physics.SetLinearVelocity(tank, Vector2.UnitX * 10f);
            physics.SetLinearVelocity(human, Vector2.UnitX * 10f);
            entities.EnsureComponent<Content.Server.Movement.Components.PullMovingComponent>(tank).MovingTo =
                pos.Offset(Vector2.UnitY * 0.5f);
            server.System<Content.Server.Movement.Systems.PullController>().UpdateBeforeSolve(false, 1f / 30f);

            var actor = entities.GetComponent<PhysicsComponent>(human).LinearVelocity;
            var hull = entities.GetComponent<PhysicsComponent>(tank).LinearVelocity;
            Assert.That(actor.X, Is.EqualTo(10f).Within(0.001f));
            Assert.That(hull.X, Is.EqualTo(10f).Within(0.001f));
            Assert.That(hull.Y - actor.Y, Is.EqualTo(0.19f).Within(0.005f));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("SCMVehicleTankLongstreet", 1.23f)]
    [TestCase("VehicleSCMMotorcycle", 0.3f)]
    public async Task TowingKeepsHullSolid(string prototype, float halfWidth)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var pulling = server.System<PullingSystem>();
        EntityUid vehicle = default, human = default;
        float X(EntityUid uid) => entities.GetComponent<TransformComponent>(uid).LocalPosition.X;
        await server.WaitAssertion(() =>
        {
            // До первого обновления плиток человек дышит атмосферой карты. Вакуум замедляет его от холода.
            server.System<AtmosphereSystem>().SetMapAtmosphere(map.MapUid, false, WGPlanetNetworkSystem.SCMStandardAir());
            PrepareFloor(entities, map);
            var pos = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            vehicle = entities.SpawnEntity(prototype, pos);
            human = entities.SpawnEntity("MobHuman", pos.Offset(new Vector2(1.75f, 0)));
            Assert.That(pulling.TogglePull(vehicle, human));
            entities.GetComponent<InputMoverComponent>(human).HeldMoveButtons = MoveButtons.Right;
        });

        await pair.RunTicksSync(server.Timing.TickRate * 6);
        await server.WaitAssertion(() =>
        {
            Assert.That(X(vehicle), Is.GreaterThan(0.7f));
            Assert.That(entities.GetComponent<PhysicsComponent>(vehicle).LinearVelocity.X, Is.EqualTo(0.19f).Within(0.005f));
            entities.GetComponent<InputMoverComponent>(human).HeldMoveButtons = MoveButtons.Left;
        });

        await pair.RunTicksSync(server.Timing.TickRate);
        await server.WaitAssertion(() =>
        {
            Assert.That(pulling.IsPulled(vehicle));
            Assert.That(X(human) - X(vehicle), Is.GreaterThan(halfWidth), "Puller walked inside the hull");
            entities.GetComponent<InputMoverComponent>(human).HeldMoveButtons = MoveButtons.None;
            var driver = Seat(entities, server.System<SharedBuckleSystem>(), vehicle, 0);
            StartEngine(entities, server.Timing, vehicle);
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() => Assert.That(pulling.IsPulled(vehicle), Is.False));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [TestCase("VehicleHoverbikeMailcarrier")]
    [TestCase("VehicleHoverbikeNfsd")]
    [TestCase("VehicleHoverbikePirate")]
    [TestCase("VehicleHoverbikeSyndicate")]
    [TestCase("VehicleSCMHoverbike")]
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
            Assert.That(entMan.GetComponent<CEZPhysicsComponent>(bike).GravityMultiplier, Is.Zero); // SCM
            Assert.That(entMan.HasComponent<VehicleFuelComponent>(bike), Is.True);
            entMan.DeleteEntity(bike);
        });

        await pair.CleanReturnAsync();
    }

    // SCM-start
    [TestCase("SCMVehicleHumveeOneMan", "SCMHumveeTurretArmed")]
    [TestCase("SCMVehicleBuggyOneMan", "SCMBuggyTurretGunnery")]
    [TestCase("SCMVehicleTankOneMan", null)]
    [TestCase("SCMVehicleTankFV150HOneMan", null)] // SCM
    [TestCase("SCMVehicleTankSyndicateOneMan", null)]
    [TestCase("SCMVehicleTankLongstreetOneMan", null)]
    [TestCase("SCMVehicleSPPVanOneMan", null)]
    public async Task OneManDriverAlsoGuns(string proto, string mount)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var buckle = server.System<SharedBuckleSystem>();
        var hands = server.System<SharedHandsSystem>();
        var containers = server.System<SharedContainerSystem>();
        var guns = server.System<SharedGunSystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            PrepareFloor(entities, map);
            var vehicle = entities.SpawnEntity(proto, map.GridCoords);
            var seats = entities.GetComponent<VehicleSeatsComponent>(vehicle);
            var driver = Seat(entities, buckle, vehicle, 0);
            Assert.That(seats.Driver, Is.EqualTo(driver));
            Assert.That(seats.Gunner, Is.EqualTo(driver));
            int FreeHands() => hands.EnumerateHands(driver).Count(hand =>
                hand.HeldEntity is not { } held || entities.IsQueuedForDeletion(held));
            Assert.That(FreeHands(), Is.EqualTo(1));
            Assert.That(guns.TryGetGun(driver, out _, out _), Is.False);
            if (mount != null)
                Assert.That(containers.Insert(entities.SpawnEntity(mount, map.GridCoords), containers.GetContainer(vehicle, "turret")));

            TakeTurret(entities, vehicle, driver);
            Assert.That(FreeHands(), Is.Zero);
            StartEngine(entities, server.Timing, vehicle);
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up;
            server.System<GridVehicleMoverSystem>().Update(1f / 30f);
            Assert.That(entities.GetComponent<GridVehicleMoverComponent>(vehicle).CurrentSpeed, Is.Positive);
            Assert.That(guns.TryGetGun(driver, out var weapon, out var gun));
            int Ammo()
            {
                var count = new GetAmmoCountEvent();
                entities.EventBus.RaiseLocalEvent(weapon, ref count);
                return count.Count;
            }
            var ammo = Ammo();
            guns.AttemptShoot(driver, weapon, gun!, map.GridCoords.Offset(new Vector2(0f, -10f)));
            Assert.That(Ammo(), Is.LessThan(ammo));

            entities.EventBus.RaiseLocalEvent(vehicle, new VehicleTurretControlActionEvent { Performer = driver });
            Assert.That(FreeHands(), Is.EqualTo(1));
            Assert.That(guns.TryGetGun(driver, out _, out _), Is.False);
            Assert.That(seats.Driver, Is.EqualTo(driver));
            buckle.Unbuckle(driver, null);
            Assert.That(seats.Gunner, Is.Null);
            Assert.That(FreeHands(), Is.EqualTo(2));
        });

        await pair.CleanReturnAsync();
    }
    // SCM-end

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
            var vehicle = entMan.SpawnEntity("SCMVehicleTank", new MapCoordinates(Vector2.Zero, map.MapId));
            gunner = Seat(entMan, buckle, vehicle, 1);
            TakeTurret(entMan, vehicle, gunner); // SCM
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
            var atv = entMan.SpawnEntity("VehicleSCMATV", new MapCoordinates(Vector2.Zero, map.MapId));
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
            var cart = entMan.SpawnEntity("VehicleSCMJanicart", coords);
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
            var vehicle = entMan.SpawnEntity("SCMVehicleHumvee", new MapCoordinates(Vector2.Zero, map.MapId));
            var mob = entMan.SpawnEntity("MobHuman", entMan.GetComponent<TransformComponent>(vehicle).Coordinates);
            Assert.That(standing.Down(mob), Is.True);
            Assert.That(buckle.TryBuckle(mob, mob, vehicle), Is.False);
            Assert.That(entMan.GetComponent<BuckleComponent>(mob).Buckled, Is.False);

            Assert.That(standing.Stand(mob), Is.True);
            Assert.That(buckle.TryBuckle(mob, mob, vehicle), Is.True);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("SCMBulletTankHEAT", "SCMPelletTankHEAT")]
    [TestCase("SCMBulletTankFlechette", "SCMShrapnelTankFlechette")]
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
            Assert.That(projectile.SpeedMultiplier, Is.EqualTo(2f)); // SCM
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
            humvee = entMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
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
            humvee = entMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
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

    // SCM-start
    [Test]
    public async Task PlatformRepairsOnlyTheClickedProjectionWhileManned()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var buckle = server.System<SharedBuckleSystem>();
        var map = pair.TestMap!;
        var first = new Vector2i(0, 8);
        var second = new Vector2i(0, 7);
        EntityUid platform = default;

        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            var catwalk = em.SpawnEntity("Catwalk", new EntityCoordinates(map.Grid, 0.5f, 8.5f));
            server.System<SharedShipRepairSystem>().GenerateRepairData(map.Grid);
            em.DeleteEntity(catwalk);
            maps.SetTile(map.Grid, map.Grid.Comp, first, Tile.Empty);
            maps.SetTile(map.Grid, map.Grid.Comp, second, Tile.Empty);

            platform = em.SpawnEntity("SCMVehicleTankPlatformOneMan", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            Assert.That(buckle.TryBuckle(driver, driver, platform));
            var passenger = Seat(em, buckle, platform, 1);
            StartEngine(em, server.Timing, platform);
            var charges = em.GetComponent<LimitedChargesComponent>(platform);
            Assert.That((charges.Charges, charges.MaxCharges), Is.EqualTo((500, 1500)));
            var matter = em.SpawnEntity("ShipRepairDeviceAmmo", new EntityCoordinates(platform, Vector2.Zero));
            var hands = server.System<SharedHandsSystem>();
            hands.PickupOrDrop(passenger, matter);
            Assert.That(hands.IsHolding(passenger, matter), Is.True);
            em.EventBus.RaiseLocalEvent(matter, new UseInHandEvent(passenger));
            Assert.That(charges.Charges, Is.EqualTo(600));

            Assert.That(em.HasComponent<RepairDataEyeComponent>(driver), Is.False);
            var actions = server.System<SharedActionsSystem>();
            var (id, button) = actions.GetActions(driver).Single(a => a.Comp is InstantActionComponent
                { Event: VehicleTurretControlActionEvent });
            Assert.That(button.Enabled, Is.True);
            actions.PerformAction(driver, null, id, button, button.BaseEvent, server.Timing.CurTime);
            Assert.That(em.HasComponent<RepairDataEyeComponent>(driver), Is.True);
            Assert.That(em.HasComponent<RepairDataEyeComponent>(passenger), Is.False);
        });

        int Ghosts()
        {
            var count = 0;
            var query = client.EntMan.AllEntityQueryEnumerator<MetaDataComponent>();
            while (query.MoveNext(out _, out var meta))
            {
                if (meta.EntityPrototype?.ID == "RepairGhost")
                    count++;
            }
            return count;
        }

        var interaction = server.System<SharedInteractionSystem>();
        var target = new EntityCoordinates(map.MapUid, 0.5f, 8.5f);
        await pair.RunTicksSync(16);
        await client.WaitAssertion(() => Assert.That(Ghosts(), Is.EqualTo(3)));
        await server.WaitAssertion(() =>
        {
            interaction.UserInteraction(driver, new EntityCoordinates(map.MapUid, 0.5f, 8.6f), null);
            Assert.That(em.GetComponent<ShipRepairToolComponent>(platform).DoAfters, Is.Empty);
            interaction.UserInteraction(driver, target, null);
            Assert.That(em.GetComponent<ShipRepairToolComponent>(platform).DoAfters, Has.Count.EqualTo(1));
        });

        await pair.RunTicksSync(server.Timing.TickRate + 8);
        await client.WaitAssertion(() => Assert.That(Ghosts(), Is.EqualTo(2)));
        await server.WaitAssertion(() =>
        {
            Assert.That(maps.GetTileRef(map.Grid, map.Grid.Comp, first).Tile.TypeId, Is.EqualTo(map.Tile.Tile.TypeId));
            Assert.That(maps.GetTileRef(map.Grid, map.Grid.Comp, second).Tile.IsEmpty, Is.True);
            Assert.That(em.GetComponent<LimitedChargesComponent>(platform).Charges, Is.EqualTo(599));
            interaction.UserInteraction(driver, target, null);
        });
        await pair.RunTicksSync(server.Timing.TickRate * 2);
        await client.WaitAssertion(() => Assert.That(Ghosts(), Is.EqualTo(1)));
        await server.WaitAssertion(() =>
        {
            Assert.That(maps.GetAnchoredEntities(map.Grid, map.Grid.Comp, first)
                .Count(uid => em.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == "Catwalk"), Is.EqualTo(1));
            Assert.That(em.GetComponent<LimitedChargesComponent>(platform).Charges, Is.EqualTo(594));
            var other = new EntityCoordinates(map.Grid, 0.5f, 7.5f);
            interaction.UserInteraction(driver, other, null);
            Assert.That(em.GetComponent<ShipRepairToolComponent>(platform).DoAfters, Has.Count.EqualTo(1));
            em.EventBus.RaiseLocalEvent(platform, new VehicleTurretControlActionEvent { Performer = driver });
            Assert.That(em.HasComponent<RepairDataEyeComponent>(driver), Is.False);
            interaction.UserInteraction(driver, other, null);
        });
        await pair.RunTicksSync(server.Timing.TickRate);
        await client.WaitAssertion(() => Assert.That(Ghosts(), Is.Zero));
        await server.WaitAssertion(() =>
        {
            Assert.That(maps.GetTileRef(map.Grid, map.Grid.Comp, second).Tile.IsEmpty, Is.True);
            Assert.That(em.GetComponent<LimitedChargesComponent>(platform).Charges, Is.EqualTo(594));
            Assert.That(em.GetComponent<ShipRepairToolComponent>(platform).DoAfters, Is.Empty);

            var outside = new EntityCoordinates(map.Grid, 2.4f, 0.5f);
            var loader = em.SpawnEntity("MobHuman", outside);
            var cartridge = em.SpawnEntity("ShipRepairDeviceAmmo", outside);
            server.System<SharedHandsSystem>().PickupOrDrop(loader, cartridge);
            interaction.UserInteraction(loader, new EntityCoordinates(map.Grid, 0.5f, 0.5f), platform);
            Assert.That(em.GetComponent<LimitedChargesComponent>(platform).Charges, Is.EqualTo(694));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PlatformPlowsWallAndLosesOverdriveOnRemoval()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var rate = server.Timing.TickRate;
        EntityUid platform = default, wall = default;

        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            em.EnsureComponent<ProtectedGridComponent>(map.Grid).PreventExplosions = true;
            platform = em.SpawnEntity("SCMVehicleTankPlatformOneMan", new EntityCoordinates(map.Grid, 0.5f, 17.5f));
            var containers = server.System<SharedContainerSystem>();
            var module = em.SpawnEntity("SCMTankOverdrive", map.GridCoords);
            Assert.That(containers.Insert(module, containers.GetContainer(platform, "support")));
            var driver = Seat(em, server.System<SharedBuckleSystem>(), platform, 0);
            wall = em.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 0.5f, 14.5f));
            StartEngine(em, server.Timing, platform);
            em.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up;
        });
        await pair.RunTicksSync(rate * 2);
        await server.WaitAssertion(() =>
        {
            // До упора меньше тайла. Скорости обычного тарана машина здесь не достигнет.
            Assert.That(em.GetComponent<TransformComponent>(platform).LocalPosition.Y, Is.LessThan(17.2f));
            Assert.That(em.GetComponent<DamageableComponent>(wall).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
            em.GetComponent<ProtectedGridComponent>(map.Grid).PreventExplosions = false;
        });
        await pair.RunTicksSync(rate * 5);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.Deleted(wall), "The powered blade must break a wall under sustained forward input.");
            var mover = em.GetComponent<GridVehicleMoverComponent>(platform);
            Assert.That(mover.CurrentSpeed, Is.EqualTo(mover.MaxSpeed * 1.2f).Within(0.01f));
            var containers = server.System<SharedContainerSystem>();
            var support = server.System<HardpointSystem>().GetSlotItem(platform, "support");
            Assert.That(containers.Remove(support!.Value, containers.GetContainer(platform, "support")));
        });
        await pair.RunTicksSync(rate / 2);
        await server.WaitAssertion(() =>
        {
            var mover = em.GetComponent<GridVehicleMoverComponent>(platform);
            Assert.That(mover.CurrentSpeed, Is.EqualTo(mover.MaxSpeed).Within(0.01f));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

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
            humvee = entMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            wall = entMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, new Vector2(0.5f, -2.5f)));
            entMan.GetComponent<GridVehicleMoverComponent>(humvee).CurrentSpeed = 10f;
        });

        await pair.RunTicksSync(12);

        await server.WaitPost(() =>
        {
            firstHit = entMan.GetComponent<DamageableComponent>(wall).TotalDamage;
            Assert.That(firstHit, Is.GreaterThan(FixedPoint2.Zero));

            var other = entMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, new Vector2(20f, 0f)));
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

    // SCM-start
    [TestCase("Table", false)]
    [TestCase("Table", true)]
    [TestCase("N14WindowStoreMiddleHorizontal", true)]
    [TestCase("N14DoorGlassStore", true)]
    [TestCase("N14WindowStoreLeft", false)]
    [TestCase("N14WindowStoreRight", false)]
    [TestCase("N14WindowStoreTop", false)]
    [TestCase("N14WindowStoreBottom", false)]
    [TestCase("N14WindowStoreMiddleHorizontal", false)]
    [TestCase("N14WindowStoreMiddleVertical", false)]
    [TestCase("N14DoorGlass", false)]
    [TestCase("N14DoorGlassDirty", false)]
    [TestCase("N14DoorGlassBroken", false)]
    [TestCase("N14DoorGlassStore", false)]
    [TestCase("N14DoorGlassStoreDirty", false)]
    [TestCase("N14DoorGlassStoreBroken", false)]
    public async Task HumveeSmashesObstacleUnlessGridProtected(string prototype, bool protectedGrid)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var buckle = server.System<SharedBuckleSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid humvee = default;
        EntityUid driver = default;
        EntityUid obstacle = default;

        await server.WaitPost(() =>
        {
            PrepareFloor(entMan, map);
            if (protectedGrid)
                entMan.EnsureComponent<ProtectedGridComponent>(map.Grid).PreventExplosions = true;

            humvee = entMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            driver = Seat(entMan, buckle, humvee, 0);
            obstacle = entMan.SpawnEntity(prototype, new EntityCoordinates(map.Grid, new Vector2(0.5f, -2.5f)));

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
                Assert.That(entMan.EntityExists(obstacle), Is.True, "a protected grid keeps its obstacle");
                Assert.That(y, Is.GreaterThan(-1.5f), $"the humvee stopped at the obstacle (y {y:0.00})");
            }
            else
            {
                Assert.That(entMan.EntityExists(obstacle), Is.False, "a single low-speed pass should clear the obstacle");
                Assert.That(y, Is.LessThan(-3f), $"the humvee drove on through (y {y:0.00})");
            }

            entMan.DeleteEntity(humvee);
        });

        await pair.CleanReturnAsync();
    }
    // SCM-end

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
            humvee = entMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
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
                    var uid = entities.SpawnEntity(bike ? "VehicleSCMMotorcycle" : "SCMVehicleHumvee",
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
            var car = entities.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, 0.5f, -29.7f));
            target = entities.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(bus, -1.17f, 7.5f));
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
    public async Task PickupableMouseIsHitByHull()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid mouse = default;
        await server.WaitPost(() =>
        {
            PrepareFloor(entities, map);
            var car = entities.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
            mouse = entities.SpawnEntity("MobMouse2", new EntityCoordinates(map.Grid, 0f, -1.5f));
            entities.GetComponent<GridVehicleMoverComponent>(car).CurrentSpeed = 8f;
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
            Assert.That(entities.GetComponent<DamageableComponent>(mouse).TotalDamage, Is.GreaterThan(FixedPoint2.Zero)));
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
            car = entities.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, Vector2.Zero));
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

    [TestCase("VehicleSCMMotorcycle", 1.95f, 2f)]
    [TestCase("SCMVehicleHumvee", 0.45f, 0.5f)]
    [TestCase("SCMVehicleSPPVan", 0.2f, 0.25f)]
    [TestCase("SCMVehicleTank", 0f, 0f)]
    [TestCase("VehicleSCMMotorcycle", 0.35f, 0.6f, true)]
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
            var x = target == "SCMVehicleTank" ? 0f : start.X;
            rammer = entMan.SpawnEntity("SCMVehicleHumvee", new EntityCoordinates(map.Grid, x, 0f));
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
            if (target == "SCMVehicleTank")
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
            var humvee = entMan.SpawnEntity("SCMVehicleHumvee", coords);
            var driver = Seat(entMan, buckle, humvee, 0);
            var passenger = Seat(entMan, buckle, humvee, 4); // SCM
            var gunner = Seat(entMan, buckle, humvee, 1); // SCM
            var seats = entMan.GetComponent<VehicleSeatsComponent>(humvee);

            foreach (var bike in new[] { "VehicleSCMMotorcycle", "VehicleSCMATV", "VehicleSCMHoverbike" })
            {
                var open = entMan.SpawnEntity(bike, coords);
                Assert.That(entMan.GetComponent<VehicleSeatsComponent>(open).Lockable, Is.False, $"{bike} has no doors to lock");
                entMan.DeleteEntity(open);
            }

            Verb EjectVerb(EntityUid user, EntityUid target)
            {
                var text = loc.GetString("scm-vehicle-verb-eject", ("target", Identity.Entity(target, entMan)));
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
            // SCM-start
            entMan.EnsureComponent<StunnedComponent>(gunner);
            Assert.That(EjectVerb(gunner, passenger), Is.Null);
            Assert.That(verbs.GetLocalVerbs(humvee, gunner, typeof(AlternativeVerb)).Any(v => v.Text == ejectPassenger.Text), Is.False);
            ejectPassenger.Act();
            Assert.That(entMan.GetComponent<BuckleComponent>(passenger).Buckled, Is.True);
            entMan.RemoveComponent<StunnedComponent>(gunner);
            // SCM-end
            ejectPassenger.Act();
            Assert.That(entMan.GetComponent<BuckleComponent>(passenger).Buckled, Is.False);
            Assert.That(buckle.TryBuckle(passenger, passenger, humvee), Is.False, "the thrown out cannot get back in");

            var ejectGunner = EjectVerb(driver, gunner);
            Assert.That(ejectGunner, Is.Not.Null, "the driver can throw the gunner out");
            ejectGunner.Act();
            Assert.That(entMan.GetComponent<BuckleComponent>(gunner).Buckled, Is.False);

            entMan.EventBus.RaiseLocalEvent(humvee, new VehicleLockActionEvent { Performer = driver });
            Assert.That(seats.Locked, Is.False);
            // SCM-start
            var slots = entMan.GetComponent<StrapSlotsComponent>(humvee);
            slots.Requested[outsider] = 4;
            Assert.That(buckle.TryBuckle(outsider, outsider, humvee), Is.True, "unlocked doors let people in again");
            slots.Requested.Remove(outsider);
            // SCM-end

            var newGunner = Seat(entMan, buckle, humvee, 1); // SCM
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

    // SCM-start
    [Test]
    public async Task BuggyDoesNotFireHandheldTurretWeapon()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var buggy = entities.SpawnEntity("SCMVehicleBuggy", map.GridCoords);
            var gunner = entities.SpawnEntity("MobHuman", map.GridCoords);
            var weapon = entities.SpawnEntity("SCMHumveeCannon", map.GridCoords);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(gunner, weapon));
            var slots = entities.GetComponent<StrapSlotsComponent>(buggy);
            slots.Requested[gunner] = 1;
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(gunner, gunner, buggy));
            slots.Requested.Remove(gunner);
            Assert.That(entities.GetComponent<VehicleSeatsComponent>(buggy).Gunner, Is.EqualTo(gunner));
            Assert.That(server.System<SharedHandsSystem>().IsHolding(gunner, weapon));
            var attempt = new AttemptShootEvent(gunner, null);
            entities.EventBus.RaiseLocalEvent(weapon, ref attempt);
            Assert.That(attempt.Cancelled, Is.True);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task SeatedRiderCannotTakeOutsideStacksOrSlotContents()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var buckle = server.System<SharedBuckleSystem>();
        var hands = server.System<SharedHandsSystem>();
        var stacks = server.System<Content.Shared.Stacks.SharedStackSystem>();
        var slots = server.System<ItemSlotsSystem>();
        await server.WaitAssertion(() =>
        {
            var car = entities.SpawnEntity("SCMVehicleCoupe", map.GridCoords);
            var rider = Seat(entities, buckle, car, 1);
            var held = entities.SpawnEntity("SheetSteel1", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(car, held, out _, user: rider), Is.True);
            Assert.That(hands.TryPickupAnyHand(rider, held), Is.True);

            var floor = entities.SpawnEntity("SheetSteel1", map.GridCoords.Offset(Vector2.UnitX));
            stacks.SetCount(floor, 10);
            void Split() => entities.EventBus.RaiseLocalEvent(floor,
                (object) new Content.Shared.Stacks.StackCustomSplitAmountMessage(2)
                {
                    Actor = rider,
                    UiKey = Content.Shared.Stacks.StackCustomSplitUiKey.Key,
                });

            Split();
            Assert.That(stacks.GetCount(floor), Is.EqualTo(10));
            entities.EventBus.RaiseLocalEvent(floor, new InteractUsingEvent(rider, held, floor, map.GridCoords));
            Assert.That(stacks.GetCount(held), Is.EqualTo(1));
            Assert.That(stacks.GetCount(floor), Is.EqualTo(10));

            const string id = Content.Shared._SCM.Boombox.SharedVehicleRadioSystem.Slot;
            var box = entities.SpawnEntity("PortableBoombox", map.GridCoords.Offset(Vector2.UnitX));
            Assert.That(slots.TryGetSlot(box, id, out var slot), Is.True);
            Assert.That(slot.Item, Is.Not.Null);
            Assert.That(slots.TryEjectToHands(box, slot, rider), Is.False);
            Assert.That(slot.Item, Is.Not.Null);

            var chip = entities.SpawnEntity("BoomboxMusicChipStandard", map.GridCoords);
            Assert.That(slots.TryInsert(car, id, chip, rider), Is.True);
            Assert.That(slots.TryGetSlot(car, id, out var radio), Is.True);
            Assert.That(slots.TryEjectToHands(car, radio, rider), Is.True);
            Assert.That(hands.IsHolding(rider, chip), Is.True);
            Assert.That(slots.CanInsert(box, chip, rider, slot, swap: true), Is.False);

            buckle.Unbuckle(rider, null);
            Assert.That(slots.CanEject(box, rider, slot), Is.True);
            Split();
            Assert.That(stacks.GetCount(floor), Is.EqualTo(8));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task SportReusesSeatActionsAndKeepsBoostCooldown()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var buckle = server.System<SharedBuckleSystem>();
        var actions = server.System<SharedActionsSystem>();
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var car = entities.SpawnEntity("SCMVehicleSport", map.GridCoords);
            var driver = Seat(entities, buckle, car, 0);
            var passenger = Seat(entities, buckle, car, 1);
            EntityUid Windows(EntityUid user) => actions.GetActions(user).Single(a => a.Comp is InstantActionComponent
                { Event: VehicleWindowsActionEvent }).Id;
            Assert.That(Windows(driver), Is.Not.EqualTo(Windows(passenger)));

            var container = server.System<SharedContainerSystem>().GetContainer(car, "actions");
            var count = container.ContainedEntities.Count;
            var (id, boost) = actions.GetActions(driver).Single(a => a.Comp is InstantActionComponent
                { Event: VehicleOverchargeActionEvent });
            actions.PerformAction(driver, null, id, boost, new VehicleOverchargeActionEvent(), server.Timing.CurTime);
            var cooldown = boost.Cooldown;
            Assert.That(cooldown, Is.Not.Null);

            buckle.Unbuckle(driver, null);
            var next = Seat(entities, buckle, car, 0);
            var (nextId, nextBoost) = actions.GetActions(next).Single(a => a.Comp is InstantActionComponent
                { Event: VehicleOverchargeActionEvent });
            Assert.That(nextId, Is.EqualTo(id));
            Assert.That(nextBoost.Cooldown, Is.EqualTo(cooldown));
            Assert.That(Windows(next), Is.Not.EqualTo(Windows(passenger)));
            Assert.That(container.ContainedEntities.Count, Is.EqualTo(count));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase(true)]
    [TestCase(false)]
    public async Task BuggyManualBurstStopsWhenGunnerIsStunned(bool stunned)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid car = default, gunner = default, cannon = default;
        var initial = 0;
        int Rounds() => entities.GetComponent<BallisticAmmoProviderComponent>(cannon).Count;
        await server.WaitAssertion(() =>
        {
            car = entities.SpawnEntity("SCMVehicleBuggy", new MapCoordinates(Vector2.Zero, map.MapId));
            var containers = server.System<SharedContainerSystem>();
            var mount = entities.SpawnEntity("SCMBuggyTurretGunnery", map.GridCoords);
            Assert.That(containers.Insert(mount, containers.GetContainer(car, "turret")));
            gunner = Seat(entities, server.System<SharedBuckleSystem>(), car, 1);
            TakeTurret(entities, car, gunner);
            Assert.That(server.System<HardpointSystem>().TryGetWeapon(car, HardpointType.Cannon, out var weapon, out var gun));
            cannon = weapon!.Value;
            initial = Rounds();
            var target = new EntityCoordinates(map.MapUid, new Vector2(0f, -9f));
            server.System<SharedGunSystem>().AttemptShoot(gunner, cannon, gun!, target);
            Assert.That(Rounds(), Is.EqualTo(initial - 1));
            if (stunned)
                entities.EnsureComponent<StunnedComponent>(gunner);
        });

        await pair.RunTicksSync(server.Timing.TickRate);
        await server.WaitAssertion(() =>
        {
            var gun = entities.GetComponent<GunComponent>(cannon);
            Assert.That(gun.BurstActivated, Is.False);
            Assert.That(Rounds(), Is.EqualTo(initial - (stunned ? 1 : gun.ShotsPerBurstModified)));
            Assert.That(entities.GetComponent<DamageableComponent>(car).TotalDamage, Is.EqualTo(FixedPoint2.Zero));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task ReplacingTurretInvalidatesPendingMountWork()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var hands = server.System<SharedHandsSystem>();
        var containers = server.System<SharedContainerSystem>();
        var mounts = server.System<HardpointSystem>();
        var rate = server.ResolveDependency<IGameTiming>().TickRate;
        var origin = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
        EntityUid car = default, first = default, next = default, gun = default, remover = default, installer = default;

        void BeginWork(EntityUid turret, EntityUid target)
        {
            var label = server.ResolveDependency<ILocalizationManager>().GetString("scm-hardpoint-verb-remove", ("item", turret));
            server.System<SharedVerbSystem>().GetLocalVerbs(car, remover, typeof(AlternativeVerb))
                .Single(v => v.Text == label).Act();
            var coords = em.GetComponent<TransformComponent>(target).Coordinates;
            Assert.That(server.System<SharedInteractionSystem>().InteractUsing(installer, gun, target, coords), Is.True);
        }

        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            car = em.SpawnEntity("SCMVehicleHumvee", origin);
            first = em.SpawnEntity("SCMHumveeTurret", origin);
            Assert.That(containers.Insert(first, containers.GetContainer(car, "turret")), Is.True);
            remover = em.SpawnEntity("MobHuman", origin.Offset(new Vector2(-1.25f, 0f)));
            installer = em.SpawnEntity("MobHuman", origin.Offset(new Vector2(1.25f, 0f)));
            gun = em.SpawnEntity("SCMHumveeCannon", origin);
            Assert.That(hands.TryPickupAnyHand(remover, em.SpawnEntity("Crowbar", origin)), Is.True);
            Assert.That(hands.TryPickupAnyHand(installer, gun), Is.True);
            BeginWork(first, car);
        });
        await pair.RunTicksSync(rate / 2);
        await server.WaitAssertion(() =>
        {
            var mount = containers.GetContainer(car, "turret");
            Assert.That(containers.Remove(first, mount), Is.True);
            server.System<SharedTransformSystem>().SetCoordinates(first, origin.Offset(new Vector2(1.25f, 0.75f)));
            next = em.SpawnEntity("SCMHumveeTurret", origin);
            Assert.That(containers.Insert(next, mount), Is.True);
        });
        await pair.RunTicksSync(rate * 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(hands.IsHolding(installer, gun), Is.True);
            Assert.That(mounts.GetSlotItem(first, "turret-cannon"), Is.Null);
            Assert.That(mounts.GetSlotItem(car, "turret"), Is.EqualTo(next));
            BeginWork(next, first); // Direct installation on the detached turret is still valid.
        });
        await pair.RunTicksSync(rate * 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(mounts.GetSlotItem(first, "turret-cannon"), Is.EqualTo(gun));
            Assert.That(hands.IsHolding(remover, next), Is.True);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase("Syringe", "Water", 0)]
    [TestCase("FoodEgg", "Egg", 0)]
    [TestCase("MopItem", "Water", 0)]
    [TestCase("MopItem", "Blood", 50)]
    [TestCase("JerryCanWeldingFuel", "Water", 0)]
    [TestCase("Syringe", "WeldingFuel", 0)]
    [TestCase("MopItem", "WeldingFuel", 0)]
    [TestCase("JerryCanWeldingFuel", "WeldingFuel", 0)]
    public async Task FuelTankChecksContentsBeforeRefill(string toolId, string reagent, int initial)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var server = pair.Server;
        var driver = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var solutions = server.System<SharedSolutionContainerSystem>();
        await server.WaitAssertion(() =>
        {
            var origin = entities.GetComponent<TransformComponent>(driver).Coordinates;
            var car = entities.SpawnEntity("SCMVehicleHumvee", origin);
            var fuel = entities.GetComponent<VehicleFuelComponent>(car);
            Assert.That(solutions.TryGetSolution(car, fuel.Solution, out var tank, out var contents));
            solutions.RemoveAllSolution(tank!.Value);
            if (initial > 0)
                solutions.TryAddReagent(tank.Value, fuel.Reagent, initial, out _);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car));

            var mechanic = entities.SpawnEntity("MobHuman", origin.Offset(-Vector2.UnitX));
            var tool = entities.SpawnEntity(toolId, origin);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(mechanic, tool));
            var name = toolId switch
            {
                "MopItem" => Content.Shared.Fluids.AbsorbentComponent.SolutionName,
                "FoodEgg" => "food",
                _ => "tank",
            };
            if (entities.TryGetComponent<Content.Shared.Chemistry.Components.InjectorComponent>(tool, out var syringe))
            {
                name = syringe.SolutionName;
                server.System<SharedInjectorSystem>().SetMode((tool, syringe), Content.Shared.Chemistry.Components.InjectorToggleMode.Inject);
            }

            Assert.That(solutions.TryGetSolution(tool, name, out var source, out var liquid));
            if (toolId != "FoodEgg")
            {
                solutions.RemoveAllSolution(source!.Value);
                solutions.TryAddReagent(source.Value, reagent, 10, out _);
                if (toolId == "JerryCanWeldingFuel" && reagent == "Water")
                    solutions.TryAddReagent(source.Value, fuel.Reagent, 5, out _);
            }
            var before = liquid!.Volume;
            Assert.That(before, Is.GreaterThan(FixedPoint2.Zero));
            server.System<SharedInteractionSystem>().InteractUsing(mechanic, tool, car, origin);
            var moved = before - liquid.Volume;
            Assert.That(contents!.Volume, Is.EqualTo(FixedPoint2.New(initial) + moved));
            Assert.That(contents.GetTotalPrototypeQuantity(fuel.Reagent), Is.EqualTo(contents.Volume));
            if (reagent == "WeldingFuel")
            {
                Assert.That(moved, Is.GreaterThan(FixedPoint2.Zero));
                Assert.That(entities.GetComponent<VehicleEngineComponent>(car).EngineOn, Is.True);
            }
            else
            {
                Assert.That(moved, Is.EqualTo(FixedPoint2.Zero));
                Assert.That(entities.IsQueuedForDeletion(tool), Is.False);
            }
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase("SCMVehicleHumvee", "SCMHumveeCannon", "SCMHumveeAmmoBoxCannon")]
    [TestCase("SCMVehicleTank", "SCMTankCannon", "SCMTankAmmoBoxHEAT")]
    public async Task ReloadStaysWithOriginalWeapon(string vehicleId, string gunId, string boxId)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var mounts = server.System<HardpointSystem>();
        var containers = server.System<SharedContainerSystem>();
        var interaction = server.System<SharedInteractionSystem>();
        var origin = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
        var shells = vehicleId == "SCMVehicleTank";
        var initial = shells ? 10 : 490;
        var full = shells ? 12 : 500;
        var amount = 0;
        EntityUid car = default, user = default, box = default, turret = default, first = default, next = default;

        int Ammo(EntityUid gun) => shells
            ? em.GetComponent<VehicleShellMagazineComponent>(gun).Counts[2]
            : em.GetComponent<BallisticAmmoProviderComponent>(gun).Count;

        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            car = em.SpawnEntity(vehicleId, origin);
            user = em.SpawnEntity("MobHuman", origin.Offset(new Vector2(-1.25f, 0f)));
            if (!shells)
                Assert.That(containers.Insert(em.SpawnEntity("SCMHumveeTurretArmed", origin), containers.GetContainer(car, "turret")));
            turret = mounts.GetSlotItem(car, "turret")!.Value;
            first = mounts.GetSlotItem(turret, "turret-cannon")!.Value;
            next = em.SpawnEntity(gunId, origin);
            foreach (var gun in new[] { first, next })
            {
                if (shells)
                    em.GetComponent<VehicleShellMagazineComponent>(gun).Counts[2] = initial;
                else
                    server.System<SharedGunSystem>().SetBallisticUnspawned((gun, em.GetComponent<BallisticAmmoProviderComponent>(gun)), initial);
            }

            box = em.SpawnEntity(boxId, origin);
            amount = em.GetComponent<VehicleAmmoBoxComponent>(box).Amount;
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(user, box));
            Assert.That(interaction.InteractUsing(user, box, car, origin));
        });
        await pair.RunTicksSync(server.Timing.TickRate / 2);
        await server.WaitAssertion(() =>
        {
            var pending = em.GetComponent<Content.Shared.DoAfter.DoAfterComponent>(user).DoAfters.Values;
            Assert.That(pending.Any(d => !d.Cancelled && d.Args.Event is VehicleAmmoLoadDoAfterEvent));
            var slot = containers.GetContainer(turret, "turret-cannon");
            Assert.That(containers.Remove(first, slot));
            Assert.That(containers.Insert(next, slot));
        });
        await pair.RunTicksSync(server.Timing.TickRate * 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(Ammo(first), Is.EqualTo(initial));
            Assert.That(Ammo(next), Is.EqualTo(initial));
            Assert.That(em.GetComponent<VehicleAmmoBoxComponent>(box).Amount, Is.EqualTo(amount));
            Assert.That(interaction.InteractUsing(user, box, car, origin));
        });
        await pair.RunTicksSync(server.Timing.TickRate * 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(Ammo(first), Is.EqualTo(initial));
            Assert.That(Ammo(next), Is.EqualTo(full));
            Assert.That(em.GetComponent<VehicleAmmoBoxComponent>(box).Amount, Is.EqualTo(amount - (full - initial)));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    private static void TakeTurret(IEntityManager entities, EntityUid vehicle, EntityUid user)
    {
        var take = new VehicleTurretControlActionEvent { Performer = user };
        entities.EventBus.RaiseLocalEvent(vehicle, take);
        Assert.That(take.Handled);
        Assert.That(entities.GetComponent<VehicleTurretComponent>(vehicle).Manned);
    }
    // SCM-end

    // SCM-start
    [TestCase("SCMVehicleBuggy", "WGSeaShallows", 0.8f)]
    [TestCase("SCMVehicleHumvee", "WGSeaReef", 0.5325f)]
    [TestCase("SCMVehicleTank", "WGSeaReef", 0.7025f)]
    [TestCase("VehicleSCMMotorcycle", "WGSeaReef", 0f)]
    [TestCase("SCMVehicleSport", "WGSeaReef", 0f)]
    [TestCase("SCMVehicleBuggy", "WGSea", 0f)]
    [TestCase("SCMVehicleTank", "WGSeaTrench", 0f)]
    [TestCase("VehicleSCMHoverbike", "WGSea", 1f)]
    [TestCase("SCMVehicleTankLongstreet", "WGSeaTrench", 1f)]
    public async Task OceanDriveUsesHullAndEngine(string prototype, string floor, float factor)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            em.EnsureComponent<WGSwimSurfaceComponent>(map.Grid);
            var tile = new Tile(server.ResolveDependency<ITileDefinitionManager>()[floor].TileId);
            for (var x = -3; x <= 3; x++)
            for (var y = -3; y <= 3; y++)
                server.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(x, y), tile);

            var vehicle = em.SpawnEntity(prototype, new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var driver = Seat(em, server.System<SharedBuckleSystem>(), vehicle, 0);
            StartEngine(em, server.Timing, vehicle);
            var engine = em.GetComponent<VehicleEngineComponent>(vehicle);
            var mover = em.GetComponent<GridVehicleMoverComponent>(vehicle);
            var movement = server.System<GridVehicleMoverSystem>();
            var input = em.GetComponent<InputMoverComponent>(driver);
            input.HeldMoveButtons = MoveButtons.Up;
            var max = mover.EffectiveMaxSpeed * factor;
            mover.CurrentSpeed = max + 0.02f;
            movement.Update(1f / 60f);
            Assert.That(mover.CurrentSpeed, Is.EqualTo(max).Within(0.001f));
            Assert.That(engine.EngineOn, Is.EqualTo(factor > 0));
            if (factor == 0)
            {
                var start = new VehicleEngineStartAttemptEvent(driver);
                em.EventBus.RaiseLocalEvent(vehicle, ref start);
                Assert.That(start.Cancelled, Is.True);
                input.HeldMoveButtons = MoveButtons.Down;
                movement.Update(1f / 60f);
                Assert.That(mover.CurrentSpeed, Is.Zero);
            }
            if (!em.HasComponent<HoverVehicleComponent>(vehicle))
                return;

            mover.CurrentSpeed = 0f;
            input.HeldMoveButtons = default;
            movement.Update(1f / 60f);
            Assert.That(server.System<WGLiquidSystem>().Hovers(vehicle), Is.True);
            var hit = new DamageSpecifier();
            hit.DamageDict["Blunt"] = 1;
            server.System<DamageableSystem>().TryChangeDamage(vehicle, hit, ignoreResistances: true);
            Assert.That(engine.EngineOn, Is.False);
            Assert.That(server.System<WGLiquidSystem>().Hovers(vehicle), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HoverKeepsLiftUntilDriverLeaves()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var buckle = server.System<SharedBuckleSystem>();
        EntityUid bike = default, player = default;
        TimeSpan exitDelay = default;
        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            em.EnsureComponent<WGSwimSurfaceComponent>(map.Grid);
            bike = em.SpawnEntity("VehicleSCMHoverbike", map.GridCoords);
            player = Seat(em, buckle, bike, 0);
        });

        // Let the buckle cooldown expire before requesting a driver exit.
        await pair.RunTicksSync(server.Timing.TickRate);
        await server.WaitAssertion(() =>
        {
            StartEngine(em, server.Timing, bike);
            var engine = em.GetComponent<VehicleEngineComponent>(bike);
            exitDelay = engine.ExitDelay;
            Assert.That(buckle.TryUnbuckle(player, player), Is.False);
            Assert.That(engine.Exiting, Is.EqualTo(player));
            Assert.That(server.System<WGLiquidSystem>().Hovers(bike), Is.True);
        });

        await pair.RunTicksSync((int) (server.Timing.TickRate * exitDelay.TotalSeconds) + 2);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<BuckleComponent>(player).Buckled, Is.False);
            Assert.That(em.GetComponent<VehicleEngineComponent>(bike).EngineOn, Is.False);
            Assert.That(server.System<WGLiquidSystem>().Hovers(bike), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("SCMVehicleSport", "Plating", false, false, 1f)]
    [TestCase("SCMVehicleSport", "WGFloorVerdaMarshMud", false, false, 0.9f)]
    [TestCase("SCMVehicleSport", "WGFloorFleshMarshMud", true, false, 0.25f)]
    [TestCase("SCMVehicleSport", "WGFloorVerdaPondMud", true, true, 1f)]
    [TestCase("SCMVehicleTank", "Plating", true, false, 0.25f)]
    [TestCase("VehicleSCMHoverbike", "WGFloorVerdaMarshMud", true, false, 1f)]
    public async Task VehicleSpeedFollowsSurface(string prototype, string floor, bool water, bool bridge, float factor)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            PrepareFloor(entities, map);
            var tile = new Tile(server.ResolveDependency<ITileDefinitionManager>()[floor].TileId);
            server.System<SharedMapSystem>().SetTile(map.Grid, Vector2i.Zero, tile);
            var center = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            if (water)
                entities.SpawnEntity("CEWater", center);
            if (bridge)
                entities.SpawnEntity("Catwalk", center);

            var car = entities.SpawnEntity(prototype, center);
            var driver = Seat(entities, server.System<SharedBuckleSystem>(), car, 0);
            StartEngine(entities, server.Timing, car);
            entities.GetComponent<InputMoverComponent>(driver).HeldMoveButtons = MoveButtons.Up;
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            var expected = mover.MaxSpeed * factor;
            mover.CurrentSpeed = expected + 0.05f;
            server.System<GridVehicleMoverSystem>().Update(1f / 60f);
            Assert.That(mover.CurrentSpeed, Is.EqualTo(expected).Within(0.001f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task VehicleDriftBuildsAndRecoversGradually()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid car = default;
        await server.WaitAssertion(() =>
        {
            PrepareFloor(entities, map);
            car = entities.SpawnEntity("SCMVehicleSport", map.GridCoords);
            var driver = Seat(entities, server.System<SharedBuckleSystem>(), car, 0);
            StartEngine(entities, server.Timing, car);
            var input = entities.GetComponent<InputMoverComponent>(driver);
            var mover = entities.GetComponent<GridVehicleMoverComponent>(car);
            var movement = server.System<GridVehicleMoverSystem>();
            const float dt = 1f / 60f;

            float Slip(float speed, float turnFraction)
            {
                mover.CurrentSpeed = speed;
                mover.DriftDegrees = 0f;
                mover.AngularVelocityDegrees = mover.MaxRotationSpeedDegrees * turnFraction - mover.RotationAccelerationDegrees * dt;
                input.HeldMoveButtons = MoveButtons.Up | MoveButtons.Left;
                movement.Update(dt);
                return mover.DriftDegrees;
            }

            var onset = Slip(mover.DriftMinSpeed + 0.1f, 1f);
            var before = Slip(mover.MaxSpeed, 0.79f);
            var after = Slip(mover.MaxSpeed, 0.81f);
            var full = Slip(mover.MaxSpeed, 1f);
            Assert.That(onset, Is.InRange(0f, full * 0.1f));
            Assert.That(before, Is.Positive);
            Assert.That(after, Is.InRange(before, before + 0.15f));
            Assert.That(full, Is.GreaterThan(after));

            input.HeldMoveButtons = MoveButtons.Up;
            mover.AngularVelocityDegrees = 110f;
            mover.DriftDegrees = 45f;
            movement.Update(dt);
            var courseRate = mover.AngularVelocityDegrees + (45f - mover.DriftDegrees) / dt;
            Assert.That(courseRate, Is.InRange(mover.AngularVelocityDegrees, mover.DriftRecoverDegrees));

            mover.AngularVelocityDegrees = 0f;
            mover.DriftDegrees = 6f;
            movement.Update(dt);
            Assert.That(mover.DriftDegrees, Is.InRange(5f, 5.99f));
        });
        await pair.RunTicksSync(server.Timing.TickRate);
        await server.WaitAssertion(() => Assert.That(entities.GetComponent<GridVehicleMoverComponent>(car).DriftDegrees, Is.Zero));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase("SCMVehicleHumvee", true)]
    [TestCase("SCMVehicleHumveeMedical", false)]
    [TestCase("SCMVehicleHumveeTransport", false)]
    public async Task HumveeFrontWindowsControlPersonalFire(string prototype, bool gunner)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var buckle = server.System<SharedBuckleSystem>();
        var hands = server.System<SharedHandsSystem>();
        var guns = server.System<SharedGunSystem>();
        EntityUid car = default, driver = default, front = default, rear = default, weapon = default;
        await server.WaitAssertion(() =>
        {
            PrepareFloor(entities, map);
            car = entities.SpawnEntity(prototype, map.GridCoords);
            driver = Seat(entities, buckle, car, 0);
            front = Seat(entities, buckle, car, 1);
            rear = Seat(entities, buckle, car, 2);
            Assert.That(entities.GetComponent<VehicleSeatsComponent>(car).Gunner == front, Is.EqualTo(gunner));
            Assert.That(hands.EnumerateHands(front).Count(h => h.HeldEntity == null), Is.EqualTo(2));
            weapon = entities.SpawnEntity("WeaponSubMachineGunWt550", new EntityCoordinates(car, Vector2.Zero));
            Assert.That(hands.TryPickupAnyHand(front, weapon));
        });
        await pair.RunTicksSync(server.Timing.TickRate * 2);
        await server.WaitAssertion(() =>
        {
            var gun = entities.GetComponent<GunComponent>(weapon);
            var target = map.GridCoords.Offset(new Vector2(6f, 0f));

            void Toggle(EntityUid user)
                => entities.EventBus.RaiseLocalEvent(car, new VehicleWindowsActionEvent { Performer = user });

            void Check(EntityUid user, bool allowed, float damage)
            {
                var blast = new GetExplosionResistanceEvent("Default");
                entities.EventBus.RaiseLocalEvent(user, ref blast);
                Assert.That(blast.DamageCoefficient, Is.EqualTo(damage));
                var shot = new ShotAttemptedEvent { User = user, Used = (weapon, gun) };
                entities.EventBus.RaiseLocalEvent(user, ref shot);
                Assert.That(shot.Cancelled, Is.EqualTo(!allowed));
            }

            Toggle(rear);
            Check(front, false, 0f);
            Assert.That(guns.TryGetGun(front, out _, out _), Is.False);
            Toggle(front);
            Check(driver, true, 0.5f);
            Check(front, true, 0.5f);
            Check(rear, false, 0.5f);
            Assert.That(guns.TryGetGun(front, out var selected, out _));
            Assert.That(selected, Is.EqualTo(weapon));
            gun.SelectedMode = SelectiveFire.Burst;
            guns.AttemptShoot(front, weapon, gun, target);
            Assert.That(gun.BurstActivated);
            var next = gun.NextFire;
            Toggle(driver);
            Check(front, false, 0f);
            Assert.That(gun.BurstActivated, Is.False);
            Assert.That(gun.NextFire, Is.EqualTo(next));
            Assert.That(hands.IsHolding(front, weapon));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase("SCMVehicleHumvee", 1)]
    [TestCase("SCMVehicleTank", 1)]
    [TestCase("SCMVehicleSPPVan", 2)]
    public async Task TurretGripsRequireFreeHandsAndReleaseOnDismount(string prototype, int seat)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var hands = server.System<SharedHandsSystem>();
        var guns = server.System<SharedGunSystem>();
        var turrets = server.System<VehicleTurretSystem>();
        var containers = server.System<SharedContainerSystem>();
        var actions = server.System<SharedActionsSystem>();
        EntityUid car = default, user = default;
        int FreeHands() => hands.EnumerateHands(user).Count(hand => hand.HeldEntity == null);

        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            car = em.SpawnEntity(prototype, map.GridCoords);
            user = Seat(em, server.System<SharedBuckleSystem>(), car, seat);
            var turret = em.GetComponent<VehicleTurretComponent>(car);
            var button = actions.GetActions(user).Single(a => a.Comp is InstantActionComponent
                { Event: VehicleTurretControlActionEvent }).Comp;
            var slot = containers.GetContainer(car, turret.TurretSlot);
            if (prototype == "SCMVehicleHumvee")
            {
                Assert.That(button.Enabled, Is.False);
                Assert.That(containers.Insert(em.SpawnEntity("SCMHumveeTurretArmed", map.GridCoords), slot));
            }

            Assert.That(button.Enabled && !button.Toggled);
            Assert.That(FreeHands(), Is.EqualTo(2));
            Assert.That(guns.TryGetGun(user, out _, out _), Is.False);
            var rotation = turret.Rotation;
            turret.AimOffset = new Vector2(6f, 3f);
            turrets.Update(0.1f);
            Assert.That(turret.Rotation, Is.EqualTo(rotation));

            var tool = em.SpawnEntity("Crowbar", map.GridCoords);
            Assert.That(hands.TryPickupAnyHand(user, tool, checkActionBlocker: false));
            em.EventBus.RaiseLocalEvent(car, new VehicleTurretControlActionEvent { Performer = user });
            Assert.That(turret.Manned, Is.False);
            Assert.That(hands.IsHolding(user, tool));
            em.DeleteEntity(tool);

            var take = server.ResolveDependency<ILocalizationManager>().GetString("scm-vehicle-turret-take");
            server.System<SharedVerbSystem>().GetLocalVerbs(car, user, typeof(Verb)).Single(v => v.Text == take).Act();
            Assert.That(button.Toggled && turret.Manned);
            Assert.That(FreeHands(), Is.Zero);
            Assert.That(guns.TryGetGun(user, out _, out _));
            turret.AimOffset = new Vector2(6f, 3f);
            turrets.Update(0.1f);
            Assert.That(turret.Rotation, Is.Not.EqualTo(rotation));
            Assert.That(containers.Remove(slot.ContainedEntities.Single(), slot));
            Assert.That(button.Toggled || button.Enabled || turret.Manned, Is.False);
            Assert.That(turret.AimOffset, Is.Null);
            Assert.That(guns.TryGetGun(user, out _, out _), Is.False);
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() => Assert.That(FreeHands(), Is.EqualTo(2)));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task TurretGunnerSwitchesToDriverInSameTick()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var seats = server.System<VehicleSeatsSystem>();
        var hands = server.System<SharedHandsSystem>();
        var containers = server.System<SharedContainerSystem>();
        EntityUid user = default;
        EntityUid[] oldGrips = [];
        EntityUid[] Held() => hands.EnumerateHands(user).Where(h => h.HeldEntity != null)
            .Select(h => h.HeldEntity!.Value).ToArray();

        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            var car = em.SpawnEntity("SCMVehicleHumvee", map.GridCoords);
            var layout = em.GetComponent<VehicleSeatsComponent>(car);
            var turret = em.GetComponent<VehicleTurretComponent>(car);
            var mount = em.SpawnEntity("SCMHumveeTurretArmed", map.GridCoords);
            Assert.That(containers.Insert(mount, containers.GetContainer(car, turret.TurretSlot)));
            user = Seat(em, server.System<SharedBuckleSystem>(), car, 1);
            TakeTurret(em, car, user);
            oldGrips = Held();
            Assert.That(oldGrips, Has.Length.EqualTo(2));
            Assert.That(seats.SwitchSeat((car, layout), user, 0));
            Assert.That(layout.Driver, Is.EqualTo(user));
            Assert.That(turret.Manned || layout.Gunner != null, Is.False);
            Assert.That(Held(), Has.Length.EqualTo(1));
            Assert.That(oldGrips, Does.Not.Contain(Held().Single()));
            Assert.That(seats.SwitchSeat((car, layout), user, 1));
            Assert.That(Held(), Is.Empty);
            TakeTurret(em, car, user);
            em.DeleteEntity(Held().First());
            Assert.That(turret.Manned, Is.False);
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(oldGrips.Any(id => em.EntityExists(id)), Is.False);
            Assert.That(Held(), Is.Empty);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [Test]
    public async Task ReleasedTurretKeepsHullAngleWhenTurningAndChangingGrid()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var transforms = server.System<SharedTransformSystem>();
        var turrets = server.System<VehicleTurretSystem>();

        await server.WaitAssertion(() =>
        {
            transforms.SetLocalRotation(map.Grid, Angle.FromDegrees(33));
            var car = em.SpawnEntity("SCMVehicleTank", map.GridCoords);
            var user = Seat(em, server.System<SharedBuckleSystem>(), car, 1);
            var turret = em.GetComponent<VehicleTurretComponent>(car);
            var hull = em.GetComponent<TransformComponent>(car);
            void Check(Angle expected) => Assert.That(
                Math.Abs(Angle.ShortestDistance(expected, turrets.GetWorldRotation(car, turret)).Degrees), Is.LessThan(0.01));

            transforms.SetLocalRotation(car, Angle.FromDegrees(25));
            var heading = turrets.GetWorldRotation(car, turret);
            TakeTurret(em, car, user);
            Check(heading);
            turret.Rotation = Angle.FromDegrees(-47);
            var before = turrets.GetWorldRotation(car, turret);
            var local = VehicleTurretSystem.GetLocalRotation(turret, hull);
            em.EventBus.RaiseLocalEvent(car, new VehicleTurretControlActionEvent { Performer = user });
            Assert.That(turret.Tracking, Is.False);
            Check(before);
            transforms.SetLocalRotation(car, Angle.FromDegrees(115));
            Check(before + Angle.FromDegrees(90));
            transforms.SetParent(car, map.MapUid);
            Check(before + Angle.FromDegrees(90));
            Assert.That(VehicleTurretSystem.GetLocalRotation(turret, hull), Is.EqualTo(local));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase(false)]
    [TestCase(true)]
    public async Task MotorcycleChoosesHeadingBeforeMoving(bool cursor)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            var bike = em.SpawnEntity("VehicleSCMMotorcycle", map.GridCoords);
            var driver = Seat(em, server.System<SharedBuckleSystem>(), bike, 0);
            StartEngine(em, server.Timing, bike);
            var movement = server.System<GridVehicleMoverSystem>();
            var input = em.GetComponent<InputMoverComponent>(driver);
            var start = em.GetComponent<VehicleStartHeadingComponent>(driver);
            var xform = em.GetComponent<TransformComponent>(bike);
            var pos = xform.LocalPosition;
            var rot = xform.LocalRotation;
            if (cursor)
            {
                server.System<SharedCombatModeSystem>().SetInCombatMode(driver, true);
                em.GetComponent<VehicleSeatsComponent>(bike).CursorSteering = true;
                var aim = em.EnsureComponent<VehicleCursorInputComponent>(driver);
                aim.Heading = server.System<SharedTransformSystem>().GetWorldRotation(bike) - Angle.FromDegrees(90);
                aim.Expires = server.Timing.CurTime + TimeSpan.FromSeconds(1);
            }
            else
                input.HeldMoveButtons = MoveButtons.Left;

            for (var i = 0; i < (cursor ? 30 : 15); i++)
                movement.Update(1f / 30f);

            Assert.That(xform.LocalPosition, Is.EqualTo(pos));
            Assert.That(xform.LocalRotation, Is.EqualTo(rot));
            if (cursor)
                Assert.That(start.OffsetDegrees, Is.InRange(-91f, -88f));
            else
                Assert.That(start.OffsetDegrees, Is.EqualTo(85f).Within(0.01f));

            var chosen = rot + Angle.FromDegrees(start.OffsetDegrees);
            input.HeldMoveButtons = cursor ? MoveButtons.Down : MoveButtons.Up;
            movement.Update(1f / 60f);
            Assert.That(start.OffsetDegrees, Is.Zero);
            Assert.That(Angle.ShortestDistance(chosen, xform.LocalRotation).Degrees, Is.EqualTo(0).Within(0.01));
            var travelled = Vector2.Dot(xform.LocalPosition - pos, chosen.ToWorldVec());
            Assert.That(travelled * (cursor ? -1 : 1), Is.Positive);

            input.HeldMoveButtons |= MoveButtons.Right;
            movement.Update(1f / 60f);
            var turn = Angle.ShortestDistance(chosen, xform.LocalRotation).Degrees;
            Assert.That(turn * (cursor ? 1 : -1), Is.Positive);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MotorcycleChecksTurnArcAndForgetsChoiceOnDismount()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            PrepareFloor(em, map);
            // Оба конечных положения свободны, но на середине разворота мотоцикл задевает стену.
            em.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 2.5f, 1.5f));
            var bike = em.SpawnEntity("VehicleSCMMotorcycle", new EntityCoordinates(map.Grid, 1.6f, 1.5f));
            var buckle = server.System<SharedBuckleSystem>();
            var driver = Seat(em, buckle, bike, 0);
            StartEngine(em, server.Timing, bike);
            var movement = server.System<GridVehicleMoverSystem>();
            var xform = em.GetComponent<TransformComponent>(bike);
            var pos = xform.LocalPosition;
            var rot = xform.LocalRotation;
            var input = em.GetComponent<InputMoverComponent>(driver);
            input.HeldMoveButtons = MoveButtons.Left;
            for (var i = 0; i < 30; i++)
                movement.Update(1f / 30f);
            input.HeldMoveButtons = MoveButtons.Up;
            movement.Update(1f / 30f);
            Assert.That(xform.LocalRotation, Is.EqualTo(rot));
            Assert.That(xform.LocalPosition, Is.EqualTo(pos));
            Assert.That(em.GetComponent<VehicleStartHeadingComponent>(driver).OffsetDegrees, Is.EqualTo(170f).Within(0.01f));

            buckle.Unbuckle(driver, null);
            Assert.That(em.HasComponent<VehicleStartHeadingComponent>(driver), Is.False);
            var next = Seat(em, buckle, bike, 0);
            StartEngine(em, server.Timing, bike);
            em.GetComponent<InputMoverComponent>(next).HeldMoveButtons = MoveButtons.Up;
            movement.Update(1f / 30f);
            Assert.That(xform.LocalRotation, Is.EqualTo(rot));
            Assert.That(Vector2.Dot(xform.LocalPosition - pos, rot.ToWorldVec()), Is.Positive);
        });

        await pair.CleanReturnAsync();
    }
    // SCM-end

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
