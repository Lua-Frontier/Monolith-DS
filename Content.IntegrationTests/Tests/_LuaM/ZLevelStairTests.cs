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

namespace Content.IntegrationTests.Tests._LuaM;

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

            entities.EnsureComponent<WGPlanetCityGridComponent>(upper).City = "WGCityCrocus";
        });
        return (lower, upper);
    }

    private static void MoveDown(TestPair pair, EntityUid player, BoundKeyState state)
    {
        var client = pair.Client;
        var key = EngineKeyFunctions.MoveDown;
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
        Assert.That(mover.HeldMoveButtons.HasFlag(MoveButtons.Down), Is.EqualTo(state == BoundKeyState.Down));
    }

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
