/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System.Numerics;
using System.Reflection;
using Content.Client.Viewport;
using Content.IntegrationTests.Pair;
using Content.Server._CE.ZLevels.Core;
// SCM-start
using Content.Server._SCM.Salvage;
using Content.Server._WG.Caverns;
using Content.Server.Salvage.Expeditions;
using Content.Shared._SCM.CCVar;
using Content.Shared.Salvage.Expeditions;
// SCM-end
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.Planets;
using Content.Shared.Gravity;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Moq;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;
using SpriteComponent = Robust.Client.GameObjects.SpriteComponent;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ZLevelStairTests
{
    private static async Task<(EntityUid Lower, EntityUid Upper)> CreateOpening(TestPair pair)
    {
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var levels = server.System<CEZLevelsSystem>();
        var maps = server.System<SharedMapSystem>();
        EntityUid lower = default, upper = default;
        await server.WaitAssertion(() =>
        {
            lower = maps.CreateMap(out _);
            upper = maps.CreateMap(out _);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), new() { [lower] = 0, [upper] = 1 }), Is.True);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            foreach (var map in new[] { lower, upper })
            {
                entities.EnsureComponent<WGPlanetLayerComponent>(map);
                var grid = entities.EnsureComponent<MapGridComponent>(map);
                grid.CanSplit = false;
                for (var x = -2; x <= 2; x++)
                for (var y = -2; y <= 2; y++)
                    if (map == lower || x != 0 || y != 0)
                        maps.SetTile(map, grid, new Vector2i(x, y), floor);

                var gravity = entities.EnsureComponent<GravityComponent>(map);
                gravity.Enabled = true;
                gravity.Inherent = true;
                entities.Dirty(map, gravity);
            }

            entities.EnsureComponent<WGPlanetCityGridComponent>(upper).City = "WGCityVerdansk"; // SCM
        });
        return (lower, upper);
    }

    // SCM-start
    private static void MoveDown(TestPair pair, EntityUid player, BoundKeyState state) =>
        Walk(pair, player, state, false);

    private static void Walk(TestPair pair, EntityUid player, BoundKeyState state, bool up)
    {
        var client = pair.Client;
        var key = up ? EngineKeyFunctions.MoveUp : EngineKeyFunctions.MoveDown;
        // SCM-end
        var id = client.ResolveDependency<IInputManager>().NetworkBindMap.KeyFunctionID(key);
        var message = new ClientFullInputCmdMessage(client.Timing.CurTick, client.Timing.TickFraction, id)
        {
            State = state,
            Coordinates = client.EntMan.GetComponent<TransformComponent>(player).Coordinates,
            Uid = player,
        };
        client.System<Robust.Client.GameObjects.InputSystem>().HandleInputCommand(client.Session!, key, message);
        var mover = client.EntMan.GetComponent<InputMoverComponent>(player);
        Assert.That(mover.CanMove, Is.True);
        Assert.That(mover.HeldMoveButtons.HasFlag(up ? MoveButtons.Up : MoveButtons.Down), Is.EqualTo(state == BoundKeyState.Down)); // SCM
    }

    // SCM-start
    [Test]
    public async Task ExpeditionStairsRoundTrip()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var client = pair.Client;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        EntityUid surface = default, basement = default;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            surface = maps.CreateMap(out _);
            basement = maps.CreateMap(out _);
            var network = levels.CreateMapNetwork();
            var expedition = em.AddComponent<SalvageExpeditionComponent>(surface);
            expedition.Basement = basement;
            expedition.Network = network.Owner;
            expedition.MissionParams = new SalvageMissionParams();
            expedition.EndTime = server.Timing.CurTime + TimeSpan.FromMinutes(30);
            em.AddComponent<SalvageExpeditionBasementComponent>(basement).Surface = surface;
            Assert.That(levels.TryAddMapsIntoNetwork(network, new() { [surface] = 0, [basement] = -1 }), Is.True);
            var tile = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            foreach (var map in new[] { surface, basement })
            {
                var grid = em.EnsureComponent<MapGridComponent>(map);
                grid.CanSplit = false;
                var gravity = em.EnsureComponent<GravityComponent>(map);
                gravity.Enabled = gravity.Inherent = true;
                em.Dirty(map, gravity);
                for (var x = -2; x <= 8; x++)
                for (var y = -4; y <= 4; y++)
                    maps.SetTile(map, grid, new Vector2i(x, y), tile);
            }

            Assert.That(server.System<ExpeditionStairsSystem>().Install(surface, basement,
                [Vector2i.Zero, new Vector2i(6, 0)]), Is.True);
            Assert.That(levels.TryMapUp(surface, out _), Is.False);
            Assert.That(levels.TryMapDown(basement, out _), Is.False);
            Assert.That(levels.HasTileAbove(new Vector2i(1, 0), basement), Is.True);
            Assert.That(levels.HasTileAbove(Vector2i.Zero, basement), Is.False);
        });

        var actor = await AttachViewer(pair, surface, new Vector2(0.5f, 0.49f));
        var player = em.GetNetEntity(actor);
        var lower = em.GetNetEntity(basement);
        await pair.RunTicksSync(18);
        await server.WaitAssertion(() =>
        {
            var eyes = server.System<WGCavernEyeSystem>();
            Assert.That(eyes.SeesCavern(actor, surface, new Vector2(100, 100), 1f), Is.False);
            Assert.That(eyes.SeesCavern(actor, surface, new Vector2(0.5f), 1f), Is.True);
        });
        await client.WaitAssertion(() =>
        {
            Assert.That(client.EntMan.GetEntity(lower).IsValid(), Is.True);
            var local = client.EntMan.GetEntity(player);
            Assert.That(client.EntMan.GetComponent<CEZPhysicsComponent>(local).CachedStickyGround, Is.True);
        });

        foreach (var up in new[] { false, true })
        {
            var target = up ? surface : basement;
            var netTarget = em.GetNetEntity(target);
            await client.WaitAssertion(() => Walk(pair, client.EntMan.GetEntity(player), BoundKeyState.Down, up));
            await pair.RunTicksSync(up ? 17 : 10);
            await client.WaitAssertion(() => Walk(pair, client.EntMan.GetEntity(player), BoundKeyState.Up, up));
            await pair.RunTicksSync(6);
            await server.WaitAssertion(() => Assert.That(em.GetComponent<TransformComponent>(actor).MapUid, Is.EqualTo(target)));
            await client.WaitAssertion(() => Assert.That(
                client.EntMan.GetComponent<TransformComponent>(client.EntMan.GetEntity(player)).MapUid,
                Is.EqualTo(client.EntMan.GetEntity(netTarget))));
        }

        await pair.CleanReturnAsync();
    }
    // SCM-end

    private static Vector2 PredictedPosition(TransformComponent transform) =>
        transform.ActivelyLerping && transform.PredictedLerp && transform.LerpParent == transform.ParentUid
            ? transform.NextPosition ?? transform.LocalPosition
            : transform.LocalPosition;

    [TestCase("MonoCEZLevelLadderRMCKutjevoFull", 0.2f)]
    [TestCase("MonoCEZLevelLadderRMCFull", 0f)]
    public async Task StairDescentIsPredictedBeforeServerCorrection(string prototype, float lead)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var client = pair.Client;
        var (lower, upper) = await CreateOpening(pair);
        await server.WaitPost(() => server.EntMan.SpawnEntity(prototype, new EntityCoordinates(lower, new Vector2(0.5f))));
        await client.WaitPost(() => client.CfgMan.SetCVar(Robust.Shared.CVars.NetPredictLagBias, lead));

        // The default stair crosses the floor boundary at Y = 0.474 inside the tile.
        var player = await AttachViewer(pair, upper, new Vector2(0.5f, 0.49f));
        await pair.RunTicksSync(12);
        var netPlayer = server.EntMan.GetNetEntity(player);
        var netLower = server.EntMan.GetNetEntity(lower);
        // The client stops ticking if its state buffer runs dry. Queue frames from before
        // the key press so all four predictions run without a server response to this input.
        await server.WaitRunTicks(4);
        EntityUid local = default;
        await client.WaitAssertion(() =>
        {
            local = client.EntMan.GetEntity(netPlayer);
            Assert.That(client.EntMan.GetComponent<PhysicsComponent>(local).Predict, Is.True);
            Assert.That(client.EntMan.GetComponent<CEZPhysicsComponent>(local).CachedStickyGround, Is.True);
            MoveDown(pair, local, BoundKeyState.Down);
        });

        // No state from the server can move the player into the stair's slowdown fixture yet.
        await client.WaitRunTicks(4);
        await client.WaitAssertion(() =>
        {
            var transform = client.EntMan.GetComponent<TransformComponent>(local);
            var body = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            Assert.That(PredictedPosition(transform).Y, Is.InRange(0f, 0.474f));
            Assert.That(transform.MapUid, Is.EqualTo(client.EntMan.GetEntity(netLower)));
            Assert.That(body.CachedMap, Is.EqualTo(transform.MapUid));
            Assert.That(body.CachedStickyGround, Is.True);
            Assert.That(body.LocalPosition, Is.InRange(0.1f, 1f));
            Assert.That(client.EntMan.GetComponent<PhysicsComponent>(local).BodyStatus, Is.EqualTo(BodyStatus.OnGround));
        });
        await server.WaitAssertion(() =>
            Assert.That(server.EntMan.GetComponent<TransformComponent>(player).MapUid, Is.EqualTo(upper)));

        await pair.RunTicksSync(6);
        await client.WaitAssertion(() => MoveDown(pair, local, BoundKeyState.Up));
        await pair.RunTicksSync(pair.SecondsToTicks(1f));
        Vector2 stopped = default;
        await server.WaitAssertion(() =>
        {
            var transform = server.EntMan.GetComponent<TransformComponent>(player);
            Assert.That(transform.MapUid, Is.EqualTo(lower));
            stopped = transform.LocalPosition;
        });
        await client.WaitAssertion(() =>
        {
            var transform = client.EntMan.GetComponent<TransformComponent>(local);
            Assert.That(transform.MapUid, Is.EqualTo(client.EntMan.GetEntity(netLower)));
            Assert.That(Vector2.Distance(transform.LocalPosition, stopped), Is.LessThan(0.01f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OpenShaftDoesNotPredictTheLanding()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (lower, upper) = await CreateOpening(pair);
        var server = pair.Server;
        var client = pair.Client;
        var player = await AttachViewer(pair, upper, new Vector2(0.5f, 1.01f));
        await pair.RunTicksSync(12);
        var netPlayer = server.EntMan.GetNetEntity(player);
        var netUpper = server.EntMan.GetNetEntity(upper);
        await server.WaitRunTicks(4);
        EntityUid local = default;
        await client.WaitAssertion(() =>
        {
            local = client.EntMan.GetEntity(netPlayer);
            MoveDown(pair, local, BoundKeyState.Down);
        });
        await client.WaitRunTicks(4);
        await client.WaitAssertion(() =>
        {
            var transform = client.EntMan.GetComponent<TransformComponent>(local);
            Assert.That(PredictedPosition(transform).Y, Is.InRange(0f, 0.999f));
            Assert.That(transform.MapUid, Is.EqualTo(client.EntMan.GetEntity(netUpper)));
            var body = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            Assert.That(body.CachedStickyGround, Is.False);
            Assert.That(body.CachedGroundHeight, Is.Negative);
        });
        await server.WaitAssertion(() =>
            Assert.That(server.EntMan.GetComponent<TransformComponent>(player).MapUid, Is.EqualTo(upper)));
        await pair.RunTicksSync(4);
        await client.WaitAssertion(() => MoveDown(pair, local, BoundKeyState.Up));
        await pair.RunTicksSync(pair.SecondsToTicks(1f));
        await server.WaitAssertion(() =>
            Assert.That(server.EntMan.GetComponent<TransformComponent>(player).MapUid, Is.EqualTo(lower)));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FractionalStairHeightKeepsTheScreenEffectEye()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (lower, _) = await CreateOpening(pair);
        var server = pair.Server;
        var client = pair.Client;
        await server.WaitPost(() =>
        {
            server.EntMan.EnsureComponent<CEZGroundLayerComponent>(lower);
            server.EntMan.SpawnEntity("MonoCEZLevelLadderRMCKutjevoFull", new EntityCoordinates(lower, new Vector2(0.5f)));
        });
        var player = await AttachViewer(pair, lower, new Vector2(0.5f, 0.25f));
        await pair.RunTicksSync(10);
        var netPlayer = server.EntMan.GetNetEntity(player);
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            Assert.That(client.EntMan.GetComponent<CEZPhysicsComponent>(local).LocalPosition, Is.InRange(0.1f, 0.9f));

            // Capture the eye at Render(), before the viewport restores the original eye on exit.
            var eye = client.ResolveDependency<IEyeManager>().CurrentEye;
            using var control = new ScalingViewport { Eye = eye };
            var viewport = new Mock<IClydeViewport>();
            viewport.SetupProperty(v => v.Eye);
            viewport.Setup(v => v.Render()).Callback(() => Assert.That(viewport.Object.Eye, Is.SameAs(eye)));
            var render = typeof(ScalingViewport).GetMethod("RenderZLevels", BindingFlags.Instance | BindingFlags.NonPublic)!;
            render.Invoke(control, [Mock.Of<IRenderHandle>(), viewport.Object]);
            viewport.Verify(v => v.Render(), Times.Once);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AdjacentStandingCharacterDrawsAboveStraightAndCornerStairs()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (lower, _) = await CreateOpening(pair);
        var server = pair.Server;
        var client = pair.Client;
        NetEntity straight = default, corner = default;
        await server.WaitPost(() =>
        {
            var entities = server.EntMan;
            straight = entities.GetNetEntity(entities.SpawnEntity("MonoCEZLevelLadderRMCKutjevoFull",
                new EntityCoordinates(lower, new Vector2(0.5f))));
            corner = entities.GetNetEntity(entities.SpawnEntity("MonoCEZLevelLadderRMCKutjevoCorner",
                new EntityCoordinates(lower, new Vector2(-1.5f, 0.5f))));
        });
        var player = await AttachViewer(pair, lower, new Vector2(-0.5f, 0.5f));
        await pair.RunTicksSync(10);
        var netPlayer = server.EntMan.GetNetEntity(player);
        await client.WaitAssertion(() =>
        {
            int Depth(NetEntity net) => client.EntMan.GetComponent<SpriteComponent>(client.EntMan.GetEntity(net)).DrawDepth;
            Assert.That(Depth(straight), Is.LessThan(Depth(netPlayer)));
            Assert.That(Depth(corner), Is.LessThan(Depth(netPlayer)));
        });
        await pair.CleanReturnAsync();
    }
}
