/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Linq;
using System.Numerics;
using Content.Server._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem;
using Content.Server._WG.Liquids;
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets;
using Content.Server.Parallax;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Content.Shared._LuaM.CCVar;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.Liquids;
using Content.Shared._WG.Planets;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class NerisGenerationTest
{
    private static readonly ProtoId<WGPlanetSurfacePrototype> Surface = "WGSurfaceNeris";

    [Test]
    public async Task FromSectorToSeabed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var body = EntityUid.Invalid;
        var network = EntityUid.Invalid;
        var centre = Vector2.Zero;
        var maps = server.System<SharedMapSystem>();
        var biomes = server.System<BiomeSystem>();
        var turf = server.System<TurfSystem>();
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(LuaMCVars.PlanetNeris, true);
            server.CfgMan.SetCVar(LuaMCVars.ZLevelsGridNetworks, true);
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
            var radar = entities.GetComponent<WGOrbitLayerComponent>(stack.OrbitMap);
            var ground = entities.GetComponent<MapGridComponent>(stack.GroundMap);
            var bed = entities.GetComponent<BiomeComponent>(ocean.Other);
            var transform = server.System<SharedTransformSystem>();
            foreach (var (site, hull) in ocean.Sites)
            {
                var under = site is "wreck" or "habitat";
                Assert.That(entities.GetComponent<TransformComponent>(hull).MapUid, Is.EqualTo(under ? ocean.Other : stack.GroundMap));
                CheckColumn(transform.GetWorldPosition(hull).Floored(), under || site == "pontoon");
            }

            CheckColumn(centre.Floored(), false);

            // The chosen harbour has a clear 27 by 13 footprint. Drop cargo off the pontoon.
            var water = transform.GetWorldPosition(ocean.Sites["pontoon"]).Floored() + new Vector2i(0, 5);
            CheckColumn(water, true);
            var position = maps.GridTileToLocal(stack.GroundMap, ground, water);
            loose = entities.SpawnAttachedTo("Bucket", position);
            buoyant = entities.SpawnAttachedTo("WGLifeJacket", position);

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
        });
        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            var stack = entities.GetComponent<WGPlanetNetworkComponent>(network);
            Assert.That(entities.GetComponent<TransformComponent>(loose).MapUid, Is.EqualTo(stack.LowerLayers.Single()));
            Assert.That(entities.GetComponent<TransformComponent>(buoyant).MapUid, Is.EqualTo(stack.GroundMap));
        });
        await pair.CleanReturnAsync();
    }
}
