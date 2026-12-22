/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server._CE.ZLevels.Core;
using Content.Server._LuaM.Planets;
using Content.Server._WG.PlanetPois;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._LuaM.Planets;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.Planets;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class ZLevelSupportTests
{
    private static Entity<MapGridComponent> Layer(TestPair pair, bool city)
    {
        var entities = pair.Server.EntMan;
        var map = pair.Server.System<SharedMapSystem>().CreateMap(out _);
        var grid = entities.EnsureComponent<MapGridComponent>(map);
        grid.CanSplit = false;
        entities.EnsureComponent<WGPlanetLayerComponent>(map);
        entities.EnsureComponent<RoofComponent>(map);
        if (city)
            entities.EnsureComponent<WGPlanetCityGridComponent>(map).City = "WGCityCrocus";
        return (map, grid);
    }

    [TestCase("Crowbar")]
    [TestCase(ViewerProto)]
    public async Task CityShadowAcrossAnOpeningDoesNotHoldABody(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var roofs = server.System<SharedRoofSystem>();
        var tile = new Vector2i(-33, 50);
        var position = tile + new Vector2(0.5f);
        EntityUid body = default, ground = default;
        await server.WaitAssertion(() =>
        {
            var bottom = Layer(pair, false);
            var gap = Layer(pair, true);
            var top = Layer(pair, true);
            ground = bottom.Owner;
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new() { [ground] = 0, [gap.Owner] = 1, [top.Owner] = 2 }), Is.True);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            maps.SetTile(bottom, bottom.Comp, tile, floor);
            maps.SetTile(top, top.Comp, tile, floor);
            server.System<LuaMCityRoofSystem>().RecalculateCity(
            [
                (0, ground, [tile], []),
                (1, gap.Owner, [], []),
                (2, top.Owner, [tile], []),
            ]);

            var sites = entities.EnsureComponent<WGPlanetPoiComponent>(ground);
            sites.Sites.Add(new WGPlanetPoiSite { City = true, Bounds = new Box2i(-33, 50, -32, 51) });
            server.System<LuaMCityRoofSystem>().RegisterSiteRoofs(ground, sites);
            var roof = entities.GetComponent<RoofComponent>(ground);
            Assert.That(roofs.IsRooved((ground, bottom.Comp, roof), tile), Is.True);
            body = entities.SpawnEntity(prototype, new EntityCoordinates(gap, position));
            var physics = entities.EnsureComponent<CEZPhysicsComponent>(body);
            levels.WgRecacheGround((body, physics));
            Assert.That(physics.CachedGroundHeight, Is.EqualTo(-1f));

            var stairs = entities.SpawnEntity("MonoCEZLevelLadderRMCFull", new EntityCoordinates(ground, position));
            levels.WgRecacheGround((body, physics));
            Assert.That(physics.CachedStickyGround, Is.True);
            entities.DeleteEntity(stairs);

            maps.SetTile(gap, gap.Comp, tile, floor);
            Assert.That(physics.CachedGroundHeight, Is.Zero);
            levels.SleepBody((body, physics));
            maps.SetTile(gap, gap.Comp, tile, Tile.Empty);
            Assert.That(physics.Sleeping, Is.False);
            Assert.That(physics.CachedGroundHeight, Is.EqualTo(-1f));
            Assert.That(physics.CachedStickyGround, Is.False);
            Assert.That(roofs.IsRooved((ground, bottom.Comp, roof), tile), Is.True);
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(ground));
            var physics = entities.GetComponent<CEZPhysicsComponent>(body);
            Assert.That(physics.CachedMap, Is.EqualTo(ground));
            Assert.That(physics.CachedGroundHeight, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SingleStoreyRoofSurvivesFloorEditsUntilLastSupportIsLost()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var city = server.System<LuaMCityRoofSystem>();
        var roofs = server.System<SharedRoofSystem>();
        var index = new Vector2i(-1, -1);
        EntityUid body = default, ground = default, wall = default, above = default;
        await server.WaitAssertion(() =>
        {
            var lower = Layer(pair, false);
            var upper = Layer(pair, true);
            ground = lower.Owner;
            above = upper.Owner;
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new() { [ground] = 0, [above] = 1 }), Is.True);
            city.RecalculateCity([(0, ground, [], []), (1, above, [], [])]);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            maps.SetTiles(lower, lower.Comp, [(index, floor), (new Vector2i(-3, -1), floor)]);
            wall = entities.SpawnEntity("WallSolid", new EntityCoordinates(ground, new Vector2(-2.5f, -0.5f)));
            var roof = entities.GetComponent<RoofComponent>(ground);
            roofs.SetRoof((ground, lower.Comp, roof), index, true);
            var sites = entities.EnsureComponent<WGPlanetPoiComponent>(ground);
            sites.Sites.Add(new WGPlanetPoiSite { Bounds = new Box2i(-3, -1, 0, 0) });
            city.RegisterSiteRoofs(ground, sites);

            maps.SetTile(upper, upper.Comp, index, floor);
            maps.SetTile(upper, upper.Comp, index, Tile.Empty);
            Assert.That(roofs.IsRooved((ground, lower.Comp, roof), index), Is.True);
            body = entities.SpawnEntity("Crowbar", new EntityCoordinates(above, new Vector2(-0.5f)));
            var physics = entities.EnsureComponent<CEZPhysicsComponent>(body);
            levels.WgRecacheGround((body, physics));
            Assert.That(physics.CachedGroundHeight, Is.Zero);
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(above));
            levels.SleepBody((body, entities.GetComponent<CEZPhysicsComponent>(body)));
            server.System<SharedTransformSystem>().Unanchor(wall);
            entities.DeleteEntity(wall);
        });
        await server.WaitRunTicks(4);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<LuaMPhysicalRoofComponent>(ground).Contains(index), Is.False);
            Assert.That(entities.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(ground));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RemovingWallOrWreckSupportWakesTheBodyAbove(bool wreck)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var center = new Vector2(0.5f);
        EntityUid ground = default, above = default, wall = default, body = default;
        Entity<MapGridComponent> hull = default;
        await server.WaitAssertion(() =>
        {
            var lower = Layer(pair, false);
            var upper = Layer(pair, true);
            ground = lower.Owner;
            above = upper.Owner;
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new() { [ground] = 0, [above] = 1 }), Is.True);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            maps.SetTile(lower, lower.Comp, Vector2i.Zero, floor);
            server.System<LuaMCityRoofSystem>().RecalculateCity(
                [(0, ground, [Vector2i.Zero], []), (1, above, [], [])]);
            if (wreck)
            {
                hull = maps.CreateGridEntity(entities.GetComponent<MapComponent>(ground).MapId);
                hull.Comp.CanSplit = false;
                server.System<SharedPhysicsSystem>().SetBodyType(hull, BodyType.Static);
                maps.SetTiles(hull, hull.Comp, [(Vector2i.Zero, floor), (new Vector2i(1, 0), floor)]);
                entities.EnsureComponent<WGPlanetCityGridComponent>(hull);
                var roof = entities.EnsureComponent<RoofComponent>(hull);
                server.System<SharedRoofSystem>().SetRoof((hull.Owner, hull.Comp, roof), Vector2i.Zero, true);
            }
            else
                wall = entities.SpawnEntity("WallSolid", new EntityCoordinates(ground, center));

            body = entities.SpawnEntity("Crowbar", new EntityCoordinates(above, center));
            var physics = entities.EnsureComponent<CEZPhysicsComponent>(body);
            levels.WgRecacheGround((body, physics));
            Assert.That(physics.CachedGroundHeight, Is.Zero);
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(above));
            levels.SleepBody((body, entities.GetComponent<CEZPhysicsComponent>(body)));
            if (wreck)
                maps.SetTile(hull, Vector2i.Zero, Tile.Empty);
            else
                server.System<SharedTransformSystem>().Unanchor(wall);
        });
        await server.WaitRunTicks(4);
        await server.WaitAssertion(() =>
            Assert.That(entities.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(ground)));
        await pair.CleanReturnAsync();
    }

    [TestCase(0f)]
    [TestCase(0.2f)]
    public async Task PredictedGroundIsRebuiltAfterCorrectionWithoutHorizontalMotion(float predictionLead)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var client = pair.Client;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        EntityUid ground = default, above = default;
        await server.WaitAssertion(() =>
        {
            var lower = Layer(pair, false);
            var upper = Layer(pair, true);
            ground = lower.Owner;
            above = upper.Owner;
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new() { [ground] = 0, [above] = 1 }), Is.True);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            maps.SetTile(lower, lower.Comp, Vector2i.Zero, floor);
            maps.SetTile(upper, upper.Comp, Vector2i.Zero, floor);
            server.System<LuaMCityRoofSystem>().RecalculateCity(
                [(0, ground, [Vector2i.Zero], []), (1, above, [Vector2i.Zero], [])]);
        });

        await client.WaitPost(() => client.CfgMan.SetCVar(Robust.Shared.CVars.NetPredictLagBias, predictionLead));
        var player = await AttachViewer(pair, above, new Vector2(0.5f));
        await pair.RunTicksSync(10);
        var netPlayer = server.EntMan.GetNetEntity(player);
        var netGround = server.EntMan.GetNetEntity(ground);
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            Assert.That(client.EntMan.GetComponent<PhysicsComponent>(local).Predict, Is.True);
            // Simulate an obsolete local cache. The server sends only a Z component delta.
            var physics = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            physics.CachedGroundHeight = -1f;
            physics.CachedStickyGround = true;
        });
        await server.WaitPost(() => levels.SetLaunchCountdown(player, 1f));
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            var physics = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            Assert.That(physics.LaunchCountdown, Is.EqualTo(1f));
            Assert.That(physics.CachedGroundHeight, Is.Zero);
            Assert.That(physics.CachedStickyGround, Is.False);
        });

        await server.WaitPost(() => maps.SetTile(above, server.EntMan.GetComponent<MapGridComponent>(above),
            Vector2i.Zero, Tile.Empty));
        await pair.RunTicksSync(55);
        await server.WaitAssertion(() =>
        {
            var transform = server.EntMan.GetComponent<TransformComponent>(player);
            var physics = server.EntMan.GetComponent<CEZPhysicsComponent>(player);
            Assert.That(transform.MapUid, Is.EqualTo(ground));
            Assert.That(physics.CachedMap, Is.EqualTo(transform.MapUid));
            Assert.That(physics.CachedGrid, Is.EqualTo(transform.GridUid));
            Assert.That(physics.CachedGroundHeight, Is.Zero);
            Assert.That(physics.Velocity, Is.EqualTo(0f).Within(0.001f));
            Assert.That(server.EntMan.GetComponent<PhysicsComponent>(player).BodyStatus, Is.EqualTo(BodyStatus.OnGround));
        });
        await client.WaitAssertion(() =>
        {
            var local = client.EntMan.GetEntity(netPlayer);
            var transform = client.EntMan.GetComponent<TransformComponent>(local);
            var physics = client.EntMan.GetComponent<CEZPhysicsComponent>(local);
            Assert.That(transform.MapUid, Is.EqualTo(client.EntMan.GetEntity(netGround)));
            Assert.That(physics.CachedMap, Is.EqualTo(transform.MapUid));
            Assert.That(physics.CachedGrid, Is.EqualTo(transform.GridUid));
            Assert.That(physics.CachedGroundHeight, Is.Zero);
            Assert.That(physics.CachedStickyGround, Is.False);
            Assert.That(physics.Velocity, Is.EqualTo(0f).Within(0.001f));
            Assert.That(client.EntMan.GetComponent<PhysicsComponent>(local).BodyStatus, Is.EqualTo(BodyStatus.OnGround));
        });
        await pair.CleanReturnAsync();
    }
}
