/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server._CE.ZLevels.Core;
using Content.Server._CE.ZLevels.Flight;
using Content.Server.Movement.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Flight.Components;
// SCM-start
using Content.Server._WG.Planets.Jetpack;
using Content.Shared._Goobstation.Clothing.Systems;
using Content.Shared.Clothing;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Inventory;
using Content.Shared.Wires;
// SCM-end
using Content.Shared._WG.Planets;
using Content.Shared._WG.Planets.Jetpack;
using Content.Shared.Actions;
using Content.Shared.Atmos.Components; // SCM
using Content.Shared.CCVar;
using Content.Shared.Gravity; // SCM
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Input;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Robust.Client.GameStates;
using Robust.Client.Input;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ZLevelFlightTests
{
    // SCM-start
    [Test]
    public async Task MagbootsToleratePendingJetpackState()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var entities = client.EntMan;
            var wearer = entities.SpawnEntity(null, MapCoordinates.Nullspace);
            var boots = entities.SpawnEntity(null, MapCoordinates.Nullspace);
            var user = entities.AddComponent<JetpackUserComponent>(wearer);
            var toggled = new MagbootsToggledEvent(boots, true);

            // The component exists before its network fields and the referenced entity are ready.
            entities.EventBus.RaiseLocalEvent(wearer, ref toggled);
            user.Jetpack = entities.SpawnEntity(null, MapCoordinates.Nullspace);
            entities.EventBus.RaiseLocalEvent(wearer, ref toggled);
            entities.DeleteEntity(user.Jetpack);
            entities.EventBus.RaiseLocalEvent(wearer, ref toggled);
            Assert.That(entities.HasComponent<JetpackUserComponent>(wearer), Is.True);

            entities.DeleteEntity(wearer);
            entities.DeleteEntity(boots);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    private static async Task<EntityUid> SetUpFlyer(TestPair pair, string prototype)
    {
        await EnableFeature(pair);
        var server = pair.Server;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        EntityUid ground = default;
        await server.WaitAssertion(() =>
        {
            ground = maps.CreateMap(out _);
            var above = maps.CreateMap(out _);
            server.EntMan.EnsureComponent<WGPlanetLayerComponent>(ground);
            server.EntMan.EnsureComponent<WGPlanetLayerComponent>(above);
            var grid = server.EntMan.EnsureComponent<MapGridComponent>(ground);
            grid.CanSplit = false;
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            maps.SetTile(ground, grid, Robust.Shared.Maths.Vector2i.Zero, floor);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new() { [ground] = 0, [above] = 1 }), Is.True);
        });

        var player = await AttachViewer(pair, ground, new Vector2(0.5f), prototype);
        await pair.RunTicksSync(10);
        return player;
    }

    [TestCase("MobMoth")]
    [TestCase("MobHarpy")]
    public async Task WingsPredictLiftAndRollBackAnUnconfirmedClimb(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var client = pair.Client;
        var player = await SetUpFlyer(pair, prototype);
        var netPlayer = server.EntMan.GetNetEntity(player);
        NetEntity up = default;
        await server.WaitAssertion(() =>
        {
            var controls = server.EntMan.GetComponent<CEControllableFlightComponent>(player);
            up = server.EntMan.GetNetEntity(controls.ZLevelUpActionEntity!.Value);
            Assert.That(server.System<CEZFlightSystem>().TryActivateFlight(player), Is.True);
        });

        // Activation came from the server. No local toggle event ran to set the thrust flag.
        await pair.RunTicksSync(8);
        var initialSpeed = 0f;
        var initialHeight = 0f;
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            Assert.That(client.EntMan.GetComponent<PhysicsComponent>(local).Predict, Is.True);
            var body = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            Assert.That(body.VelocityRaiseEvent, Is.True);
            Assert.That(body.GravityMultiplier, Is.Zero);
            initialSpeed = body.Velocity;
            initialHeight = body.LocalPosition;
            client.EntMan.RaisePredictiveEvent(new RequestPerformActionEvent(up));
            Assert.That(client.EntMan.GetComponent<CEZFlyerComponent>(local).TargetMapHeight, Is.EqualTo(1));
        });

        // Advance the actual client simulation with no new server states.
        await client.WaitRunTicks(4);
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            var body = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            Assert.That(body.Velocity, Is.GreaterThan(initialSpeed));
            Assert.That(body.LocalPosition, Is.GreaterThan(initialHeight));
            client.ResolveDependency<IClientGameStateManager>().ResetPredictedEntities();
            Assert.That(client.EntMan.GetComponent<CEZFlyerComponent>(local).TargetMapHeight, Is.Zero);
            Assert.That(body.VelocityRaiseEvent, Is.True);
        });

        await pair.RunTicksSync(14);
        await server.WaitAssertion(() =>
        {
            Assert.That(server.EntMan.GetComponent<CEZFlyerComponent>(player).TargetMapHeight, Is.EqualTo(1));
            server.System<CEZFlightSystem>().DeactivateFlight(player);
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            Assert.That(client.EntMan.GetComponent<CEZFlyerComponent>(local).Active, Is.False);
            var body = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            Assert.That(body.VelocityRaiseEvent, Is.False);
            Assert.That(body.GravityMultiplier, Is.GreaterThan(0f));
            var transform = client.EntMan.GetComponent<TransformComponent>(local);
            Assert.That(body.CachedMap, Is.EqualTo(transform.MapUid));
            Assert.That(body.CachedGrid, Is.EqualTo(transform.GridUid));
            Assert.That(body.CachedGroundHeight, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public async Task GasJetpackUsesBaseRateInSpaceAndSuspendsOnDeck()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var deck = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
        var space = new EntityCoordinates(map.MapUid, 3.5f, 0.5f);
        await server.WaitPost(() =>
        {
            var gravity = entities.EnsureComponent<GravityComponent>(map.Grid);
            gravity.Enabled = gravity.Inherent = true;
            entities.Dirty(map.Grid, gravity);
        });

        var player = await AttachViewer(pair, map.Grid, deck.Position);
        var pack = EntityUid.Invalid;
        var initial = 0f;
        float Fuel() => entities.GetComponent<GasTankComponent>(pack).Air.TotalMoles;
        await server.WaitAssertion(() =>
        {
            pack = entities.SpawnEntity("JetpackMiniFilled", deck);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(player, pack), Is.True);
            initial = Fuel();
            var jetpack = entities.GetComponent<JetpackComponent>(pack);
            server.System<JetpackSystem>().SetEnabled(pack, jetpack, true, player);
            Assert.That(jetpack.JetpackUser, Is.EqualTo(player));
            Assert.That(entities.HasComponent<JetpackUserComponent>(player), Is.False);
        });

        await pair.RunTicksSync(10);
        // Cross both edges locally without waiting for a server snapshot.
        var netPlayer = entities.GetNetEntity(player);
        var netMap = entities.GetNetEntity(map.MapUid);
        var netGrid = entities.GetNetEntity(map.Grid);
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client;
            var local = client.EntMan.GetEntity(netPlayer);
            var mover = client.System<SharedTransformSystem>();
            var jets = client.System<Content.Client.Movement.Systems.JetpackSystem>();
            var gravity = client.System<SharedGravitySystem>();
            var body = client.EntMan.GetComponent<PhysicsComponent>(local);
            var outside = new EntityCoordinates(client.EntMan.GetEntity(netMap), space.Position);
            mover.SetCoordinates(local, outside);
            jets.Update(0f);
            Assert.That(client.EntMan.HasComponent<JetpackUserComponent>(local), Is.True);
            Assert.That(body.BodyStatus, Is.EqualTo(BodyStatus.InAir));
            Assert.That(gravity.IsWeightless(local), Is.True);

            mover.SetCoordinates(local, new EntityCoordinates(client.EntMan.GetEntity(netGrid), deck.Position));
            jets.Update(0f);
            Assert.That(client.EntMan.HasComponent<JetpackUserComponent>(local), Is.False);
            Assert.That(body.BodyStatus, Is.EqualTo(BodyStatus.OnGround));
            Assert.That(gravity.IsWeightless(local), Is.False);
        });

        var transforms = server.System<SharedTransformSystem>();
        await server.WaitAssertion(() =>
        {
            Assert.That(Fuel(), Is.EqualTo(initial));
            transforms.SetCoordinates(player, space);
            // Simulate a stale climb flag from a previous Z-level map.
            entities.GetComponent<JetpackComponent>(pack).IsZMoving = true;
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.HasComponent<JetpackUserComponent>(player), Is.True);
            Assert.That(initial - Fuel(), Is.EqualTo(0.00085f).Within(0.000001f));
            transforms.SetCoordinates(player, deck);
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.HasComponent<JetpackUserComponent>(player), Is.False);
            Assert.That(entities.GetComponent<JetpackComponent>(pack).JetpackUser, Is.EqualTo(player));
            Assert.That(initial - Fuel(), Is.EqualTo(0.00085f).Within(0.000001f));
        });
        await server.WaitPost(() => transforms.SetCoordinates(player, space));
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.HasComponent<JetpackUserComponent>(player), Is.True);
            Assert.That(initial - Fuel(), Is.EqualTo(0.00085f).Within(0.000001f), "One paid interval across a short landing.");
        });
        await pair.RunTicksSync(pair.SecondsToTicks(0.3f));
        await server.WaitAssertion(() =>
            Assert.That(initial - Fuel(), Is.EqualTo(0.0017f).Within(0.000001f), "Regular consumption must resume."));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task AtmosphericJetpackWakesFromIdleAndBurnsFuelOnlyOnce()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var client = pair.Client;
        var player = await SetUpFlyer(pair, ViewerProto);
        const float speedLimit = 0.2f;
        await server.WaitPost(() => server.CfgMan.SetCVar(CCVars.CEZLevelsPhysicsVelocityLimit, speedLimit));
        var netPlayer = server.EntMan.GetNetEntity(player);
        var fuel = server.System<WGAtmosphericJetpackSystem>();
        EntityUid pack = default;
        NetEntity toggle = default;
        await server.WaitAssertion(() =>
        {
            var coordinates = server.EntMan.GetComponent<TransformComponent>(player).Coordinates;
            // SCM-start: the same ground floor rejects a space pack but permits an atmospheric one.
            var gas = server.EntMan.SpawnEntity("JetpackMiniFilled", coordinates);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(player, gas), Is.True);
            var attempt = new ToggleJetpackEvent { Performer = player };
            server.EntMan.EventBus.RaiseLocalEvent(gas, attempt);
            Assert.That(attempt.Handled, Is.False);
            Assert.That(server.EntMan.GetComponent<JetpackComponent>(gas).JetpackUser, Is.Null);
            // SCM-end
            pack = server.EntMan.SpawnEntity("WGJetpackAtmospheric", coordinates);
            Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(player, pack), Is.True);
            var jetpack = server.EntMan.GetComponent<JetpackComponent>(pack);
            toggle = server.EntMan.GetNetEntity(jetpack.ToggleActionEntity!.Value);
        });

        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            client.EntMan.RaisePredictiveEvent(new RequestPerformActionEvent(toggle));
            Assert.That(client.EntMan.HasComponent<JetpackUserComponent>(local), Is.True);
            Assert.That(client.EntMan.GetComponent<CEZPhysicsComponent>(local).VelocityRaiseEvent, Is.True);
        });

        await pair.RunTicksSync(pair.SecondsToTicks(2.6f));
        float Remaining()
        {
            var tank = server.EntMan.GetComponent<WGAtmosphericJetpackComponent>(pack);
            return fuel.GetFuel((pack, tank)).Float() - tank.Burned;
        }

        var before = 0f;
        await server.WaitAssertion(() =>
        {
            Assert.That(server.EntMan.GetComponent<JetpackUserComponent>(player).Jetpack, Is.EqualTo(pack));
            Assert.That(server.EntMan.GetComponent<CEZPhysicsComponent>(player).Sleeping, Is.True);
            before = Remaining();
            Assert.That(100f - before, Is.InRange(2.3f, 2.8f), "One hover charge per server second.");
        });

        void Press(BoundKeyState state)
        {
            var key = ContentKeyFunctions.ShuttleAscend;
            var id = client.ResolveDependency<IInputManager>().NetworkBindMap.KeyFunctionID(key);
            var local = client.EntMan.GetEntity(netPlayer);
            var message = new ClientFullInputCmdMessage(client.Timing.CurTick, client.Timing.TickFraction, id)
            {
                State = state,
                Coordinates = client.EntMan.GetComponent<TransformComponent>(local).Coordinates,
                Uid = local,
            };
            client.System<Robust.Client.GameObjects.InputSystem>().HandleInputCommand(client.Session!, key, message);
        }

        await client.WaitAssertion(() =>
        {
            Press(BoundKeyState.Down);
            var local = client.EntMan.GetEntity(netPlayer);
            Assert.That(client.EntMan.GetComponent<JetpackUserComponent>(local).AscendHeld, Is.True);
            Assert.That(client.EntMan.GetComponent<CEZPhysicsComponent>(local).Sleeping, Is.False);
        });
        await client.WaitRunTicks(4);
        await client.WaitAssertion(() =>
        {
            var body = client.EntMan.GetComponent<CEZPhysicsComponent>(client.EntMan.GetEntity(netPlayer));
            Assert.That(body.Velocity, Is.Positive);
            Assert.That(body.LocalPosition, Is.Positive);
        });

        await pair.RunTicksSync(pair.SecondsToTicks(1f));
        await server.WaitAssertion(() =>
        {
            var body = server.EntMan.GetComponent<CEZPhysicsComponent>(player);
            Assert.That(body.Velocity, Is.EqualTo(speedLimit).Within(0.001f));
            Assert.That(body.LocalPosition, Is.Positive);
            Assert.That(before - Remaining(), Is.InRange(1.7f, 2.2f), "One thrust charge per server second.");
        });
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            Assert.That(client.EntMan.GetComponent<CEZPhysicsComponent>(local).Velocity, Is.EqualTo(speedLimit).Within(0.001f));
            Press(BoundKeyState.Up);
        });
        await pair.RunTicksSync(8);
        await server.WaitAssertion(() =>
            Assert.That(server.EntMan.GetComponent<JetpackUserComponent>(player).AscendHeld, Is.False));
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public async Task ModsuitAtmosphericJetpackKeepsModuleFuel()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var player = await SetUpFlyer(pair, ViewerProto);
        EntityUid core = default;
        EntityUid module = default;
        void Seal(bool sealedSuit)
        {
            var ev = new ClothingControlSealCompleteEvent(sealedSuit);
            entities.EventBus.RaiseLocalEvent(core, ref ev);
        }

        await server.WaitAssertion(() =>
        {
            var coords = entities.GetComponent<TransformComponent>(player).Coordinates;
            core = entities.SpawnEntity("ClothingModsuitStandartPowerCell", coords);
            module = entities.SpawnEntity("ModsuitModuleJetpackAtmospheric", coords);
            var panel = entities.GetComponent<WiresPanelComponent>(core);
            var wires = server.System<SharedWiresSystem>();
            Assert.That(wires.TogglePanel(core, panel, true), Is.True);
            Assert.That(server.System<ItemSlotsSystem>().TryInsert(core, "mod_jet", module, player), Is.True);
            Assert.That(wires.TogglePanel(core, panel, false), Is.True);
            Assert.That(server.System<InventorySystem>().TryEquip(player, core, "back"), Is.True);
            Seal(true);
            var action = entities.GetComponent<JetpackComponent>(core).ToggleActionEntity!.Value;
            Assert.That(entities.GetComponent<MetaDataComponent>(action).EntityPrototype?.ID,
                Is.EqualTo("WGActionToggleJetpackAtmospheric"));
        });

        await pair.RunTicksSync(10);
        var netCore = entities.GetNetEntity(core);
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client;
            var suit = client.EntMan.GetEntity(netCore);
            var pack = client.EntMan.GetComponent<WGAtmosphericJetpackComponent>(suit);
            Assert.That(client.System<WGAtmosphericJetpackSystem>().GetFuel((suit, pack)).Float(), Is.EqualTo(100f));
            Assert.That(client.EntMan.GetComponent<JetpackComponent>(suit).FlightMaxSpeed, Is.EqualTo(0.5f));
        });

        await server.WaitAssertion(() =>
        {
            var tank = entities.GetComponent<WGAtmosphericJetpackComponent>(module);
            var fuel = server.System<WGAtmosphericJetpackSystem>();
            var burn = server.System<WGAtmosphericJetpackFuelSystem>();
            var jetpacks = server.System<JetpackSystem>();
            jetpacks.SetEnabled(core, entities.GetComponent<JetpackComponent>(core), true, player);
            burn.Update(0.125f);
            Assert.That(tank.Burned, Is.EqualTo(0.125f));
            Seal(false);
            Assert.That(entities.HasComponent<JetpackUserComponent>(player), Is.False);
            Assert.That(entities.HasComponent<JetpackComponent>(core), Is.False);
            Assert.That(entities.HasComponent<WGAtmosphericJetpackComponent>(core), Is.False);
            Seal(true);
            jetpacks.SetEnabled(core, entities.GetComponent<JetpackComponent>(core), true, player);
            burn.Update(0.125f);
            Assert.That(tank.Burned, Is.Zero);
            Assert.That(fuel.GetFuel((module, tank)).Float(), Is.EqualTo(99.75f));
            Seal(false);
        });

        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task SwitchingBetweenWingsAndJetpackKeepsOnlyOnePoweredPack()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var player = await SetUpFlyer(pair, "MobMoth");
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var wings = server.System<CEZFlightSystem>();
            var jetpacks = server.System<JetpackSystem>();
            var body = entities.GetComponent<CEZPhysicsComponent>(player);
            var coords = entities.GetComponent<TransformComponent>(player).Coordinates;
            var first = entities.SpawnEntity("WGJetpackAtmospheric", coords);
            var other = entities.SpawnEntity("WGJetpackAtmospheric", coords);
            var hands = server.System<SharedHandsSystem>();
            Assert.That(hands.TryPickupAnyHand(player, first), Is.True);
            Assert.That(hands.TryPickupAnyHand(player, other), Is.True);
            var pack = entities.GetComponent<JetpackComponent>(first);
            jetpacks.SetEnabled(first, pack, true, player);
            jetpacks.SetEnabled(other, entities.GetComponent<JetpackComponent>(other), true, player);
            Assert.That(entities.HasComponent<ActiveJetpackComponent>(other), Is.False);
            Assert.That(entities.GetComponent<JetpackUserComponent>(player).Jetpack, Is.EqualTo(first));
            Assert.That(wings.TryActivateFlight(player), Is.True);
            jetpacks.SetEnabled(first, pack, false, player);
            Assert.That(body.VelocityRaiseEvent, Is.True);
            Assert.That(body.GravityMultiplier, Is.Zero);

            jetpacks.SetEnabled(first, pack, true, player);
            wings.DeactivateFlight(player);
            Assert.That(body.VelocityRaiseEvent, Is.True);
            jetpacks.SetEnabled(first, pack, false, player);
            Assert.That(body.VelocityRaiseEvent, Is.False);
            Assert.That(body.GravityMultiplier, Is.GreaterThan(0f));
        });
        await pair.CleanReturnAsync();
    }
}
