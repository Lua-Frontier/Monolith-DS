/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Collections.Generic; // SCM
using System.Linq;
using System.Numerics;
using Content.Server._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem;
using Content.Server._WG.Liquids;
// SCM-start
using Content.Server._WG.PlanetMap;
using Content.Server._WG.Planets.Bounds;
using Content.Server.Construction;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Paper;
using Content.Shared.Shuttles.Components;
// SCM-end
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets;
using Content.Server.Parallax;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Content.Shared._SCM.CCVar;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.LandingGuide; // SCM
using Content.Shared._WG.Liquids;
using Content.Shared._WG.Planets;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class NerisGenerationTest
{
    private static readonly ProtoId<WGPlanetSurfacePrototype> Surface = "WGSurfaceNeris";

    // SCM-start
    [TestCase(false)]
    [TestCase(true)]
    public async Task RequiredSitesYieldAndDiscardInterruptedNetwork(bool replaceSeabed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var networks = server.System<WGPlanetNetworkSystem>();
        var preload = server.System<WGPlanetPreloadSystem>();
        var logLevel = preload.Log.Level;
        var network = EntityUid.Invalid;
        WGPlanetNetworkComponent stack = default!;
        WGOceanLayerComponent sea = default!;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.PlanetNeris, true);
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            server.CfgMan.SetCVar(PlanetCVars.Bounds, true);
            server.CfgMan.SetCVar(PlanetCVars.Preload, true);
            server.CfgMan.SetCVar(PlanetCVars.PreloadBudget, 250f);
            server.CfgMan.SetCVar(PlanetCVars.PreloadBudgetLobby, 250f);
            network = networks.BuildNetwork(server.ProtoMan.Index(Surface), Vector2.Zero, "Neris", null)!.Value;
            stack = em.GetComponent<WGPlanetNetworkComponent>(network);
            sea = em.GetComponent<WGOceanLayerComponent>(stack.GroundMap);
        });

        var count = 0;
        var interruptAt = replaceSeabed ? 3 : 5;
        for (var tick = 0; tick < 320 && count < interruptAt; tick++)
        {
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                Assert.That(sea.Sites.Count - count, Is.InRange(0, 1));
                count = sea.Sites.Count;
                Assert.That(stack.GenerationState, Is.EqualTo(WGPlanetGenerationState.Forming));
                Assert.That(sea.LandingPlaced, Is.False);
                Assert.That(em.HasComponent<WGPlanetPoiComponent>(stack.GroundMap), Is.False);
            });
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(count, Is.EqualTo(interruptAt));
            if (replaceSeabed)
            {
                // This malformed link should fail the preload before it can load a hull onto the orbit.
                preload.Log.Level = Robust.Shared.Log.LogLevel.Fatal;
                sea.Other = stack.OrbitMap;
            }
            else
                networks.DeleteNetwork(network);
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            preload.Log.Level = logLevel;
            Assert.That(sea.Sites, Has.Count.EqualTo(interruptAt));
            Assert.That(sea.LandingPlaced, Is.False);
            Assert.That(preload.IsPreloading(stack.GroundMap), Is.False);
            Assert.That(em.EntityExists(network), Is.False);
            foreach (var uid in stack.Layers.Concat(stack.LowerLayers).Concat(sea.Sites.Values))
                Assert.That(em.EntityExists(uid), Is.False, $"Orphaned entity {uid}");
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task StreamedOceanHasCompleteSites(bool bounds, bool preload)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.PlanetNeris, true);
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            server.CfgMan.SetCVar(PlanetCVars.Bounds, bounds);
            server.CfgMan.SetCVar(PlanetCVars.Preload, preload);
            var surface = server.ProtoMan.Index(Surface);
            var network = server.System<WGPlanetNetworkSystem>().BuildNetwork(surface, Vector2.Zero, "Neris", null);
            Assert.That(network, Is.Not.Null);
            var stack = entities.GetComponent<WGPlanetNetworkComponent>(network!.Value);
            Assert.That(stack.GenerationState, Is.EqualTo(WGPlanetGenerationState.Ready));
            var sea = entities.GetComponent<WGOceanLayerComponent>(stack.GroundMap);
            Assert.That(sea.Sites.Keys, Is.EquivalentTo(new[] { "relay", "pontoon", "shelter", "habitat", "wreck" }));
            Assert.That(sea.LandingPlaced, Is.True);
            var snapshot = sea.Sites.ToArray();
            Assert.That(server.System<WGOceanSystem>().PlaceSites(stack.GroundMap, stack.Centre, surface.Radius));
            Assert.That(sea.Sites, Is.EquivalentTo(snapshot));
            Assert.That(entities.GetComponent<WGPlanetPoiComponent>(stack.GroundMap).Sites, Has.Count.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task FromSectorToSeabed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var body = EntityUid.Invalid;
        var network = EntityUid.Invalid;
        var firstPontoon = EntityUid.Invalid; // SCM
        var centre = Vector2.Zero;
        var maps = server.System<SharedMapSystem>();
        var biomes = server.System<BiomeSystem>();
        var turf = server.System<TurfSystem>();
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.PlanetNeris, true);
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            server.CfgMan.SetCVar(PlanetCVars.Bounds, true);
            server.CfgMan.SetCVar(PlanetCVars.Preload, true);
            server.CfgMan.SetCVar(PlanetCVars.PreloadBudget, 250f);
            server.CfgMan.SetCVar(PlanetCVars.PreloadBudgetLobby, 250f);
            var layout = server.System<WGPlanetRegistrySystem>().SectorLayout("SystemKyphrus");
            var surface = server.ProtoMan.Index(Surface);
            var entry = server.ProtoMan.Index<StarSystemPrototype>(layout).Planets.Single(p => p.Planet == surface.PlanetType);
            centre = new Vector2(System.MathF.Cos(entry.Angle), System.MathF.Sin(entry.Angle)) * entry.Distance;
            var networks = server.System<WGPlanetNetworkSystem>();
            Assert.That(networks.Prebuild(surface, centre, "Neris"), Is.True);
            var prebuilt = networks.PrebuiltGrounds().Single();
            var system = entities.EnsureComponent<StarSystemMapComponent>(map.MapUid);
            server.System<StarSystemMapSystem>().SetSystem((map.MapUid, system), "SystemKyphrus");
            var sector = server.System<WGPlanetRegistrySystem>().GetPlanets().Single();
            body = sector.Owner;
            Assert.That(sector.Comp.Surface, Is.EqualTo(Surface));
            Assert.That(sector.Comp.OrbitMap, Is.Null);
            network = entities.GetEntity(sector.Comp.Network!.Value);
            Assert.That(entities.GetComponent<WGPlanetNetworkComponent>(network).GroundMap, Is.EqualTo(prebuilt));
            Assert.That(networks.PrebuiltGrounds(), Is.Empty);

            // SCM-start: retry a missing shelter without issuing signals or replacing the other four grids.
            var sea = entities.GetComponent<WGOceanLayerComponent>(prebuilt);
            var offsets = sea.IslandOffsets;
            sea.IslandOffsets = offsets.Where(offset => offset.X >= 0f).ToArray();
            Assert.That(server.System<WGOceanSystem>().PlaceSites(prebuilt, centre, surface.Radius), Is.False);
            sea.IslandOffsets = offsets;
            Assert.That(sea.Sites.ContainsKey("shelter"), Is.False);
            firstPontoon = sea.Sites["pontoon"];
            Assert.That(entities.HasComponent<WGPlanetPoiComponent>(prebuilt), Is.False);
            // SCM-end
        });

        var loose = EntityUid.Invalid;
        var buoyant = EntityUid.Invalid;
        var pending = true;
        for (var i = 0; i < 80 && pending; i++)
        {
            await server.WaitRunTicks(4);
            await server.WaitPost(() => pending = entities.GetComponent<WGPlanetNetworkComponent>(network)
                .GenerationState == WGPlanetGenerationState.Forming);
        }

        await server.WaitAssertion(() =>
        {
            var stack = entities.GetComponent<WGPlanetNetworkComponent>(network);
            Assert.That(stack.GenerationState, Is.EqualTo(WGPlanetGenerationState.Ready));
            Assert.That(entities.GetComponent<WGSectorPlanetComponent>(body).OrbitMap, Is.Not.Null);
            Assert.That(stack.Layers, Has.Count.EqualTo(5));
            var ocean = entities.GetComponent<WGOceanLayerComponent>(stack.GroundMap);
            Assert.That(stack.LowerLayers.Single(), Is.EqualTo(ocean.Other));
            Assert.That(entities.HasComponent<WGSwimBelowComponent>(ocean.Other));
            Assert.That(ocean.Sites.Keys, Is.EquivalentTo(new[] { "relay", "pontoon", "shelter", "habitat", "wreck" }));
            var relay = entities.GetComponent<WGPlanetPoiComponent>(stack.GroundMap).Sites.Single();
            Assert.That(entities.HasComponent<WGPoiSignalComponent>(relay.Signal));
            Assert.That(ocean.Sites["pontoon"], Is.EqualTo(firstPontoon)); // SCM
            var radar = entities.GetComponent<WGOrbitLayerComponent>(stack.OrbitMap);
            var ground = entities.GetComponent<MapGridComponent>(stack.GroundMap);
            var bed = entities.GetComponent<BiomeComponent>(ocean.Other);
            VerifyLanding(stack.GroundMap, ground, ocean); // SCM
            var transform = server.System<SharedTransformSystem>();
            foreach (var (site, hull) in ocean.Sites)
            {
                var under = site is "wreck" or "habitat";
                // SCM-start
                Assert.That(entities.HasComponent<WGSurfaceSiteComponent>(hull), Is.EqualTo(!under));
                Assert.That((entities.GetComponent<IFFComponent>(hull).Flags & IFFFlags.Hide) != 0, Is.True);
                if (site == "shelter")
                {
                    Assert.That(entities.HasComponent<ImplicitRoofComponent>(hull), Is.False);
                    var roof = entities.GetComponent<RoofComponent>(hull);
                    var floors = entities.GetComponent<MapGridComponent>(hull);
                    Assert.That(server.System<SharedRoofSystem>().IsRooved((hull, floors, roof), new Vector2i(0, -2)), Is.False);
                }
                if (under)
                {
                    var at = transform.GetWorldPosition(hull);
                    var distance = Vector2.Distance(at, transform.GetWorldPosition(firstPontoon));
                    Assert.That(distance, site == "wreck" ? Is.InRange(80f, 140f) : Is.InRange(40f, 60f));
                    Assert.That(maps.TryGetTile(ground, at.Floored(), out var tile));
                    Assert.That(turf.GetContentTileDefinition(tile).WGLiquidDepth, Is.EqualTo(site == "wreck" ? 8f : 3f));
                }
                // SCM-end
                Assert.That(entities.GetComponent<TransformComponent>(hull).MapUid, Is.EqualTo(under ? ocean.Other : stack.GroundMap));
                CheckColumn(transform.GetWorldPosition(hull).Floored(), under || site == "pontoon");
            }

            CheckColumn(centre.Floored(), false);

            // The chosen harbour has a clear 27 by 13 footprint. Drop cargo off the pontoon.
            var water = transform.GetWorldPosition(ocean.Sites["pontoon"]).Floored() + new Vector2i(0, 5);
            CheckColumn(water, true);

            // SCM-start: read the actual island, its southern shallows, deep water and an occupied berth.
            var survey = server.System<WGLandingSurveySystem>();
            var shallows = centre.Floored() - new Vector2i(0, (int) ocean.LandingRadius + 10);
            var berth = transform.GetWorldPosition(ocean.Sites["pontoon"]).Floored();
            Assert.That(survey.Classify((stack.GroundMap, ground), centre.Floored()), Is.EqualTo(WGLandingTile.Clear));
            Assert.That(survey.Classify((stack.GroundMap, ground), shallows), Is.EqualTo(WGLandingTile.Shallows));
            Assert.That(survey.Classify((stack.GroundMap, ground), water), Is.EqualTo(WGLandingTile.DeepWater));
            Assert.That(survey.Classify((stack.GroundMap, ground), berth), Is.EqualTo(WGLandingTile.Grid));
            // SCM-end

            var position = maps.GridTileToLocal(stack.GroundMap, ground, water);
            loose = entities.SpawnAttachedTo("Bucket", position);
            buoyant = entities.SpawnAttachedTo("WGLifeJacket", position);

            // SCM-start
            var mast = EntityUid.Invalid;
            var logs = 0;
            var fishing = 0;
            var coastalFishing = 0;
            var palms = 0;
            var markers = 0;
            var items = entities.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (items.MoveNext(out var item, out var metadata, out var xf))
            {
                if (xf.GridUid == ocean.Sites["relay"] && metadata.EntityPrototype?.ID == "WGMassTransceiverBroken")
                    mast = item;
                if (xf.GridUid == firstPontoon && entities.HasComponent<PaperComponent>(item))
                    logs++;
                if (xf.MapUid == stack.GroundMap && metadata.EntityPrototype?.ID == "FishingSpotWater")
                    fishing++;
                if (xf.MapUid == stack.GroundMap && metadata.EntityPrototype?.ID == "SCMNerisCoastalFishing")
                    coastalFishing++;
                if (xf.GridUid != stack.GroundMap)
                    continue;
                if (metadata.EntityPrototype?.ID == "SCMNerisMarker")
                    markers++;
                if (metadata.EntityPrototype?.ID is "ChompTreeDesertPlanetMpalmtree" or "ChompTreeDesertPlanetMpalmtreeb1"
                    or "ChompTreeDesertPlanetPalmtree1" or "ChompTreeDesertPlanetSpalmtree")
                {
                    var offset = xf.LocalPosition - centre;
                    Assert.That(offset.Length(), Is.GreaterThan(ocean.LandingRadius));
                    Assert.That(offset.X > 0 && Math.Abs(offset.Y) < 3, Is.False, "Path to the pier");
                    Assert.That(offset.Y > 0 && Math.Abs(offset.X) < 3, Is.False, "Path to the relay");
                    palms++;
                }
            }
            Assert.That(palms, Is.Positive);
            Assert.That(markers, Is.EqualTo(12), "Only the pier and the beacon have deck lights");
            Assert.That(logs, Is.EqualTo(1));
            Assert.That(fishing, Is.EqualTo(2));
            Assert.That(coastalFishing, Is.EqualTo(4));
            Assert.That(mast.IsValid());
            Assert.That(server.System<ConstructionSystem>().ChangeNode(mast, null, "working"));
            // SCM-end

            void CheckColumn(Vector2i at, bool wet)
            {
                Assert.That(maps.TryGetTile(ground, at, out var actual), Is.True);
                Assert.That(biomes.TryGetBiomeTile(at, radar.RadarLayers, radar.RadarSeed, (Entity<MapGridComponent>?) null, out var chart), Is.True);
                Assert.That(actual.TypeId, Is.EqualTo(chart!.Value.TypeId));
                var tile = turf.GetContentTileDefinition(actual);
                Assert.That(tile.WGLiquidDepth >= WGSwimming.MinimumDepth, Is.EqualTo(wet));
                Assert.That(biomes.TryGetBiomeTile(at, bed.Layers, bed.Seed, (Entity<MapGridComponent>?) null, out var bottom), Is.True);
                Assert.That(turf.GetContentTileDefinition(bottom!.Value).WGBedDepth, Is.EqualTo(tile.WGLiquidDepth));
            }

            // SCM-start
            void VerifyLanding(EntityUid groundId, MapGridComponent grid, WGOceanLayerComponent sea)
            {
                var origin = centre.Floored();
                var radius = (int) sea.LandingRadius;
                var landing = server.System<WGLandingSurveySystem>();
                Assert.That(sea.LandingPlaced);
                var terrain = new HashSet<string>();
                for (var x = -radius; x <= radius; x++)
                for (var y = -radius; y <= radius; y++)
                {
                    if (x * x + y * y > radius * radius)
                        continue;
                    var tile = origin + new Vector2i(x, y);
                    Assert.That(landing.Classify((groundId, grid), tile), Is.EqualTo(WGLandingTile.Clear), $"Pad at {tile}");
                    Assert.That(maps.TryGetTile(grid, tile, out var actual), Is.True);
                    var id = turf.GetContentTileDefinition(actual).ID;
                    if (terrain.Add(id))
                        CheckColumn(tile, false);
                }
                Assert.That(terrain, Is.SupersetOf(new[] { "FloorPlanetGrass", "FloorPlanetGrassVerdansk", "WGFloorVerdaMeadowGrass" }));
                Assert.That(terrain, Does.Not.Contain("FloorConcreteMonoVerdansk"));

                var marks = server.System<Content.Server.Decals.DecalSystem>().GetDecalsIntersecting(groundId,
                    Box2.CenteredAround(centre, new Vector2(2 * radius + 2)));
                Assert.That(marks.Any(p => p.Decal.Id is "Arrows" or "WarnLineN" || p.Decal.Id.StartsWith("WarnCorner")), Is.False);
                Assert.That(marks.Any(p => p.Decal.Id is "SCMNerisGrass" or "SCMNerisGrassDense"), Is.True);
                Assert.That(marks.Any(p => p.Decal.Id is "SCMNerisBloom" or "SCMNerisShrub" or "SCMNerisThicket"), Is.True);

                var waterSystem = server.System<WGLiquidSystem>();
                for (var x = radius; x < radius + 4; x++)
                    Assert.That(landing.Classify((groundId, grid), origin + new Vector2i(x, 0)), Is.EqualTo(WGLandingTile.Clear));
                for (var x = radius + 4; x < radius + 20; x++)
                {
                    var tile = origin + new Vector2i(x, 0);
                    Assert.That(waterSystem.WaterAt(groundId, tile).Depth, Is.Zero, $"Pier at {tile}");
                    var anchored = maps.GetAnchoredEntities(groundId, grid, tile);
                    while (anchored.MoveNext(out var obstacle))
                        Assert.That(landing.IsBlockingObstacle(obstacle.Value), Is.False);
                }
                Assert.That(waterSystem.WaterAt(groundId, origin + new Vector2i(radius + 19, 3)).Depth,
                    Is.GreaterThanOrEqualTo(WGSwimming.MinimumDepth));
                var beacon = origin + sea.IslandOffsets.Single(offset => offset.X > 0 && offset.Y < 0).Floored();
                var lights = maps.GetAnchoredEntities(groundId, grid, beacon);
                var found = false;
                while (lights.MoveNext(out var light))
                    found |= entities.GetComponent<MetaDataComponent>(light.Value).EntityPrototype?.ID == "SCMNerisBeacon";
                Assert.That(found, Is.True);
            }
            // SCM-end
        });
        await server.WaitRunTicks(pair.SecondsToTicks(5)); // SCM: let the mast connect to the outpost APC.
        await server.WaitAssertion(() =>
        {
            var stack = entities.GetComponent<WGPlanetNetworkComponent>(network);
            Assert.That(entities.GetComponent<TransformComponent>(loose).MapUid, Is.EqualTo(stack.LowerLayers.Single()));
            Assert.That(entities.GetComponent<TransformComponent>(buoyant).MapUid, Is.EqualTo(stack.GroundMap));
            // SCM-start
            var record = entities.GetComponent<WGPlanetPoiComponent>(stack.GroundMap);
            var markers = server.System<WGPlanetMapSystem>().Sites(record);
            Assert.That(markers.Select(site => site.Name), Is.EquivalentTo(new[]
            {
                "wg-poi-comms-outpost", "wg-liquids-pontoon", "wg-liquids-shelter", "wg-liquids-beacon",
            }));
            // SCM-end
        });
        await pair.CleanReturnAsync();
    }
}
