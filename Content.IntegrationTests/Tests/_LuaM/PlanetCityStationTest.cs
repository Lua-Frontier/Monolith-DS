/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server._WG.CavernEncounters;
using Content.Server._WG.Caverns;
using Content.Server._WG.WolfWeather;
using Content.Server.Spawners.Components;
using Content.Server.Station.Systems;
using Content.Shared._LuaM.Planets;
using Content.Shared._WG.Caverns;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.WolfWeather;
using Content.Shared.Light.Components;
using Content.Shared.Preferences;
using Content.Shared.Station;
using Content.Shared.Station.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class PlanetCityStationTest
{
    [Test]
    public async Task SharedLayersKeepStationSpawnsAndLightningLocal()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await PlanetFixture.EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var stations = server.System<StationSystem>();
        await server.WaitPost(() => server.CfgMan.SetCVar(CavernCVars.Caverns, true));
        var layers = await PlanetFixture.BuildStandalone(pair);
        var ground = layers[0];
        await PlanetFixture.LayTiles(pair, ground, new Vector2i(-4, 0), new Vector2i(5, 1));
        var first = EntityUid.Invalid;
        var second = EntityUid.Invalid;
        var marker = EntityUid.Invalid;

        await server.WaitAssertion(() =>
        {
            var config = new StationConfig { StationPrototype = "RecordsFrontierOutpost", StationComponentOverrides = new() };
            first = stations.InitializeNewStation(config, null);
            second = stations.InitializeNewStation(config, null);
            stations.AddCityFloor(first, ground, new Box2i(-4, 0, 0, 1), [new(-4, 0), new(-1, 0)]);
            stations.AddCityFloor(second, ground, new Box2i(2, 0, 4, 1), [new(2, 0), new(3, 0)]);
            Assert.That(entities.HasComponent<StationMemberComponent>(ground), Is.False);
            Assert.That(stations.GetOwningStation(ground), Is.Null);

            EntityUid SpawnPoint(float x)
            {
                var point = entities.SpawnEntity(null, new EntityCoordinates(ground, new Vector2(x, 0.5f)));
                entities.EnsureComponent<SpawnPointComponent>(point).SpawnType = SpawnPointType.Job;
                return point;
            }

            var west = SpawnPoint(-3.5f);
            var field = SpawnPoint(-1.5f); // Inside the bounding box but outside the first floor.
            marker = SpawnPoint(2.5f);
            Assert.That(stations.GetOwningStation(west), Is.EqualTo(first));
            Assert.That(stations.GetOwningStation(field), Is.Null);
            Assert.That(stations.GetOwningStation(marker), Is.EqualTo(second));

            // Identical XY on another level can belong to a different station.
            var below = entities.GetComponent<WGCavernGroundComponent>(ground).Cavern;
            stations.AddCityFloor(first, below, new Box2i(2, 0, 3, 1), [new(2, 0)]);
            var basement = entities.SpawnEntity(null, new EntityCoordinates(below, new Vector2(2.5f, 0.5f)));
            Assert.That(stations.GetOwningStation(basement), Is.EqualTo(first));
            Assert.That(stations.GetOwningStation(marker), Is.EqualTo(second));

            var thunder = server.System<WolfLightningSystem>();
            var bolt = new WolfWeatherLightning { StrikeRange = Vector2.Zero };
            Assert.That(thunder.FindStrikeTile(field, bolt), Is.Not.Null);
            Assert.That(thunder.FindStrikeTile(west, bolt), Is.Null);
            Assert.That(thunder.FindStrikeTile(marker, bolt), Is.Null);
            Assert.That(thunder.IsShockable(field), Is.True);
            Assert.That(thunder.IsShockable(marker), Is.False);

            var spawned = server.System<StationSpawningSystem>().SpawnPlayerCharacterOnStation(second, null,
                HumanoidCharacterProfile.DefaultWithSpecies(), spawnPointType: SpawnPointType.Job);
            Assert.That(spawned, Is.Not.Null);
            Assert.That(stations.GetOwningStation(spawned), Is.EqualTo(second));

            var mover = entities.SpawnEntity(null, new EntityCoordinates(ground, new Vector2(-3.5f, 0.5f)));
            var tracker = entities.EnsureComponent<StationTrackerComponent>(mover);
            var carried = entities.SpawnEntity(null, new EntityCoordinates(mover, Vector2.Zero));
            Assert.That(stations.GetOwningStation(carried), Is.EqualTo(first));
            server.System<SharedTransformSystem>().SetLocalPosition(mover, new Vector2(2.5f, 0.5f));
            Assert.That(tracker.Station, Is.EqualTo(second));
            Assert.That(stations.GetOwningStation(carried), Is.EqualTo(second));
            stations.DeleteStation(first);
        });

        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(stations.GetOwningStation(marker), Is.EqualTo(second));
            stations.DeleteStation(second);
        });
        await PlanetFixture.Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CityFloorMasksReplicateAndRemoveOneStation()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var stations = server.System<StationSystem>();
        await PlanetFixture.LayTiles(pair, map.Grid.Owner, Vector2i.Zero, new Vector2i(2, 0));
        EntityUid first = default;
        NetEntity west = default, east = default, observer = default;
        await server.WaitPost(() =>
        {
            var config = new StationConfig { StationPrototype = "RecordsFrontierOutpost", StationComponentOverrides = new() };
            first = stations.InitializeNewStation(config, null);
            var second = stations.InitializeNewStation(config, null);
            stations.AddCityFloor(first, map.Grid.Owner, new Box2i(0, 0, 2, 1), [new(0, 0)]);
            stations.AddCityFloor(second, map.Grid.Owner, new Box2i(2, 0, 3, 1), [new(2, 0)]);
            var viewer = server.EntMan.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, 0.5f, 0.5f));
            server.PlayerMan.SetAttachedEntity(pair.Player!, viewer);
            west = server.EntMan.GetNetEntity(first);
            east = server.EntMan.GetNetEntity(second);
            observer = server.EntMan.GetNetEntity(viewer);
        });

        await CheckClient(true);
        await server.WaitPost(() => stations.DeleteStation(first));
        await CheckClient(false);
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();

        async Task CheckClient(bool both)
        {
            await pair.RunTicksSync(10);
            await client.WaitAssertion(() =>
            {
                var entities = client.EntMan;
                var areas = entities.GetComponent<LuaMCityStationAreasComponent>(map.CGridUid);
                Assert.That(areas.Areas.Count, Is.EqualTo(both ? 2 : 1));
                Assert.That(entities.GetNetEntity(areas.StationAt(new Vector2i(2, 0))), Is.EqualTo(east));
                Assert.That(areas.StationAt(new Vector2i(1, 0)), Is.Null);
                var owner = client.System<SharedStationSystem>().GetOwningStation(entities.GetEntity(observer));
                Assert.That(owner, Is.EqualTo(areas.StationAt(Vector2i.Zero)));
                Assert.That(entities.GetNetEntity(owner), Is.EqualTo(both ? west : (NetEntity?) null));
            });
        }
    }

    [Test]
    public async Task CityBasementKeepsUndergroundLightingWithoutCavernMouths()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await PlanetFixture.EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(PlanetCVars.FixedCities, true);
            server.CfgMan.SetCVar(CavernCVars.Caverns, false);
            server.CfgMan.SetCVar(CavernCVars.CavernClaims, true);
        });
        var layers = await PlanetFixture.BuildStandalone(pair);
        await server.WaitAssertion(() =>
        {
            var ground = entities.GetComponent<WGCavernGroundComponent>(layers[0]);
            var below = ground.Cavern;
            var layer = entities.GetComponent<WGCavernLayerComponent>(below);
            Assert.That(layer.Ground, Is.EqualTo(layers[0]));
            Assert.That(entities.GetComponent<RoofComponent>(below).Color, Is.EqualTo(server.ProtoMan.Index(layer.Cavern).RoofColor));
            Assert.That(entities.HasComponent<LightCycleComponent>(below), Is.False);
            Assert.That(entities.HasComponent<SunShadowComponent>(below), Is.False);
            Assert.That(entities.HasComponent<WGCavernEncounterLayerComponent>(below), Is.False);
            var mouths = server.System<WGCavernMouthSystem>();
            Assert.That(mouths.TryClaimCell((layers[0], ground), Vector2i.Zero), Is.EqualTo(WGCavernClaim.Empty));
            Assert.That(ground.Mouths, Is.Empty);
        });
        await PlanetFixture.Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }
}
