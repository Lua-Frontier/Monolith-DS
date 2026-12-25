/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1207 (810f086f60), Happyowl93 and pepe.
 * See AGPLv3.txt for details.
 */

#nullable enable
using Content.Client._LuaM.Liquids;
using Content.Client._Mono.Tiles;
using Content.Shared._WG.Liquids;
using Content.Shared.Gravity;
using Content.Shared.Maps;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class OceanVisualsTest
{
    [Test]
    public async Task OceanTilesPreserveOrdinaryWaterAndSeabedDepth()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var entities = client.EntMan;
            var maps = client.System<SharedMapSystem>();
            var tiles = client.ResolveDependency<ITileDefinitionManager>();
            var liquids = client.System<WGLiquidSystem>();
            var surfaces = client.System<WGLiquidNetworkSystem>();
            var prototypes = client.ResolveDependency<IPrototypeManager>();
            var overlays = client.ResolveDependency<IOverlayManager>();
            Assert.That(overlays.HasOverlay<WGOceanOverlay>());
            Assert.That(overlays.HasOverlay<WGWakeOverlay>());
            Assert.That(overlays.HasOverlay<WGSplashOverlay>());
            foreach (var id in new[] { "LuaMOceanWater", "LuaMOceanSubmerged" })
            {
                using var shader = prototypes.Index<ShaderPrototype>(id).InstanceUnique();
                Assert.That(shader, Is.Not.Null);
            }

            var map = maps.CreateMap(out _);
            var grid = entities.EnsureComponent<MapGridComponent>(map);
            var cell = new Vector2i(-1, 0);
            var chunk = new Vector2i(-1, 0);
            var ordinary = new Tile(tiles["FloorWater"].TileId);
            maps.SetTile((map, grid), cell, ordinary);
            Assert.That(WGLiquidNetworkSystem.HasOcean(entities, map), Is.False);
            Assert.That(liquids.At(map, cell, ordinary).Depth, Is.Zero);
            Assert.That(client.System<TurfSystem>().GetContentTileDefinition(ordinary).EntityShader,
                Is.Not.EqualTo("LuaMOceanSubmerged"));

            entities.EnsureComponent<WGSwimSurfaceComponent>(map);
            maps.SetTile((map, grid), cell, new Tile(tiles["FloorConcrete"].TileId));
            Assert.That(surfaces.HasSurface((map, grid), chunk), Is.False);
            foreach (var id in new[] { "WGSeaShallows", "WGSeaReef", "WGSea", "WGSeaTrench" })
            {
                var tile = new Tile(tiles[id].TileId);
                var def = client.System<TurfSystem>().GetContentTileDefinition(tile);
                maps.SetTile((map, grid), cell, tile);
                Assert.That(surfaces.HasSurface((map, grid), chunk), Is.True, id);
                Assert.That(def.EntityShader, Is.EqualTo("LuaMOceanSubmerged"), id);
                var bed = prototypes.Index(def.WGSeabedTile!.Value);
                Assert.That(liquids.SeabedViewDepth((map, grid), cell), Is.EqualTo(bed.WGBedDepth), id);
            }
            maps.SetTile((map, grid), cell, new Tile(tiles["FloorConcrete"].TileId));
            Assert.That(surfaces.HasSurface((map, grid), chunk), Is.False);
            entities.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task FloodSnapshotAndDrainUpdateWaterlineWithoutMovement()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var client = pair.Client;
        var scene = await pair.CreateTestMap();
        var grid = scene.Grid;
        var cell = Vector2i.Zero;
        var water = server.System<WGLiquidSystem>();
        var diver = EntityUid.Invalid;
        await server.WaitPost(() =>
        {
            var maps = server.System<SharedMapSystem>();
            var plate = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                maps.SetTile(grid, new Vector2i(x, y), plate);
            var gravity = server.EntMan.EnsureComponent<GravityComponent>(grid);
            gravity.Enabled = gravity.Inherent = true;
            server.EntMan.Dirty(grid, gravity);
            diver = server.EntMan.SpawnAttachedTo("MobHuman", maps.GridTileToLocal(grid, grid.Comp, cell));
            water.SetColumn(grid, cell, new WGLiquidColumn(1f, 1f, Color.Blue, false));
        });
        await pair.RunTicksSync(3);
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, diver));
        await pair.RunTicksSync(pair.SecondsToTicks(1));

        void Check(bool wet)
        {
            var viewer = client.EntMan.GetEntity(server.EntMan.GetNetEntity(diver));
            var owner = client.EntMan.GetEntity(server.EntMan.GetNetEntity(grid));
            var local = client.EntMan.GetComponent<MapGridComponent>(owner);
            var view = client.System<WGLiquidImmersionSystem>().Sample(viewer);
            Assert.That(view.Sea, Is.False);
            Assert.That(view.Submerged > 0f, Is.EqualTo(wet));
            Assert.That(client.System<WGLiquidNetworkSystem>().HasSurface((owner, local), cell), Is.EqualTo(wet));
            client.System<WGLiquidVisualsSystem>().FrameUpdate(0.016f);
            client.System<TileEntityShaderSystem>().FrameUpdate(0.016f);
            var sprite = client.EntMan.GetComponent<SpriteComponent>(viewer);
            Assert.That(client.System<SpriteSystem>().HasPostShader(sprite, "TileEntityShader"), Is.EqualTo(wet));
        }

        await client.WaitAssertion(() => Check(true));
        await server.WaitPost(() => water.SetColumn(grid, cell, default));
        await pair.RunTicksSync(pair.SecondsToTicks(1));
        await client.WaitAssertion(() => Check(false));
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }
}
