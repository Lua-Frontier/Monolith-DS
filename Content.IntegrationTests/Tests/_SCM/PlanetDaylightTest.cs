/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using Content.Client._SCM.Planets;
// SCM-start
using Content.Shared._WG.Liquids;
using Content.Shared._WG.Planets;
// SCM-end
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class PlanetDaylightTest
{
    // SCM-start
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task WindowAndShutterChangeDaylightAcrossChunkBoundary(bool oceanSite, bool implicitRoof)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var entities = client.EntMan;
            var maps = client.System<SharedMapSystem>();
            var roofs = client.System<SharedRoofSystem>();
            var daylight = client.System<SCMDaylightSystem>();
            var occluders = client.System<OccluderSystem>();
            var map = maps.CreateMap(out _);
            var uid = oceanSite ? maps.CreateGridEntity(map).Owner : map;
            var grid = entities.EnsureComponent<MapGridComponent>(uid);
            var roof = implicitRoof ? null : entities.EnsureComponent<RoofComponent>(uid);
            if (implicitRoof)
                entities.EnsureComponent<ImplicitRoofComponent>(uid);

            Assert.That(daylight.Applies(map, uid), Is.False);
            entities.EnsureComponent<WGPlanetLayerComponent>(map);
            if (oceanSite)
            {
                entities.EnsureComponent<WGSwimSurfaceComponent>(map);
                Assert.That(daylight.Applies(map, uid), Is.False, "A shuttle on the sea keeps its original lighting.");
                entities.EnsureComponent<WGSurfaceSiteComponent>(uid);
            }
            Assert.That(daylight.Applies(map, uid), Is.True);

            var tiles = client.ResolveDependency<ITileDefinitionManager>();
            var floor = new Tile(tiles["FloorConcrete"].TileId);
            var opening = new EntityCoordinates(uid, -2.5f, 0.5f);

            for (var y = -3; y <= 3; y++)
            for (var x = -3; x <= 5; x++)
            {
                var tile = new Vector2i(x, y);
                maps.SetTile((uid, grid), tile, floor);
                if (roof != null)
                    roofs.SetRoof((uid, grid, roof), tile, true);
                if ((x is -3 or 5 || y is -3 or 3) && !(x == -3 && y == 0))
                    entities.SpawnEntity("WallConcrete", new EntityCoordinates(uid, x + 0.5f, y + 0.5f));
            }

            float Light(int x) => daylight.Exposure((uid, grid, roof), new Vector2i(x, 0));
            var window = entities.SpawnEntity("Window", opening);
            Assert.That(Light(-2), Is.GreaterThan(Light(0)));
            Assert.That(Light(0), Is.GreaterThan(Light(3)));
            Assert.That(Light(3), Is.Positive);
            // Same cached geometry, different ambient light without waiting for a resample.
            Color Shade(Color sky) => daylight.Shade((uid, grid, roof), Vector2i.Zero, Color.Black, sky);
            Assert.That(Shade(Color.White).R, Is.EqualTo(Light(0)));
            Assert.That(Shade(Color.Black), Is.EqualTo(Color.Black));
            Assert.That(Shade(Color.White).R, Is.Positive);

            entities.DeleteEntity(window);
            var door = entities.SpawnEntity("N14DoorShutterRoller", opening);
            daylight.FrameUpdate(0.2f);
            Assert.That(Light(0), Is.Zero);

            occluders.SetEnabled(door, false);
            daylight.FrameUpdate(0.2f);
            Assert.That(Light(0), Is.Positive);
            occluders.SetEnabled(door, true);
            daylight.FrameUpdate(0.2f);
            Assert.That(Light(0), Is.Zero);

            if (implicitRoof)
                maps.SetTile((uid, grid), new Vector2i(1, 0), new Tile(tiles["Lattice"].TileId));
            else
                roofs.SetRoof((uid, grid, roof), new Vector2i(1, 0), false);
            daylight.FrameUpdate(0.2f);
            Assert.That(Light(0), Is.Positive);
            if (oceanSite)
            {
                entities.RemoveComponent<WGSwimSurfaceComponent>(map);
                entities.EnsureComponent<WGSwimBelowComponent>(map);
                Assert.That(daylight.Applies(map, uid), Is.False);
                Assert.That(daylight.Applies(map, map), Is.False);
            }
            entities.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end
}
