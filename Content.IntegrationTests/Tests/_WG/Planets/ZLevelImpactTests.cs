using System;
using System.Collections.Generic;
using System.Linq; // SCM
using System.Numerics;
using System.Runtime.CompilerServices;
using Content.Server._CE.ZLevels.Core;
using Content.Server._CE.ZLevels.Core.Components;
using Content.Server.Explosion.EntitySystems;
using Content.Server.Parallax; // SCM
using Content.Server._SCM.Planets; // SCM
using Content.Server._WG.PlanetCities; // SCM
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.Planets;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Movement.Systems; // SCM
using Content.Shared.Parallax.Biomes; // SCM
using Content.Shared.Shuttles.Components; // SCM
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics; // SCM
using Robust.Shared.Physics.Systems; // SCM
using Robust.Shared.Prototypes; // SCM
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._WG.Planets;

[TestFixture]
public sealed class ZLevelImpactTests
{
    // SCM-start
    [Test]
    public async Task LayerEventSkipsRemovedEntriesAndKeepsLiveOnes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        await server.WaitAssertion(() =>
        {
            var lower = maps.CreateMap(out _);
            var upper = maps.CreateMap(out var upperId);
            entities.AddComponent<WGPlanetLayerComponent>(upper);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new Dictionary<EntityUid, int> { [lower] = 0, [upper] = 1 }), Is.True);

            var grid = maps.CreateGridEntity(upperId);
            var tile = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            maps.SetTile(grid, grid.Comp, Vector2i.Zero, tile);
            var source = entities.SpawnEntity(null, new EntityCoordinates(grid.Owner, Vector2.Zero));
            entities.AddComponent<Content.Server._Mono.FireControl.FireControllableComponent>(source);
            var coords = new EntityCoordinates(upper, Vector2.Zero);
            var removed = entities.SpawnEntity(null, coords);
            var queued = entities.SpawnEntity(null, coords);
            var live = entities.SpawnEntity(null, coords);
            entities.DeleteEntity(removed);
            entities.QueueDeleteEntity(queued);

            entities.EventBus.RaiseLocalEvent(source, new Content.Shared.Weapons.Ranged.Events.AmmoShotEvent
            {
                FiredProjectiles = [removed, queued, live]
            });
            Assert.That(entities.HasComponent<SCMShipShotComponent>(queued), Is.False);
            Assert.That(entities.HasComponent<SCMShipShotComponent>(live), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RefreshKeepsSubscribedEyeUntilViewerLeavesNetwork()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var levels = server.System<CEZLevelsSystem>();
        var maps = server.System<SharedMapSystem>();
        var session = pair.Player!;
        EntityUid viewer = default, eye = default, outside = default;

        await server.WaitAssertion(() =>
        {
            var bottom = maps.CreateMap(out _);
            var top = maps.CreateMap(out _);
            outside = maps.CreateMap(out _);
            var network = levels.CreateMapNetwork();
            Assert.That(levels.TryAddMapsIntoNetwork(network, new Dictionary<EntityUid, int>
            {
                [top] = 1,
                [bottom] = 0
            }), Is.True);

            viewer = entities.SpawnEntity("MobObserver", new EntityCoordinates(bottom, Vector2.Zero));
            server.PlayerMan.SetAttachedEntity(session, viewer);
            eye = session.ViewSubscriptions.Single(uid =>
                entities.GetComponent<TransformComponent>(uid).MapUid == top);
            levels.WgQueueViewerUpdate(viewer);
        });

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(session.ViewSubscriptions.Contains(eye), Is.True);
            Assert.That(entities.EntityExists(eye), Is.True);
            server.System<SharedTransformSystem>().SetParent(viewer, outside);
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(session.ViewSubscriptions.Contains(eye), Is.False);
            Assert.That(entities.EntityExists(eye), Is.False);
            server.PlayerMan.SetAttachedEntity(session, null);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // SCM-start
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task CityTouchdownStopsOnTheLayersFloorWithoutCrossingThePlane(bool fast, bool edge)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var explosions = server.System<ExplosionSystem>();
        var tileDefs = server.ResolveDependency<ITileDefinitionManager>();

        await server.WaitAssertion(() =>
        {
            // The city's air layer: its floor is the layer map's own grid, as the street is the ground's.
            var under = maps.CreateMap(out _);
            var lower = maps.CreateMap(out _);
            var upper = maps.CreateMap(out var upperId);
            entities.AddComponent<WGPlanetLayerComponent>(lower);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new Dictionary<EntityUid, int> { [under] = 0, [lower] = 1, [upper] = 2 }), Is.True);

            var floor = new Tile(tileDefs[FloorTile].TileId);
            var platform = entities.EnsureComponent<MapGridComponent>(lower);
            entities.EnsureComponent<WGPlanetCityGridComponent>(lower).City = "WGCityVerdansk";
            maps.SetTile(lower, platform, Vector2i.Zero, floor);
            var ship = maps.CreateGridEntity(upperId);
            maps.SetTile(ship, ship.Comp, Vector2i.Zero, floor);
            // A hull with one tile over the floor's edge rests on it like one fully over it.
            for (var x = 1; edge && x < 4; x++)
                maps.SetTile(ship, ship.Comp, new Vector2i(x, 0), floor);

            Assert.That(levels.TryEnterTransit(ship, startProgress: 0.1f), Is.True);
            var faller = entities.GetComponent<CEZGridFallerComponent>(ship);
            faller.Velocity = faller.GridCrashVelocity * (fast ? 1.1f : 0.5f);
            Assert.That(levels.SetTransitAltitude(ship, -0.1f), Is.True);
            Assert.That(entities.GetComponent<TransformComponent>(ship).MapUid, Is.EqualTo(lower),
                "The hull passed through the city floor.");
            Assert.That(maps.GetTileRef(lower, platform, Vector2i.Zero).Tile, Is.EqualTo(floor));
        });

        await pair.CleanReturnAsync();
    }

    // SCM-start
    private const string LandingGroveId = "SCMTestLandingGrove";

    [TestPrototypes]
    private const string LandingGrove = @"
- type: biomeTemplate
  id: SCMTestLandingGrove
  layers:
  - !type:BiomeTileLayer
    tile: FloorPlanetGrass
    threshold: -1
  - !type:BiomeEntityLayer
    allowedTiles: [FloorPlanetGrass]
    entities: [CoyoteFloraTreeMedPine, GoonStone]
    threshold: -1
    noise: { seed: 218, noiseType: OpenSimplex2, frequency: 2 }
";

    [TestCase(false)]
    [TestCase(true)]
    public async Task LandingGroveDoesNotRegrowThroughADeck(bool stashed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var biomes = server.System<BiomeSystem>();
        await server.WaitAssertion(() =>
        {
            var map = maps.CreateMap(out var id);
            var terrain = em.EnsureComponent<MapGridComponent>(map);
            em.EnsureComponent<WGPlanetLayerComponent>(map);
            var biome = em.EnsureComponent<BiomeComponent>(map);
            biomes.SetSeed(map, biome, 73015);
            biomes.SetTemplate(map, biome, server.ResolveDependency<IPrototypeManager>()
                .Index<BiomeTemplatePrototype>(LandingGroveId));
            Entity<BiomeComponent, MapGridComponent> ground = (map, biome, terrain);
            var chunk = Vector2i.Zero;
            if (stashed)
            {
                Assert.That(biomes.WgLoadChunk(ground, chunk));
                Assert.That(biomes.WgStashIfIdle(ground, chunk));
            }

            // A rotated U leaves the middle open. The grid origin is not on either wing.
            var ship = maps.CreateGridEntity(id);
            var deck = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            for (var y = 0; y < 5; y++)
            for (var x = 0; x < 5; x++)
            {
                if (y == 0 || x == 0 || x == 4)
                    maps.SetTile(ship, ship.Comp, new Vector2i(x, y), deck);
            }
            server.System<SharedTransformSystem>().SetCoordinates(ship, em.GetComponent<TransformComponent>(ship),
                new EntityCoordinates(map, 6, 1), rotation: Angle.FromDegrees(90));
            var wing = new Vector2i(2, 5);
            var gap = new Vector2i(2, 3);
            var pinned = new Vector2i(5, 2);
            biomes.WgPinTiles((map, biome), [pinned]);
            biomes.WgLoadChunk(ground, chunk);
            Assert.That(biomes.WgIsStashed(map, chunk), Is.False);
            Assert.That(maps.GetAnchoredEntities(map, terrain, gap).MoveNext(out _), Is.True, "Gap between wings");
            Assert.That(maps.GetAnchoredEntities(map, terrain, wing).MoveNext(out _), Is.False, "Inside the wing");
            Assert.That(biomes.WgIsPinned((map, biome), pinned), Is.True);
            Assert.That(biomes.WgIsPinned((map, biome), wing), Is.False, "Temporary cover should not pin terrain");
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task HullSettingDownOnATreeCrushesItAndDropsTheLogBeside()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
        var lower = EntityUid.Invalid;
        var ship = EntityUid.Invalid;
        var standing = EntityUid.Invalid;

        await server.WaitAssertion(() =>
        {
            lower = maps.CreateMap(out var lowerId);
            var upper = maps.CreateMap(out var upperId);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new Dictionary<EntityUid, int> { [lower] = 0, [upper] = 1 }), Is.True);

            var ground = entities.EnsureComponent<MapGridComponent>(lower);
            var hull = maps.CreateGridEntity(upperId);
            ship = hull;
            for (var x = -4; x < 8; x++)
            for (var y = -4; y < 8; y++)
                maps.SetTile(lower, ground, new Vector2i(x, y), floor);
            for (var x = 0; x < 3; x++)
            for (var y = 0; y < 3; y++)
                maps.SetTile(hull, hull.Comp, new Vector2i(x, y), floor);

            var tree = entities.SpawnEntity("CoyoteFloraTreeMedPine", new EntityCoordinates(lower, new Vector2(1.5f)));
            var rock = entities.SpawnEntity("GoonStone", new EntityCoordinates(lower, 2.5f, 1.5f)); // SCM
            var boulder = entities.SpawnEntity("FloraSmallbould", new EntityCoordinates(lower, 0.5f, 0.5f)); // SCM
            standing = entities.SpawnEntity("CoyoteFloraTreeMedPine", new EntityCoordinates(lower, new Vector2(6.5f, 1.5f)));
            Assert.That(entities.GetComponent<TransformComponent>(tree).Anchored, Is.False, "Trees stand loose.");

            Assert.That(levels.TryEnterTransit(ship, startProgress: 0.1f), Is.True);
            entities.GetComponent<CEZGridFallerComponent>(ship).Velocity = 0.05f;
            Assert.That(levels.SetTransitAltitude(ship, -0.1f), Is.True);
            Assert.That(entities.GetComponent<TransformComponent>(ship).MapUid, Is.EqualTo(lower));

            Assert.That(entities.Deleted(tree) || entities.IsQueuedForDeletion(tree), Is.True, "The tree under the hull stands.");
            Assert.That(entities.Deleted(rock) || entities.IsQueuedForDeletion(rock), Is.True, "The rock under the hull stands."); // SCM
            Assert.That(entities.Deleted(boulder) || entities.IsQueuedForDeletion(boulder), Is.True, "The untagged boulder is on deck."); // SCM
            var logs = 0;
            var query = entities.EntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var meta, out var xform))
            {
                if (meta.EntityPrototype?.ID != "SCMCrushedLog")
                    continue;

                logs++;
                Assert.That(xform.GridUid, Is.EqualTo(lower), "The crushed tree's log landed on the hull's deck.");
            }
            Assert.That(logs, Is.EqualTo(1), "The crushed tree left no log.");
        });

        // A hull flying low over a loose tree leaves it standing where it grew.
        var field = EntityUid.Invalid;
        var flyer = EntityUid.Invalid;
        await server.WaitPost(() =>
        {
            field = maps.CreateMap(out var fieldId);
            var fieldGrid = entities.EnsureComponent<MapGridComponent>(field);
            for (var x = -4; x < 12; x++)
            for (var y = -4; y < 8; y++)
                maps.SetTile(field, fieldGrid, new Vector2i(x, y), floor);
            standing = entities.SpawnEntity("CoyoteFloraTreeMedPine", new EntityCoordinates(field, new Vector2(6.5f, 1.5f)));

            var hull = maps.CreateGridEntity(fieldId);
            for (var x = 0; x < 3; x++)
            for (var y = 0; y < 3; y++)
                maps.SetTile(hull, hull.Comp, new Vector2i(x, y), floor);
            flyer = hull;
            var physics = server.System<SharedPhysicsSystem>();
            var body = entities.GetComponent<Robust.Shared.Physics.Components.PhysicsComponent>(hull);
            physics.SetBodyType(hull, BodyType.Dynamic, body: body);
            physics.SetLinearDamping(hull, body, 0f);
            physics.SetLinearVelocity(hull, new Vector2(3f, 0f), body: body);
        });
        for (var i = 0; i < 120; i++)
        {
            await pair.RunTicksSync(1);
            var over = false;
            await server.WaitPost(() =>
            {
                var x = server.System<SharedTransformSystem>().GetWorldPosition(flyer).X;
                over = x > 4.5f;
            });
            if (over)
                break;
        }

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            var x = server.System<SharedTransformSystem>().GetWorldPosition(flyer).X;
            Assert.That(x, Is.GreaterThan(4f).And.LessThan(6.5f), "The hull never came over the tree.");
            Assert.That(entities.Deleted(standing), Is.False);
            Assert.That(entities.GetComponent<TransformComponent>(standing).ParentUid, Is.EqualTo(field),
                "The hull picked up a tree it passed over.");
        });

        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task HullRammingACityStoreyBetweenLevelsCrashesOnlyWhenFast(bool fast)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var physics = server.System<SharedPhysicsSystem>();
        var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
        var ship = EntityUid.Invalid;
        var speed = fast ? CEZLevelsSystem.SCMRamCrashSpeed * 1.5f : CEZLevelsSystem.SCMRamCrashSpeed * 0.5f;

        await server.WaitPost(() =>
        {
            var lower = maps.CreateMap(out _);
            var upper = maps.CreateMap(out var upperId);
            entities.AddComponent<WGPlanetLayerComponent>(lower);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new Dictionary<EntityUid, int> { [lower] = 0, [upper] = 1 }), Is.True);

            // A building: its wall on the lower level, the next floor over it on the level above.
            var street = entities.EnsureComponent<MapGridComponent>(lower);
            var storeyFloor = entities.EnsureComponent<MapGridComponent>(upper);
            entities.EnsureComponent<WGPlanetCityGridComponent>(upper).City = "WGCityVerdansk";
            for (var x = -2; x < 8; x++)
            for (var y = -3; y < 4; y++)
                maps.SetTile(lower, street, new Vector2i(x, y), floor);
            for (var x = 3; x < 8; x++)
            for (var y = -3; y < 4; y++)
                maps.SetTile(upper, storeyFloor, new Vector2i(x, y), floor);
            for (var y = -2; y < 3; y++)
                entities.SpawnEntity("WallSolid", new EntityCoordinates(lower, new Vector2(3.5f, y + 0.5f)));

            var hull = maps.CreateGridEntity(upperId);
            maps.SetTile(hull, hull.Comp, Vector2i.Zero, floor);
            ship = hull;
            Assert.That(levels.TryEnterTransit(hull, startProgress: 0.2f), Is.True);
            physics.SetLinearVelocity(hull, new Vector2(speed, 0f));
        });

        await pair.RunTicksSync(40);

        await server.WaitAssertion(() =>
        {
            var faller = entities.GetComponent<CEZGridFallerComponent>(ship);
            var velocity = entities.GetComponent<Robust.Shared.Physics.Components.PhysicsComponent>(ship).LinearVelocity;
            Assert.That(velocity.X, Is.LessThanOrEqualTo(0f), "The hull flew into the building between levels.");
            Assert.That(server.System<SharedTransformSystem>().GetWorldPosition(ship).X, Is.LessThan(3f),
                "The hull flew through the building's wall between levels.");
            Assert.That(faller.SCMNextRamCrash > TimeSpan.Zero, Is.EqualTo(fast),
                fast ? "A fast ram bounced off the city instead of crashing." : "A slow ram crashed into the city.");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PilotedHullSetsDownOnACityRoofAndRamsTheFloorAboveFromBelow()
    {
        await using var pair = await PoolManager.GetServerClient();
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var layers = await BuildStandalone(pair);
        try
        {
            EntityUid LayerAt(int depth) => layers.Find(layer => entities.GetComponent<CEZMapComponent>(layer).Depth == depth);
            MapId MapOf(EntityUid layer) => entities.GetComponent<MapComponent>(layer).MapId;
            var roofLevel = EntityUid.Invalid;
            var above = EntityUid.Invalid;
            var below = EntityUid.Invalid;
            await server.WaitPost(() =>
            {
                roofLevel = LayerAt(3);
                above = LayerAt(4);
                below = LayerAt(2);
                // The roof is the layer's own floor, merged into its map the way the city builds it.
                var roof = entities.EnsureComponent<MapGridComponent>(roofLevel);
                entities.EnsureComponent<WGPlanetCityGridComponent>(roofLevel).City = "WGCityVerdansk";
                var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
                var tiles = new List<(Vector2i, Tile)>();
                for (var x = -4; x < 30; x++)
                for (var y = -4; y < 20; y++)
                    tiles.Add((new Vector2i(x, y), floor));
                maps.SetTiles(roofLevel, roof, tiles);
            });

            async Task<EntityUid> PilotedHull(EntityUid layer, ShuttleButtons button)
            {
                var hull = await BuildHull(pair, MapOf(layer));
                await MapInitHull(pair, hull);
                await RemoveOrdinaryThrusters(pair, hull);
                await AddLandingThrusters(pair, hull, 3);
                await Energise(pair, hull);
                await HoldVertical(pair, hull, button);
                return hull;
            }

            var lander = await PilotedHull(above, ShuttleButtons.DescendZ);
            var visited = new List<EntityUid>();
            for (var seconds = 0; seconds < 60; seconds += 2)
            {
                await RunWorldSeconds(pair, 2f);
                await server.WaitPost(() =>
                {
                    if (entities.GetComponent<TransformComponent>(lander).MapUid is { } map && !visited.Contains(map))
                        visited.Add(map);
                });
            }

            await server.WaitAssertion(() =>
            {
                Assert.That(entities.Deleted(lander), Is.False, "The hull came down on the roof and broke up.");
                Assert.That(entities.GetComponent<TransformComponent>(lander).MapUid, Is.EqualTo(roofLevel),
                    $"The hull did not settle on the roof level; maps visited: {string.Join(", ", visited)}.");
                Assert.That(visited, Does.Not.Contain(below), "The hull passed through the roof to the level below.");
            });

            var landedAt = Vector2.Zero;
            await server.WaitPost(() =>
            {
                landedAt = server.System<SharedTransformSystem>().GetWorldPosition(lander);
                server.System<SharedPhysicsSystem>().WakeBody(lander);
            });
            await RunWorldSeconds(pair, 3f);
            await server.WaitAssertion(() =>
            {
                var moved = (server.System<SharedTransformSystem>().GetWorldPosition(lander) - landedAt).Length();
                Assert.That(moved, Is.LessThan(0.5f), "The roof shoved the hull resting on it aside.");
                Assert.That(entities.GetComponent<TransformComponent>(lander).MapUid, Is.EqualTo(roofLevel));
                Assert.That(server.System<Content.Shared._WG.LandingGuide.WGLandingSurveySystem>().TryGetLandingGround(lander, out _),
                    Is.False, "The hull resting on the roof still reads as flying over the ground below.");
            });

            // Driven along the roof into a wall standing on it, the hull stops at the wall and its crew stays aboard.
            var crew = EntityUid.Invalid;
            var wallX = 0f;
            await server.WaitPost(() =>
            {
                var xforms = server.System<SharedTransformSystem>();
                var grid = entities.GetComponent<MapGridComponent>(lander);
                var bounds = xforms.GetWorldMatrix(lander).TransformBox(grid.LocalAABB);
                wallX = MathF.Floor(bounds.Right) + 1.5f;
                for (var y = (int) MathF.Floor(bounds.Bottom); y < (int) MathF.Ceiling(bounds.Top); y++)
                    entities.SpawnEntity("WallSolid", new EntityCoordinates(roofLevel, new Vector2(wallX, y + 0.5f)));
                crew = entities.SpawnEntity("MobHuman", new EntityCoordinates(lander, new Vector2(4.5f, 10.5f)));
            });
            var physics = server.System<SharedPhysicsSystem>();
            for (var tick = 0; tick < 60; tick++)
            {
                await server.WaitPost(() =>
                {
                    var body = entities.GetComponent<Robust.Shared.Physics.Components.PhysicsComponent>(lander);
                    physics.WakeBody(lander, body: body);
                    physics.SetLinearVelocity(lander, new Vector2(4f, 0f), body: body);
                });
                await pair.RunTicksSync(1);
            }

            await server.WaitAssertion(() =>
            {
                var grid = entities.GetComponent<MapGridComponent>(lander);
                var bounds = server.System<SharedTransformSystem>().GetWorldMatrix(lander).TransformBox(grid.LocalAABB);
                Assert.That(bounds.Right, Is.LessThan(wallX), "The hull drove through a wall on the roof.");
                Assert.That(entities.GetComponent<TransformComponent>(lander).MapUid, Is.EqualTo(roofLevel));
                Assert.That(entities.GetComponent<TransformComponent>(crew).ParentUid, Is.EqualTo(lander),
                    "The crew fell off the hull moving on the roof.");
            });

            var climber = await PilotedHull(below, ShuttleButtons.AscendZ);
            var highest = 0f;
            for (var seconds = 0; seconds < 20; seconds += 2)
            {
                await RunWorldSeconds(pair, 2f);
                await server.WaitPost(() =>
                {
                    if (!entities.Deleted(climber))
                        highest = MathF.Max(highest, server.System<CEZLevelsSystem>().GetAbsoluteAltitude(climber));
                });
            }

            await server.WaitAssertion(() => Assert.That(highest, Is.GreaterThan(2.75f).And.LessThan(3f),
                "The climbing hull did not rise under the floor above and hold there."));
            await server.WaitAssertion(() =>
            {
                Assert.That(entities.Deleted(climber), Is.False, "The hull climbing under the floor above blew up.");
                var grid = entities.GetComponent<MapGridComponent>(climber);
                Assert.That(maps.GetAllTiles(climber, grid).Count(), Is.EqualTo(15 * 15), "The hull climbing under the floor above was damaged.");
                var map = entities.GetComponent<TransformComponent>(climber).MapUid;
                Assert.That(map, Is.Not.EqualTo(roofLevel), "The hull climbed through the floor above.");
            });
        }
        finally
        {
            await Teardown(pair, layers);
        }

        await pair.CleanReturnAsync();
    }
    // SCM-end

    [TestCase(false)]
    [TestCase(true)]
    public async Task FastDescentHitsTheFloorOnce(bool continueBelow)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entMan = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var explosions = server.System<ExplosionSystem>();
        var tileDefs = server.ResolveDependency<ITileDefinitionManager>();

        await server.WaitAssertion(() =>
        {
            var middle = maps.CreateMap(out var middleId);
            var top = maps.CreateMap(out var topId);
            var layers = new Dictionary<EntityUid, int> { [middle] = 0, [top] = 1 };
            if (continueBelow)
                layers.Add(maps.CreateMap(), -1);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), layers), Is.True);

            var floor = new Tile(tileDefs[FloorTile].TileId);
            var platform = maps.CreateGridEntity(middleId);
            var ship = maps.CreateGridEntity(topId);
            maps.SetTile(platform, platform.Comp, Vector2i.Zero, floor);
            maps.SetTile(ship, ship.Comp, Vector2i.Zero, floor);
            Assert.That(levels.TryEnterTransit(ship, startProgress: 0.1f), Is.True);

            var faller = entMan.GetComponent<CEZGridFallerComponent>(ship);
            faller.Velocity = faller.GridCrashVelocity;
            Assert.That(levels.SetTransitAltitude(ship, -0.1f), Is.True);
            Assert.That(entMan.HasComponent<CEZTransitMapComponent>(entMan.GetComponent<TransformComponent>(ship).MapUid),
                Is.EqualTo(continueBelow));

            var impactIntensity = 0f;
            foreach (var explosion in QueuedExplosions(explosions))
                impactIntensity += explosion.TotalIntensity;

            // A single impact on these one-tile grids queues 300 intensity per grid.
            Assert.That(impactIntensity, Is.EqualTo(600f));
        });

        await pair.CleanReturnAsync();
    }

    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, true)]
    public async Task RoofCollapseOnlyAffectsEnabledPlanetTerrain(bool enabled, bool city, bool collapses)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        if (enabled)
            await EnableFeature(pair);
        var server = pair.Server;
        var entMan = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var roofs = server.System<SharedRoofSystem>();
        var xform = server.System<SharedTransformSystem>();
        var tileDefs = server.ResolveDependency<ITileDefinitionManager>();
        var roofTile = new Vector2i(1, 0);
        Entity<MapGridComponent, RoofComponent> roofGrid = default;

        await server.WaitAssertion(() =>
        {
            var map = maps.CreateMap(out var mapId);
            entMan.AddComponent<WGPlanetLayerComponent>(map);
            // SCM-start: a city floor is merged into its layer's own grid
            Entity<MapGridComponent> grid = city ? (map, entMan.EnsureComponent<MapGridComponent>(map)) : maps.CreateGridEntity(mapId);
            if (city)
                entMan.AddComponent<WGPlanetCityGridComponent>(map);
            // SCM-end

            var floor = new Tile(tileDefs[FloorTile].TileId);
            maps.SetTiles(grid, grid.Comp, [(Vector2i.Zero, floor), (roofTile, floor)]);
            var wall = entMan.SpawnEntity("WallSolid", new EntityCoordinates(grid, new Vector2(0.5f)));
            Assert.That(entMan.GetComponent<TransformComponent>(wall).Anchored, Is.True); // SCM
            var range = entMan.SpawnEntity("KitchenElectricRangePOI", new EntityCoordinates(grid, new Vector2(1.5f, 0.5f)));
            Assert.That(entMan.GetComponent<TransformComponent>(range).Anchored, Is.True);
            var roof = entMan.EnsureComponent<RoofComponent>(grid);
            roofGrid = (grid.Owner, grid.Comp, roof);
            roofs.SetRoof((grid.Owner, grid.Comp, roof), roofTile, true);
            xform.Unanchor(wall);
            entMan.DeleteEntity(wall);
        });

        await server.WaitRunTicks(2);
        await server.WaitAssertion(() => Assert.That(roofs.IsRooved(roofGrid, roofTile), Is.EqualTo(!collapses)));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SparseTileRemovalWakesOnlyBodiesOverTheRemovedTiles()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entMan = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var tileDefs = server.ResolveDependency<ITileDefinitionManager>();

        await server.WaitAssertion(() =>
        {
            var map = maps.CreateMap(out var mapId);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), new() { [map] = 0 }), Is.True);
            var grid = maps.CreateGridEntity(mapId);
            var floor = new Tile(tileDefs[FloorTile].TileId);
            var removedTile = Vector2i.Zero;
            var keptTile = new Vector2i(1, 0);
            var farTile = new Vector2i(2, 0);
            maps.SetTiles(grid, grid.Comp, [(removedTile, floor), (keptTile, floor), (farTile, floor)]);

            var overHole = entMan.SpawnEntity("Crowbar", new EntityCoordinates(grid, new Vector2(0.5f)));
            var onFloor = entMan.SpawnEntity("Crowbar", new EntityCoordinates(grid, new Vector2(1.5f, 0.5f)));
            var removedBody = entMan.EnsureComponent<CEZPhysicsComponent>(overHole);
            var keptBody = entMan.EnsureComponent<CEZPhysicsComponent>(onFloor);
            levels.SleepBody((overHole, removedBody));
            levels.SleepBody((onFloor, keptBody));

            maps.SetTiles(grid, grid.Comp, [(removedTile, Tile.Empty), (farTile, Tile.Empty)]);
            Assert.That(removedBody.Sleeping, Is.False, "The body over the new hole must start falling.");
            Assert.That(keptBody.Sleeping, Is.True, "The body between the holes still has support.");
        });
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [TestCase(false)]
    [TestCase(true)]
    public async Task LostWallDropsOnlyTheFloorItHeldAlone(bool secondWall)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entMan = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var roofs = server.System<SharedRoofSystem>();
        var tileDefs = server.ResolveDependency<ITileDefinitionManager>();
        Entity<MapGridComponent> lower = default;
        Entity<MapGridComponent> upper = default;
        const int width = 9;

        await server.WaitAssertion(() =>
        {
            var lowerMap = maps.CreateMap(out _); // SCM
            var upperMap = maps.CreateMap(out _); // SCM
            entMan.AddComponent<WGPlanetLayerComponent>(lowerMap);
            entMan.AddComponent<WGPlanetLayerComponent>(upperMap);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), new() { [lowerMap] = 0, [upperMap] = 1 }), Is.True);

            lower = (lowerMap, entMan.EnsureComponent<MapGridComponent>(lowerMap)); // SCM: floors are their layers' grids
            upper = (upperMap, entMan.EnsureComponent<MapGridComponent>(upperMap)); // SCM
            var floor = new Tile(tileDefs[FloorTile].TileId);
            var row = new List<(Vector2i, Tile)>();
            var tiles = new HashSet<Vector2i>();
            for (var x = 0; x < width; x++)
            {
                row.Add((new Vector2i(x, 0), floor));
                tiles.Add(new Vector2i(x, 0));
            }

            foreach (var grid in new[] { lower, upper })
            {
                grid.Comp.CanSplit = false;
                entMan.AddComponent<WGPlanetCityGridComponent>(grid).City = "WGCityVerdansk";
                entMan.EnsureComponent<RoofComponent>(grid);
                maps.SetTiles(grid, grid.Comp, row);
            }

            server.System<SCMCityRoofSystem>().RecalculateCity(new[]
            {
                (0, lower.Owner, tiles, new HashSet<Vector2i>()),
                (1, upper.Owner, tiles, new HashSet<Vector2i>()),
            });

            var wall = entMan.SpawnEntity("WallSolid", new EntityCoordinates(lower, new Vector2(0.5f)));
            if (secondWall)
                entMan.SpawnEntity("WallSolid", new EntityCoordinates(lower, new Vector2(1.5f, 0.5f)));
            server.System<SharedTransformSystem>().Unanchor(wall);
            entMan.DeleteEntity(wall);
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            var roof = entMan.GetComponent<RoofComponent>(lower);
            for (var x = 0; x < width; x++)
            {
                var index = new Vector2i(x, 0);
                var stands = secondWall || x > 3;
                Assert.That(maps.GetTileRef(upper, index).Tile.IsEmpty, Is.EqualTo(!stands), $"upper floor at {x}");
                Assert.That(roofs.IsRooved((lower, lower.Comp, roof), index), Is.EqualTo(stands), $"roof below at {x}");
            }
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Crowbar")]
    [TestCase("WallSolid")]
    public async Task SpawnOverOpenAirStartsFalling(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var tileDefs = server.ResolveDependency<ITileDefinitionManager>();
        EntityUid body = default;
        EntityUid lower = default;

        await server.WaitAssertion(() =>
        {
            lower = maps.CreateMap(out var lowerId);
            var upper = maps.CreateMap();
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), new() { [lower] = 0, [upper] = 1 }), Is.True);
            var grid = maps.CreateGridEntity(lowerId);
            maps.SetTile(grid, grid.Comp, Vector2i.Zero, new Tile(tileDefs[FloorTile].TileId));
            body = server.EntMan.SpawnEntity(prototype, new EntityCoordinates(upper, new Vector2(0.5f)));
        });

        await server.WaitRunTicks(4);
        await server.WaitAssertion(() =>
            Assert.That(server.EntMan.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(lower)));
        await pair.CleanReturnAsync();
    }

    // SCM-end

    // Observe the queued impacts before a tick can apply or merge them with unrelated damage.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_queuedExplosions")]
    private static extern ref HashSet<QueuedExplosion> QueuedExplosions(ExplosionSystem system);
}
