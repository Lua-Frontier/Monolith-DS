/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1207.
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Collections.Generic;
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server._CE.ZLevels.Core;
using Content.Server._WG.Liquids;
using Content.Server._WG.Planets;
using Content.Server.Parallax;
using Content.Server.Power.Components;
using Content.Shared._SCM.CCVar;
using Content.Shared._WG.Liquids;
using Content.Shared._WG.Planets;
// SCM-start
using Content.Shared.Buckle;
using Content.Shared.Gravity;
// SCM-end
using Content.Shared.Parallax.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
[TestOf(typeof(WGFloodSystem))]
public sealed class NerisFloodTest
{
    private static readonly ProtoId<WGPlanetSurfacePrototype> Surface = "WGSurfaceNeris";

    // SCM-start
    [Test]
    public async Task PassengerFollowsSeatAcrossWaterAndDryCompartment()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var grid = (await pair.CreateTestMap()).Grid;
        var water = server.System<WGLiquidSystem>();
        var spills = server.System<WGSeaSpillSystem>();
        var transform = server.System<SharedTransformSystem>();
        var rider = EntityUid.Invalid;
        var chair = EntityUid.Invalid;
        await PlanetFixture.LayTiles(pair, grid.Owner, Vector2i.Zero, Vector2i.Up);
        await server.WaitAssertion(() =>
        {
            var gravity = em.EnsureComponent<GravityComponent>(grid);
            gravity.Enabled = gravity.Inherent = true;
            em.Dirty(grid, gravity);
            water.SetColumn(grid, Vector2i.Zero, new WGLiquidColumn(0.75f, 0.75f, Color.Blue, false));
            water.SetColumn(grid, Vector2i.Up, new WGLiquidColumn(0f, 0f, Color.Blue, false, Compartment: true));
            var dry = server.System<SharedMapSystem>().GridTileToLocal(grid, grid.Comp, Vector2i.Up);
            chair = em.SpawnEntity("ChairOfficeLight", dry);
            rider = em.SpawnEntity("MobHuman", dry);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(rider, rider, chair), Is.True);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(water.IsWet(rider), Is.False);
            // The chair stays in the same tile. Its seat is offset 0.05 m south.
            transform.SetLocalPosition(chair, new Vector2(0.5f, 1.02f));
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(water.IsWet(rider), Is.True);
            Assert.That(spills.Immersion(rider, out var fraction), Is.Not.Null);
            Assert.That(fraction, Is.EqualTo(0.75f));
            transform.SetLocalRotation(chair, Angle.FromDegrees(180));
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(water.IsWet(rider), Is.False);
            Assert.That(spills.Immersion(rider, out _), Is.Null);
            em.EnsureComponent<WGSwimBelowComponent>(grid);
            Assert.That(water.InOpenSea(rider, em.GetComponent<TransformComponent>(rider), out _), Is.False);
            transform.SetLocalRotation(chair, Angle.Zero);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            var xf = em.GetComponent<TransformComponent>(rider);
            Assert.That(xf.ParentUid, Is.EqualTo(chair));
            Assert.That(water.InOpenSea(rider, xf, out var cell), Is.True);
            Assert.That(cell, Is.EqualTo(Vector2i.Zero));
            Assert.That(spills.Immersion(rider, out var fraction), Is.Not.Null);
            Assert.That(fraction, Is.EqualTo(1f));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task FloorDrainRespectsClosingAndReopeningBulkhead()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var scene = await pair.CreateTestMap();
        var grid = scene.Grid;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var flood = server.System<WGFloodSystem>();
        await PlanetFixture.LayTiles(pair, grid.Owner, Vector2i.Zero, new Vector2i(2, 0));
        await server.WaitAssertion(() =>
        {
            var sea = em.EnsureComponent<WGOceanLayerComponent>(scene.MapUid);
            sea.Submerged = true;
            flood.Wake(grid);
            for (var i = 0; i < 8; i++)
                flood.Step();

            sea.Submerged = false;
            flood.Wake(grid);
            flood.Step();

            var drain = em.SpawnEntity("FloorDrain", maps.GridTileToLocal(grid, grid.Comp, Vector2i.Zero));
            Assert.That(flood.DrawUnder(drain, 1000)?.Volume.Float(), Is.EqualTo(1000f));
            var wall = em.SpawnEntity("WallReinforced", maps.GridTileToLocal(grid, grid.Comp, Vector2i.Right));
            Assert.That(flood.DrawUnder(drain, 3000), Is.Null);
            flood.Step();
            Assert.That(flood.DrawUnder(drain, 3000), Is.Null);
            em.DeleteEntity(wall);
            flood.Step();
            Assert.That(flood.DrawUnder(drain, 3000)?.Volume.Float(), Is.EqualTo(1000f));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FloodingAndSinking()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var biomes = server.System<BiomeSystem>();
        var maps = server.System<SharedMapSystem>();
        var layers = new List<EntityUid>();
        await PlanetFixture.EnableFeature(pair);
        try
        {
            await server.WaitAssertion(() =>
            {
                server.CfgMan.SetCVar(SCMCVars.PlanetNeris, true);
                var proto = server.ProtoMan.Index(Surface);
                var built = server.System<WGPlanetNetworkSystem>().BuildNetwork(proto, Vector2.Zero, "Neris", null);
                Assert.That(built, Is.Not.Null);
                var network = em.GetComponent<WGPlanetNetworkComponent>(built!.Value);
                layers.AddRange(network.Layers);
                Assert.That(network.LowerLayers.Count, Is.EqualTo(1));
                var ground = layers[0];
                var below = network.LowerLayers[0];
                var flood = server.System<WGFloodSystem>();
                var tiles = server.ResolveDependency<ITileDefinitionManager>();
                var grid = em.GetComponent<MapGridComponent>(ground);
                var bed = em.GetComponent<MapGridComponent>(below);
                var biome = em.GetComponent<BiomeComponent>(ground);
                var lower = em.GetComponent<BiomeComponent>(below);
                var origin = new Vector2i(3, 3);
                biomes.WgLoadStairsLanding((ground, biome, grid), origin);
                biomes.WgLoadStairsLanding((below, lower, bed), origin);
                TransformComponent Xform(EntityUid uid) => em.GetComponent<TransformComponent>(uid);
                var hull = maps.CreateGridEntity(Xform(ground).MapID);
                server.System<SharedTransformSystem>().SetLocalPosition(hull.Owner, origin);
                var deck = new List<(Vector2i, Tile)>();
                var sea = new Tile(tiles["WGSeaTrench"].TileId);
                for (var x = 0; x < 5; x++)
                for (var y = 0; y < 5; y++)
                {
                    var at = new Vector2i(x, y);
                    maps.SetTile(ground, grid, origin + at, sea);
                    deck.Add((at, new Tile(tiles["FloorSteel"].TileId)));
                }
                maps.SetTiles(hull.Owner, hull.Comp, deck);
                EntityCoordinates OnDeck(int x, int y) => maps.GridTileToLocal(hull.Owner, hull.Comp, new Vector2i(x, y));
                for (var x = 0; x < 5; x++)
                for (var y = 0; y < 5; y++)
                {
                    if ((x is 0 or 4 || y is 0 or 4) && (x != 0 || y != 2))
                        em.SpawnEntity("WallReinforced", OnDeck(x, y));
                }
                var patch = em.SpawnEntity("WallReinforced", OnDeck(0, 2));
                var rider = em.SpawnEntity("MobHuman", OnDeck(2, 2));
                var cargo = em.SpawnEntity("Crowbar", OnDeck(2, 3));
                var cabin = new Vector2i(2, 2);

                void Advance(int steps)
                {
                    for (var n = 0; n < steps; n++)
                        flood.Step();
                }

                Assert.That(flood.WaterImpact(hull, 10f), Is.EqualTo(7f).Within(0.01f));
                maps.SetTile(ground, grid, origin, new Tile(tiles["WGBeachSand"].TileId));
                Assert.That(flood.WaterImpact(hull, 10f), Is.EqualTo(10f));
                Advance(1);
                Assert.That(em.HasComponent<WGFloodComponent>(hull.Owner), Is.True, "One supported corner cannot beach a whole hull.");
                maps.SetTile(ground, grid, origin, sea);
                Advance(16);
                Assert.That(em.HasComponent<WGFloodComponent>(hull.Owner), Is.True);
                Assert.That(flood.Pump(hull.Owner, cabin, 10000), Is.Null);
                Assert.That(Xform(hull.Owner).MapUid, Is.EqualTo(ground));

                em.DeleteEntity(patch);
                Advance(6);
                patch = em.SpawnEntity("WallReinforced", OnDeck(0, 2));
                Advance(1);
                Assert.That(flood.Pump(hull.Owner, cabin, 10000)?.Volume.Float(), Is.Positive);
                Advance(16);
                Assert.That(Xform(hull.Owner).MapUid, Is.EqualTo(ground));
                Assert.That(flood.Pump(hull.Owner, cabin, 10000), Is.Null);

                var diver = em.SpawnEntity("MobHuman", maps.GridTileToLocal(below, bed, origin + cabin));
                em.DeleteEntity(patch);
                Advance(20);
                Assert.That(Xform(hull.Owner).MapUid, Is.EqualTo(ground), "A diver blocks the descent.");
                em.DeleteEntity(diver);
                Advance(16);
                Assert.That(Xform(hull.Owner).MapUid, Is.EqualTo(below));
                Assert.That(Xform(rider).GridUid, Is.EqualTo(hull.Owner));
                Assert.That(Xform(rider).MapUid, Is.EqualTo(below));
                Assert.That(Xform(cargo).GridUid, Is.EqualTo(hull.Owner));
                Assert.That(em.GetComponent<PhysicsComponent>(hull.Owner).BodyType, Is.EqualTo(BodyType.Static));
                Assert.That(server.System<CEZLevelsSystem>().WgIsFlyableGrid(hull.Owner), Is.False);

                // A sealed wreck can be drained but stays on the seabed.
                em.SpawnEntity("WallReinforced", OnDeck(0, 2));
                Advance(8);
                var pump = em.SpawnEntity("WGBilgePump", OnDeck(2, 2));
                var pumps = server.System<WGBilgePumpSystem>();
                var power = em.GetComponent<ApcPowerReceiverComponent>(pump);
                var water = em.GetComponent<WGLiquidSurfaceComponent>(hull.Owner).Columns;
                power.Powered = false;
                pumps.Step();
                Assert.That(water[cabin].Depth, Is.EqualTo(1f));
                power.Powered = true;
                pumps.Step();
                Assert.That(water[cabin].Depth, Is.EqualTo(0.5f));
                for (var i = 0; i < 20; i++)
                    pumps.Step();

                Advance(8);
                Assert.That(flood.Pump(hull.Owner, cabin, 1000), Is.Null);
                Assert.That(Xform(hull.Owner).MapUid, Is.EqualTo(below));
            });
        }
        finally
        {
            if (layers.Count > 0)
                await PlanetFixture.Teardown(pair, layers);
        }

        await pair.CleanReturnAsync();
    }
}
