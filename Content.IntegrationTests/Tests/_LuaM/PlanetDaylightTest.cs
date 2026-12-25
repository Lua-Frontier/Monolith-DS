/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using Content.Client._LuaM.Planets;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class PlanetDaylightTest
{
    [Test]
    public async Task WindowAndShutterChangeDaylightAcrossChunkBoundary()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var entities = client.EntMan;
            var maps = client.System<SharedMapSystem>();
            var roofs = client.System<SharedRoofSystem>();
            var daylight = client.System<LuaMDaylightSystem>();
            var occluders = client.System<OccluderSystem>();
            var map = maps.CreateMap(out _);
            var grid = entities.EnsureComponent<MapGridComponent>(map);
            var roof = entities.EnsureComponent<RoofComponent>(map);
            var floor = new Tile(client.ResolveDependency<ITileDefinitionManager>()["FloorConcrete"].TileId);
            var opening = new EntityCoordinates(map, -2.5f, 0.5f);

            for (var y = -3; y <= 3; y++)
            for (var x = -3; x <= 5; x++)
            {
                var tile = new Vector2i(x, y);
                maps.SetTile((map, grid), tile, floor);
                roofs.SetRoof((map, grid, roof), tile, true);
                if ((x is -3 or 5 || y is -3 or 3) && !(x == -3 && y == 0))
                    entities.SpawnEntity("WallConcrete", new EntityCoordinates(map, x + 0.5f, y + 0.5f));
            }

            float Light(int x) => daylight.Exposure((map, grid, roof), new Vector2i(x, 0));
            var window = entities.SpawnEntity("Window", opening);
            Assert.That(Light(-2), Is.GreaterThan(Light(0)));
            Assert.That(Light(0), Is.GreaterThan(Light(3)));
            Assert.That(Light(3), Is.Positive);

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

            roofs.SetRoof((map, grid, roof), new Vector2i(1, 0), false);
            daylight.FrameUpdate(0.2f);
            Assert.That(Light(0), Is.Positive);
            entities.DeleteEntity(map);
        });
        await pair.CleanReturnAsync();
    }
}
