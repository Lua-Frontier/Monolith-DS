/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Server._WG.Planets;
using Content.Server.Doors.Systems;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.CCVar;
using Content.Shared.Doors.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._LuaM;

// Adapted from Wolfgate #1185 and #1100.
[TestFixture]
public sealed class PlanetFlightSafetyTests
{
    [Test]
    public async Task StraightAscentRestoresControl()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var physics = server.System<SharedPhysicsSystem>();
        var xforms = server.System<SharedTransformSystem>();

        await EnableFeature(pair);
        var (layers, planet, sector) = await BuildOwnedStack(pair);
        // Keep the planet's gravity well from swallowing the test map's grid with the planet on it.
        await server.WaitPost(() =>
        {
            var floor = entities.GetComponent<TransformComponent>(planet).ParentUid;
            if (floor == sector)
                return;

            xforms.SetCoordinates(planet, new EntityCoordinates(sector, Vector2.Zero));
            entities.DeleteEntity(floor);
        });

        var ground = layers[0];
        await LayTiles(pair, ground, new Vector2i(-6, -6), new Vector2i(44, 22));
        var hull = await BuildHull(pair, entities.GetComponent<MapComponent>(ground).MapId);
        await AddLandingThrusters(pair, hull, 3);
        var pilot = await HoldVertical(pair, hull, ShuttleButtons.None);
        var body = entities.GetComponent<PhysicsComponent>(hull);
        var controls = entities.GetComponent<PilotComponent>(pilot);
        var console = FindShuttleConsole(entities, hull);

        async Task Reach(EntityUid target, int timeout)
        {
            for (var i = 0; i < timeout; i++)
            {
                await RunWorldSeconds(pair, 1f);
                if (entities.GetComponent<TransformComponent>(hull).MapUid == target)
                    return;
            }

            Assert.Fail($"Hull did not reach map {target} within {timeout}s.");
        }

        // A short slide on touchdown gives the hull real ground friction. Wait for a complete stop.
        await server.WaitPost(() =>
        {
            // HoldVertical provides input only. Subscribe the pilot so unmanned auto-parking
            // does not change the inertial dampener mode during the climb.
            server.System<ShuttleConsoleSystem>().AddPilot(console, pilot, entities.GetComponent<ShuttleConsoleComponent>(console));
            var plating = server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId;
            server.System<SharedMapSystem>().SetTile(hull, entities.GetComponent<MapGridComponent>(hull), Vector2i.Zero, new Tile(plating));
            physics.SetLinearVelocity(hull, new Vector2(3f, 0f), body: body);
        });
        await RunWorldSeconds(pair, 4f);
        var groundDamping = body.LinearDamping;
        Assert.That(body.LinearVelocity, Is.EqualTo(Vector2.Zero));
        Assert.That(body.AngularVelocity, Is.Zero);

        await server.WaitPost(() => controls.HeldButtons = ShuttleButtons.AscendZ);
        await Reach(layers[^1], 120);
        await server.WaitPost(() => controls.HeldButtons = ShuttleButtons.None);
        await RunWorldSeconds(pair, 3f);
        await server.WaitAssertion(() =>
        {
            Assert.That(server.System<WGOrbitEntrySystem>().TryLeaveOrbit(console, out var reason), Is.True, reason);
        });
        await Reach(sector, 20);
        await RunWorldSeconds(pair, 3f);

        Assert.That(entities.GetComponent<ShuttleConsoleComponent>(console).SubscribedPilots, Does.Contain(pilot));
        var modifier = entities.GetComponent<ShuttleComponent>(hull).DampingModifier;
        var expected = MathF.Max(server.CfgMan.GetCVar(CCVars.MinFriction), server.CfgMan.GetCVar(CCVars.AirFriction) * modifier);
        var linear = body.LinearDamping;
        var angular = body.AngularDamping;
        var start = Vector2.Zero;
        await server.WaitPost(() =>
        {
            start = xforms.GetWorldPosition(hull);
            controls.HeldButtons = ShuttleButtons.StrafeUp;
        });
        await RunWorldSeconds(pair, 3f);
        var moved = 0f;
        var facing = Angle.Zero;
        await server.WaitPost(() =>
        {
            moved = Vector2.Distance(start, xforms.GetWorldPosition(hull));
            facing = xforms.GetWorldRotation(hull);
            controls.HeldButtons = ShuttleButtons.RotateLeft;
        });
        await RunWorldSeconds(pair, 2f);
        var turned = 0d;
        await server.WaitPost(() => turned = System.Math.Abs((xforms.GetWorldRotation(hull) - facing).Reduced().Theta));

        TestContext.Out.WriteLine($"Damping on ground {groundDamping}, in space {linear}/{angular}, expected {expected}. Moved {moved} m, turned {turned} rad.");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(groundDamping, Is.GreaterThan(expected), "The landing did not apply ground friction.");
            Assert.That(linear, Is.EqualTo(expected).Within(0.001f));
            Assert.That(angular, Is.EqualTo(expected).Within(0.001f));
            Assert.That(moved, Is.GreaterThan(0.1f));
            Assert.That(turned, Is.GreaterThan(0.01d));
        }

        await Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }

    private sealed class HoverPopupObserverSystem : EntitySystem
    {
        public List<PopupEntityEvent>? Messages;

        public override void Initialize()
        {
            base.Initialize();
            SubscribeNetworkEvent<PopupEntityEvent>(ev => Messages?.Add(ev));
        }
    }

    [Test]
    public async Task HoverWarnsPilotAndExposedDoors()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var levels = server.System<CEZLevelsSystem>();
        var doors = server.System<DoorSystem>();
        var consoles = server.System<ShuttleConsoleSystem>();
        var messages = new List<PopupEntityEvent>();
        var loc = server.ResolveDependency<ILocalizationManager>();
        var helmWarning = loc.GetString("luam-flight-hover-helm");
        var doorWarning = loc.GetString("luam-flight-hover-door");

        await EnableFeature(pair);
        var layers = await BuildStandalone(pair);
        var ground = layers[0];
        await LayTiles(pair, ground, new Vector2i(-6, -6), new Vector2i(22, 22));
        var hull = await BuildHull(pair, entities.GetComponent<MapComponent>(ground).MapId);
        await AddLandingThrusters(pair, hull, 3);
        var pilot = await HoldVertical(pair, hull, ShuttleButtons.None);
        var console = FindShuttleConsole(entities, hull);
        var outer = Children(entities, hull).Single(uid => entities.HasComponent<DockingComponent>(uid)
            && entities.HasComponent<DoorComponent>(uid));
        var ramp = EntityUid.Invalid;

        await server.WaitAssertion(() =>
        {
            Assert.That(levels.LuaMHoversOverGround(hull), Is.False);
            Assert.That(levels.TryEnterTransit((hull, entities.GetComponent<MapGridComponent>(hull)),
                0.2f, preferUpperGap: true), Is.True);
        });
        await RunWorldSeconds(pair, 8f);
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, pilot));
        await pair.RunTicksSync(10);

        // Watch the actual client-bound popups, including their recipients' on-screen anchors.
        await pair.Client.WaitPost(() => pair.Client.System<HoverPopupObserverSystem>().Messages = messages);
        await server.WaitAssertion(() =>
        {
            Assert.That(levels.LuaMHoversOverGround(hull), Is.True);
            EntityUid Spawn(string prototype, int x, int y)
                => entities.SpawnEntity(prototype, new EntityCoordinates(hull, new Vector2(x + 0.5f, y + 0.5f)));

            void Open(EntityUid door)
            {
                doors.SetState(door, DoorState.Closed);
                Assert.That(doors.SetState(door, DoorState.Opening), Is.True);
            }

            var inner = Spawn("Airlock", 5, 5);
            ramp = Spawn("BlastDoor", 0, 5);
            var shutters = Spawn("ShuttersNormal", 0, 9);
            Spawn("ReinforcedWindow", 0, 9);
            Open(inner);
            Open(shutters);

            // Simulate the linked state only for the opening event, without a second physics grid.
            var dock = entities.GetComponent<DockingComponent>(outer);
            dock.DockedWith = Spawn("AirlockShuttle", 0, 11);
            Open(outer);
            dock.DockedWith = null;
            Open(outer);
            Open(ramp);
            consoles.AddPilot(console, pilot, entities.GetComponent<ShuttleConsoleComponent>(console));
            consoles.RemovePilot(pilot);
        });

        await pair.RunTicksSync(10);
        var warnings = messages.Where(ev => ev.Type == PopupType.LargeCaution).ToList();
        Assert.That(warnings.Where(ev => ev.Message == helmWarning).Select(ev => ev.Uid),
            Is.EqualTo(new[] { entities.GetNetEntity(console) }));
        Assert.That(warnings.Where(ev => ev.Message == doorWarning).Select(ev => ev.Uid),
            Is.EquivalentTo(new[] { entities.GetNetEntity(outer), entities.GetNetEntity(ramp) }));

        await Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }
}
