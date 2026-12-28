/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
// SCM-start
using Content.Client._WG.PlanetMap;
using Content.Server._WG.PlanetMap;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.PlanetMap;
using Robust.Shared.Maths;
// SCM-end
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server.Construction;
using Content.Server.Power.Components; // SCM
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets;
using Content.Server._WG.Planets.Bounds;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.PlanetPois;
using Content.Shared._WG.Planets;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components; // SCM
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._SCM;

// -- POI, перенесённые из Wolfgate: аванпост связи на каждом мире, источник жизни на Карциноме
[TestFixture]
public sealed class WolfgatePoiPortTest
{
    private static readonly ProtoId<WGPlanetPoiTablePrototype> VerdaTable = "WGPoisVerda"; // SCM

    [TestPrototypes]
    private const string Prototypes = @"
- type: wgWreckTheme
  id: SCMTestWreckLootOnly
  lootChance: 1
  loot: !type:EntSelector
    id: Crowbar
";

    private const string OutpostPath = "/Maps/_WG/PlanetComms/comms_outpost.yml";
    private const string FountainPath = "/Maps/_WG/PlanetPois/carcinoma_fountain_of_life.yml";

    private static readonly string[] Tables =
    {
        "WGPoisVerda", "WGPoisMerak", "WGPoisFervidus", "WGPoisThrascias", "WGPoisAerumna", "WGPoisCarcinoma", // SCM
    };

    [Test]
    public async Task VerdaSelectsEverySiteOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var prototypes = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            var table = prototypes.Index(VerdaTable);
            var random = new RobustRandom();
            random.SetSeed(31415);
            // SCM-start
            Assert.That(table.Entries.Count(entry => entry.Dungeon != null), Is.EqualTo(3));
            Assert.That(table.Entries.Select(entry => entry.MapPath), Does.Contain("/Maps/_WG/PlanetPois/planetary_vault.yml"));
            Assert.That(table.Entries.All(entry => entry.MinCount == 1 && entry.MaxCount == 1), Is.True);
            Assert.That(table.MinCount, Is.EqualTo(table.Entries.Count));
            Assert.That(table.MaxCount, Is.EqualTo(table.Entries.Count));
            Assert.That(WGPlanetPoiSystem.SelectEntries(table, random), Is.EquivalentTo(table.Entries));
            // SCM-end
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WreckLootDoesNotRequireFauna()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var pois = server.System<WGPlanetPoiSystem>();
        ProtoId<WGWreckThemePrototype> lootOnly = "SCMTestWreckLootOnly";
        Task? spawn = null;
        await server.WaitPost(() => spawn = pois.SpawnWreckFaunaAsync(map.Grid, server.ProtoMan.Index(lootOnly)));
        await spawn!;

        await server.WaitAssertion(() =>
        {
            var count = 0;
            var query = server.EntMan.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out _, out var meta, out var xform))
            {
                if (meta.EntityPrototype?.ID == "Crowbar" && xform.GridUid == map.Grid.Owner)
                    count++;
            }

            Assert.That(count, Is.EqualTo(1));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EveryWorldHasAnOutpostWithARepairableTransceiver()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var prototypes = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            foreach (var id in Tables)
            {
                var outposts = prototypes.Index<WGPlanetPoiTablePrototype>(id).Entries.Where(entry => entry.MapPath == OutpostPath).ToList();
                Assert.That(outposts, Has.Count.EqualTo(1), $"{id} has no comms outpost entry.");
                Assert.That(outposts[0].MinCount, Is.EqualTo(1), $"{id} doesn't always place its comms outpost.");
            }

            var maps = server.System<SharedMapSystem>();
            maps.CreateMap(out var mapId);
            Assert.That(server.System<MapLoaderSystem>().TryLoadGrid(mapId, new ResPath(OutpostPath), out var grid), Is.True);

            var wrecks = new List<EntityUid>();
            var query = entMan.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var meta, out var xform))
            {
                if (meta.EntityPrototype?.ID == "WGMassTransceiverBroken" && xform.GridUid == grid!.Value.Owner)
                    wrecks.Add(uid);
            }

            Assert.That(wrecks, Has.Count.EqualTo(1), "The outpost should hold one wrecked mass transceiver.");
            Assert.That(server.System<ConstructionSystem>().ChangeNode(wrecks[0], null, "working"), Is.True);
            maps.DeleteMap(mapId);
        });

        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public void BlockedCityEntranceKeepsItsAlternativeAndOtherSites()
    {
        var north = new WGPlanetRoadSocket(new Vector2i(68, 13), WGPlanetPoiDirection.North);
        var west = new WGPlanetRoadSocket(new Vector2i(63, 8), WGPlanetPoiDirection.West);
        var neighbour = new WGPlanetRoadSocket(new Vector2i(63, -13), WGPlanetPoiDirection.West);
        var city = new WGPlanetPoiSite
        {
            City = true,
            Bounds = new Box2i(63, 4, 73, 14),
            Connection = WGPlanetPoiConnection.Through,
            Sockets = new() { north, west },
        };
        // The pad is cut off, but both sites can reach each other outside the barrier.
        var blocked = new HashSet<Vector2i> { north.Position + new Vector2i(0, 1) };
        WGPlanetRoadPlan Plan() => WGPlanetRoadPlanner.Plan(Vector2.Zero, 110, 16, new WGPlanetRoadSite[]
        {
            new(city.Bounds, city.Connection, city.Sockets, true),
            new(new Box2i(63, -18, 73, -8), WGPlanetPoiConnection.Roadside, new[] { neighbour }),
        }, blocked, 5, 1, 42, p => p.X == 45, new WGPlanetRoadShape(1, 0, 0, 0));

        Assert.That(Plan().FailedEntrance, Is.EqualTo(north.Position));
        Assert.That(WGPlanetPoiSystem.TryNextRoadEntrance(city, north.Position), Is.True);
        Assert.That(city.Connection, Is.EqualTo(WGPlanetPoiConnection.Roadside));
        var plan = Plan();
        Assert.That(plan.Success, Is.True, plan.Error);
        Assert.That(plan.RoadTiles, Does.Contain(west.Position));
        Assert.That(plan.RoadTiles, Does.Contain(neighbour.Position));
        Assert.That(plan.RoadTiles, Does.Not.Contain(north.Position));
        Assert.That(WGPlanetRoadPlanner.Components(plan.RoadTiles), Has.Count.EqualTo(1));
        Assert.That(WGPlanetPoiSystem.TryNextRoadEntrance(city, west.Position), Is.True);
        Assert.That(WGPlanetPoiSystem.TryNextRoadEntrance(city, north.Position), Is.False);
        Assert.That(city.Connection, Is.EqualTo(WGPlanetPoiConnection.Isolated));
    }

    [Test]
    public async Task ThroughRoadNeedsRoomForAVehicle()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await PlanetFixture.LayTiles(pair, map.Grid.Owner, Vector2i.Zero, new Vector2i(8, 2));
        await server.WaitAssertion(() =>
        {
            var system = server.System<WGPlanetPoiSystem>();
            server.EntMan.EnsureComponent<WGPlanetPoiComponent>(map.Grid.Owner);
            var entry = new WGPlanetPoiEntry
            {
                MapPath = "test",
                Name = "wg-city-verdansk",
                Connection = WGPlanetPoiConnection.Through,
                Sockets = new()
                {
                    new() { Offset = new Vector2i(0, 1), Direction = WGPlanetPoiDirection.West },
                    new() { Offset = new Vector2i(8, 1), Direction = WGPlanetPoiDirection.East },
                },
            };
            var tiles = new HashSet<Vector2i>();
            for (var x = 0; x < 9; x++)
            for (var y = 0; y < 3; y++)
                tiles.Add(new Vector2i(x, y));

            WGPlanetPoiSite Resolve()
            {
                var site = new WGPlanetPoiSite { City = true, Name = entry.Name, Bounds = new Box2i(0, 0, 9, 3), Connection = entry.Connection };
                system.ResolveSiteRoads(map.Grid.Owner, map.Grid.Comp, entry, site, tiles, new WGPlanetRoadNetwork(),
                    new HashSet<Vector2i>(), Vector2.Zero, 50, 0);
                return site;
            }

            Assert.That(Resolve().Connection, Is.EqualTo(WGPlanetPoiConnection.Through));
            tiles.Remove(new Vector2i(0, 0));
            var eastOnly = Resolve();
            Assert.That(eastOnly.Connection, Is.EqualTo(WGPlanetPoiConnection.Roadside));
            Assert.That(eastOnly.Sockets.Single().Direction, Is.EqualTo(WGPlanetPoiDirection.East));
            tiles.Add(new Vector2i(0, 0));
            tiles.Remove(new Vector2i(4, 0));
            Assert.That(Resolve().Connection, Is.EqualTo(WGPlanetPoiConnection.Roadside));
            tiles.Add(new Vector2i(4, 0));
            server.EntMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid.Owner, 4.5f, 0.5f));
            Assert.That(Resolve().Connection, Is.EqualTo(WGPlanetPoiConnection.Roadside));

            var pine = server.EntMan.SpawnEntity("CoyoteFloraTreeMedPine", new EntityCoordinates(map.Grid.Owner, 3.5f, 1.5f));
            var buggy = server.EntMan.SpawnEntity("SCMVehicleBuggy", new EntityCoordinates(map.Grid.Owner, 6.5f, 1.5f));
            system.CutEntrance(map.Grid, new Box2i(0, 0, 9, 3), new WGFixedCityEntrance
            {
                Start = new Vector2i(0, 1),
                Direction = WGPlanetPoiDirection.East,
                Width = 3,
            }, new HashSet<Vector2i>());
            Assert.That(server.EntMan.EntityExists(pine), Is.False);
            Assert.That(server.EntMan.EntityExists(buggy), Is.True);
            Assert.That(Resolve().Connection, Is.EqualTo(WGPlanetPoiConnection.Through));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public void CityStoreysShareWallsAndIgnoreOpenCanopies()
    {
        var heights = new Dictionary<Vector2i, int>();
        var rooms = new HashSet<Vector2i> { new(-4, 6), new(-2, 6), new(10, 10) };
        var walls = new HashSet<Vector2i> { new(10, 11) };
        for (var x = -5; x <= -1; x++)
        for (var y = 5; y <= 7; y++)
        {
            if (!rooms.Contains(new Vector2i(x, y)))
                walls.Add(new Vector2i(x, y));
        }

        WGPlanetMapGeometry.AddStorey(heights, rooms, walls);
        Assert.That(heights, Has.Count.EqualTo(15));
        Assert.That(heights.Values, Is.All.EqualTo(1));
        Assert.That(heights.ContainsKey(new Vector2i(10, 10)), Is.False);

        WGPlanetMapGeometry.AddStorey(heights, new HashSet<Vector2i> { new(-4, 6) }, walls);
        Assert.That(heights.Count(pair => pair.Value == 2), Is.EqualTo(9));
        Assert.That(heights[new Vector2i(-3, 6)], Is.EqualTo(2));
        Assert.That(heights[new Vector2i(-2, 6)], Is.EqualTo(1));

        heights[new Vector2i(-4, 6)] = 1;
        var blocks = WGPlanetMapGeometry.BuildingBlocks(heights);
        Assert.That(blocks, Has.Count.EqualTo(2), "A stair shaft should not break up the roof.");
        Assert.That(blocks.Single(block => block.Storeys == 2).Bounds, Is.EqualTo(new Box2i(-5, 5, -2, 8)));
        heights.Remove(new Vector2i(-4, 6));
        Assert.That(WGPlanetMapGeometry.BuildingBlocks(heights).Sum(block => block.Bounds.Area), Is.EqualTo(14));
    }

    [Test]
    public void TunnelPortalsStayAtTheRoofEdgesWhenZooming()
    {
        var road = Enumerable.Range(0, 25).Select(x => new Vector2i(x, 2)).ToArray();
        var tunnel = WGPlanetMapGeometry.Lines(road, WGPlanetMapLineKind.Road, p => p.X is >= 4 and < 20, 100)
            .Single(line => line.Kind == WGPlanetMapLineKind.Tunnel);
        var path = tunnel.Points.Select(tile => (Vector2) tile + new Vector2(0.5f)).ToArray();
        foreach (var pixel in new[] { 0.1f, 1f, 3f })
        {
            var mesh = new List<Vector2>();
            WGPlanetMapMesh.TunnelPortals(mesh, path, 11f, pixel);
            Assert.That(mesh, Has.Count.EqualTo(12));
            Assert.That(WGPlanetMapMesh.Bounds(mesh.GetRange(0, 6)).Center, Is.EqualTo(new Vector2(4, 2.5f)));
            Assert.That(WGPlanetMapMesh.Bounds(mesh.GetRange(6, 6)).Center, Is.EqualTo(new Vector2(20, 2.5f)));
        }
    }

    [Test]
    public async Task ScannerReceivesPavedApproachAndCityStreets()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var west = new WGPlanetRoadSocket(new Vector2i(-3, 0), WGPlanetPoiDirection.West);
        var street = new[] { west.Position, new Vector2i(-2, 0), new Vector2i(-2, 1), new Vector2i(-2, 2) };
        // A taller north wing shares its edges with both sides of the courtyard.
        var blocks = new List<WGPlanetMapBuildingBlock>
        {
            new(new(1, -3), new(5, 1), 1),
            new(new(1, -2), new(1, 3), 1),
            new(new(5, -2), new(1, 3), 1),
            new(new(1, 1), new(5, 1), 3),
        };
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var record = entities.EnsureComponent<WGPlanetPoiComponent>(map.Grid.Owner);
            record.Sites.Add(new WGPlanetPoiSite
            {
                City = true,
                Sockets = new() { west },
                StreetBlocks = WGPlanetMapGeometry.StreetBlocks(street),
                Buildings = blocks,
            });
            for (var x = -12; x <= -3; x++)
            {
                if (x <= -7)
                    record.Centreline.Add(new Vector2i(x, 0));
                for (var y = -2; y <= 2; y++)
                    record.RoadTiles.Add(new Vector2i(x, y));
            }
            var scanner = entities.EnsureComponent<WGPlanetMapComponent>(map.MapUid);
            WGPlanetMapSystem.DrawRoads(scanner, record);
            Assert.That(record.Centreline, Does.Not.Contain(west.Position));
        });
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() =>
        {
            var scanner = pair.Client.EntMan.GetComponent<WGPlanetMapComponent>(map.CMapUid);
            Assert.That(scanner.Lines.Single().Points, Does.Contain(west.Position));
            Assert.That(scanner.RoadWidth, Is.EqualTo(5f));
            Assert.That(scanner.Streets.Sum(box => box.Width * box.Height), Is.EqualTo(street.Length));
            Assert.That(street.All(tile => scanner.Streets.Any(box => box.ContainsTile(tile))), Is.True);
            var mesh = new List<Vector2>();
            WGPlanetMapMesh.Streets(mesh, scanner.Streets, 1f);
            Assert.That(mesh, Has.Count.EqualTo(scanner.Streets.Length * 6));
            Assert.That(scanner.Buildings, Is.EquivalentTo(blocks));
            mesh.Clear();
            var fills = WGPlanetMapMesh.Buildings(scanner.Buildings, mesh);
            Assert.That(fills[3], Does.Contain(new Vector2(2, 1)));
            Assert.That(fills[3], Does.Contain(new Vector2(5, 1)));
            Assert.That(mesh, Has.Count.EqualTo(16));
            Assert.That(mesh.Take(8), Is.EqualTo(new Vector2[]
            {
                new(1, -3), new(6, -3), new(2, -2), new(5, -2),
                new(2, 1), new(5, 1), new(1, 2), new(6, 2),
            }));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [TestCase("WGSurfaceCarcinoma", false)] // SCM: Источник жизни отключён в таблице точек интереса
    [TestCase("WGSurfaceVerda", false)] // SCM
    public async Task WorldPlacesTheNewSites(string surfaceId, bool fountain)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var proto = server.ResolveDependency<IPrototypeManager>();

        await PlanetFixture.EnableFeature(pair);
        var layers = new List<EntityUid>();
        var orbit = EntityUid.Invalid; // SCM
        var holds = new List<Task>();
        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(PlanetCVars.Bounds, true);
            server.CfgMan.SetCVar(PlanetCVars.FixedCities, surfaceId == PlanetFixture.SurfaceProto); // SCM
            var surface = proto.Index<WGPlanetSurfacePrototype>(surfaceId);
            var network = server.System<WGPlanetNetworkSystem>().BuildNetwork(surface, Vector2.Zero, surfaceId, null);
            Assert.That(network, Is.Not.Null);
            // SCM-start
            var stack = entMan.GetComponent<WGPlanetNetworkComponent>(network!.Value);
            layers.AddRange(stack.Layers);
            orbit = stack.OrbitMap;
            // SCM-end

            var radius = server.System<WGPlanetBoundsSystem>().RadiusFor(surface);
            var starting = new WGPlanetPreloadStartingEvent(layers[0], Vector2.Zero, radius, holds);
            entMan.EventBus.RaiseEvent(EventSource.Local, ref starting);
        });

        try
        {
            for (var attempt = 0; attempt < 900 && holds.Any(hold => !hold.IsCompleted); attempt++)
                await pair.RunTicksSync(10);

            Assert.That(holds.All(hold => hold.IsCompletedSuccessfully), Is.True, "The sites and roads were not laid.");

            // SCM-start: check the wiring after the outpost has been rotated and merged into Verda.
            EntityUid OutpostMast(string prototype)
            {
                var ground = layers[0];
                var grid = entMan.GetComponent<MapGridComponent>(ground);
                var sites = entMan.GetComponent<WGPlanetPoiComponent>(ground).Sites;
                var tiles = sites.Single(site => site.MapPath == OutpostPath).Tiles;
                var maps = server.System<SharedMapSystem>();
                foreach (var tile in tiles)
                foreach (var uid in maps.GetAnchoredEntities(ground, grid, tile))
                {
                    if (entMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == prototype)
                        return uid;
                }

                throw new AssertionException($"Missing {prototype} on the merged outpost.");
            }
            // SCM-end

            await server.WaitAssertion(() =>
            {
                var record = entMan.GetComponent<WGPlanetPoiComponent>(layers[0]);
                TestContext.Out.WriteLine($"sites: {string.Join(", ", record.Sites.Select(s => s.MapPath ?? s.Name.Id))}");
                Assert.That(record.GenerationError, Is.Null);
                Assert.That(record.Sites.Count(site => site.MapPath == OutpostPath), Is.EqualTo(1));
                Assert.That(record.Sites.Count(site => site.MapPath == FountainPath), Is.EqualTo(fountain ? 1 : 0));
                // SCM-start: selecting a map does not prove it survived placement and merging.
                if (surfaceId == PlanetFixture.SurfaceProto)
                {
                    var city = record.Sites.Single(site => site.City);
                    Assert.That(city.Sockets, Is.Not.Empty);
                    Assert.That(city.StreetBlocks, Is.Not.Empty);
                    foreach (var socket in city.Sockets)
                    {
                        Assert.That(record.RoadTiles, Does.Contain(socket.Position));
                        Assert.That(city.StreetBlocks.Any(box => box.ContainsTile(socket.Position)), Is.True);
                    }
                    foreach (var entry in proto.Index(VerdaTable).Entries)
                    {
                        var matches = record.Sites.Where(site => site.MapPath == entry.MapPath && site.Dungeon == entry.Dungeon).ToList();
                        Assert.That(matches, Has.Count.EqualTo(1), entry.Name.Id);
                        Assert.That(matches[0].TileCount, Is.Positive, entry.Name.Id);
                        Assert.That(entMan.EntityExists(matches[0].Signal), Is.True, entry.Name.Id);
                    }

                    var mast = OutpostMast("WGMassTransceiverBroken");
                    Assert.That(server.System<ConstructionSystem>().ChangeNode(mast, null, "working"), Is.True);
                }
                // SCM-end
            });

            // SCM-start
            if (surfaceId == PlanetFixture.SurfaceProto)
            {
                await pair.RunTicksSync(pair.SecondsToTicks(5));
                await server.WaitAssertion(() =>
                {
                    Assert.That(entMan.GetComponent<ApcPowerReceiverComponent>(OutpostMast("WGMassTransceiver")).Powered, Is.True);
                    var scanner = entMan.GetComponent<WGPlanetMapComponent>(orbit);
                    Assert.That(scanner.Streets, Is.Not.Empty);
                    Assert.That(scanner.Buildings.Any(block => block.Storeys == 1), Is.True);
                    Assert.That(scanner.Buildings.Any(block => block.Storeys > 1), Is.True);
                    var points = scanner.Lines.Sum(line => line.Points.Length) + scanner.Streets.Length * 2
                        + scanner.Buildings.Length * WGPlanetMapSystem.BuildingCost;
                    Assert.That(points, Is.LessThanOrEqualTo(WGPlanetMapSystem.MaxPoints));
                    var roadPoints = scanner.Lines.Where(line => line.Kind != WGPlanetMapLineKind.Trail)
                        .SelectMany(line => line.Points).ToHashSet();
                    var record = entMan.GetComponent<WGPlanetPoiComponent>(layers[0]);
                    var city = record.Sites.Single(site => site.City);
                    Assert.That(scanner.Buildings, Is.EquivalentTo(city.Buildings));
                    Assert.That(scanner.Buildings.All(block => city.Bounds.Contains(block.Bounds)), Is.True);
                    Assert.That(scanner.Buildings.Any(block => city.StreetBlocks.Any(street =>
                        block.Bounds.Left < street.Right && block.Bounds.Right > street.Left &&
                        block.Bounds.Bottom < street.Top && block.Bounds.Top > street.Bottom)), Is.False);
                    foreach (var socket in record.Sites.SelectMany(site => site.Sockets))
                    {
                        Assert.That(roadPoints, Does.Contain(socket.Position));
                        Assert.That(scanner.Streets.Any(box => box.ContainsTile(socket.Position)), Is.True);
                    }
                });
            }
            // SCM-end
        }
        finally
        {
            await PlanetFixture.Teardown(pair, layers);
        }

        await pair.CleanReturnAsync();
    }
}
