/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets;
using Content.Server._WG.Planets.Bounds;
using Content.Server.Parallax;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.Planets;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class PlanetGenerationTest
{
    // The outpost extends east of x=0, outside the house's footprint. The surface has already merged when this fails.
    [TestPrototypes]
    private const string Prototypes = @"
- type: wgPlanetPoiTable
  id: LuaMTestOversizedBasement
  minCount: 1
  maxCount: 1
  entries:
  - mapPath: /Maps/_WG/PlanetPois/atalis_house.yml
    below: /Maps/_WG/PlanetComms/comms_outpost.yml
    name: wg-poi-atalis-house
    footprint: -16,2,1,15
    connection: Isolated
";

    [Test]
    public async Task VerdaWaterMatchesUnloadedBiome()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await PlanetFixture.EnableFeature(pair);
        var server = pair.Server;
        await server.WaitPost(() => server.CfgMan.SetCVar(PlanetCVars.Bounds, true));
        var (layers, body, _) = await PlanetFixture.BuildOwnedStack(pair);
        await server.WaitAssertion(() =>
        {
            var system = server.System<BiomeSystem>();
            var ground = layers[0];
            var sector = server.EntMan.GetComponent<WGSectorPlanetComponent>(body);
            Assert.That(sector.OrbitMap, Is.EqualTo(server.EntMan.GetNetEntity(layers[^1])));
            Assert.That(server.System<WGPlanetPreloadSystem>().IsPreloading(ground), Is.False);
            var biome = server.EntMan.GetComponent<BiomeComponent>(ground);
            var wet = 0;
            var dry = 0;
            for (var x = -256; x < 256; x += 8)
            for (var y = -256; y < 256; y += 8)
            {
                var point = new Vector2i(x, y);
                system.TryGetEntity(point, biome, (Entity<MapGridComponent>?) null, out var natural);
                if (natural == "CEWater")
                {
                    wet++;
                    Assert.That(system.WgIsWater((ground, biome), point), Is.True, point.ToString());
                }
                else if (natural == null)
                {
                    dry++;
                    if (system.WgIsWater((ground, biome), point))
                        Assert.Fail($"Unexpected water at {point}.");
                }
            }

            Assert.That(wet, Is.Positive);
            Assert.That(dry, Is.Positive);
        });

        await PlanetFixture.Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task InvalidBasementDiscardsTheWholeStack()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await PlanetFixture.EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var networks = server.System<WGPlanetNetworkSystem>();
        var preload = server.System<WGPlanetPreloadSystem>();
        var map = await pair.CreateTestMap();
        var body = EntityUid.Invalid;
        var network = EntityUid.Invalid;
        var layers = Array.Empty<EntityUid>();
        WGPlanetPoiComponent record = default!;
        var logLevel = preload.Log.Level;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(CavernCVars.Caverns, true);
            server.CfgMan.SetCVar(PlanetCVars.Bounds, true);
            server.CfgMan.SetCVar(PlanetCVars.Preload, true);
            server.CfgMan.SetCVar(PlanetCVars.PoiTable, "LuaMTestOversizedBasement");
            body = entities.SpawnEntity(PlanetFixture.PlanetBodyProto, new MapCoordinates(Vector2.Zero, map.MapId));
            PlanetFixture.ApplySurfaceTo(pair, body, PlanetFixture.SurfaceProto);
            var sector = entities.GetComponent<WGSectorPlanetComponent>(body);
            Assert.That(networks.TryBuildNetwork((body, sector), out network), Is.True);
            Assert.That(sector.OrbitMap, Is.Null);
            var stack = entities.GetComponent<WGPlanetNetworkComponent>(network);
            Assert.That(stack.LowerLayers, Is.Not.Empty);
            layers = stack.Layers.Concat(stack.LowerLayers).ToArray();
            record = entities.EnsureComponent<WGPlanetPoiComponent>(stack.GroundMap);
            // The malformed basement is expected to log a preload error. Check the actual failure below.
            preload.Log.Level = Robust.Shared.Log.LogLevel.Fatal;
        });

        var pending = true;
        for (var tick = 0; tick < 1000 && pending; tick += 5)
        {
            await server.WaitRunTicks(5);
            await server.WaitPost(() => pending = preload.IsPreloading(layers[0]));
        }

        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            preload.Log.Level = logLevel;
            Assert.That(record.GenerationError, Does.Contain("Map /Maps/_WG/PlanetComms/comms_outpost.yml has tiles outside its declared footprint."));
            Assert.That(pending, Is.False);
            Assert.That(entities.EntityExists(network), Is.False);
            foreach (var layer in layers)
                Assert.That(entities.EntityExists(layer), Is.False, $"Orphaned layer {layer}");

            var sector = entities.GetComponent<WGSectorPlanetComponent>(body);
            Assert.That(sector.Network, Is.Null);
            Assert.That(sector.OrbitMap, Is.Null);
        });
        await pair.CleanReturnAsync();
    }
}
