/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System;
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server._CE.ZLevels.Core.Components;
using Content.Server._SCM.Planets;
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets.Flight;
using Content.Server.Ame.Components;
using Content.Server.Ame.EntitySystems;
using Content.Server.Power.Components;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.PlanetPois;
using Content.Shared._WG.Planets.Flight;
using Content.Shared.Power.Components;
using Content.Shared.Power.Generator;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class PlanetWreckTest
{
    private static readonly ProtoId<WGPlanetPoiTablePrototype> VerdaTable = "WGPoisVerda"; // SCM

    [Test]
    public void FailedAttemptsDoNotSpendTheThreeDropLimit()
    {
        var schedule = new SCMPlanetWreckRuleSystem.Schedule();
        schedule.Start(TimeSpan.Zero);
        Assert.That(schedule.TryAttempt(TimeSpan.FromMinutes(14)), Is.False);
        Assert.That(schedule.TryAttempt(TimeSpan.FromMinutes(15)), Is.True);
        Assert.That(schedule.TryAttempt(TimeSpan.FromMinutes(16)), Is.False);
        for (var hour = 1; hour <= 3; hour++)
        {
            var now = TimeSpan.FromHours(hour);
            Assert.That(schedule.TryAttempt(now), Is.True);
            schedule.Launched(now);
            Assert.That(schedule.TryAttempt(now + TimeSpan.FromMinutes(59)), Is.False);
        }

        schedule.Start(TimeSpan.FromHours(4));
        Assert.That(schedule.TryAttempt(TimeSpan.FromHours(8)), Is.False);
    }

    [Test]
    public async Task VerdaUsesHullClearanceForCityRoadAndSites()
    {
        await using var pair = await PoolManager.GetServerClient();
        await pair.Server.WaitAssertion(() =>
        {
            var settings = pair.Server.ProtoMan.Index(VerdaTable).Wrecks!;
            Assert.That(settings.MinCount, Is.EqualTo(3));
            Assert.That(settings.MaxCount, Is.EqualTo(4));
            var record = new WGPlanetPoiComponent();
            record.Sites.Add(new WGPlanetPoiSite { City = true, Bounds = new Box2i(-30, -30, 0, 0) });
            record.Sites.Add(new WGPlanetPoiSite { Bounds = new Box2i(190, -10, 200, 0) });
            record.RoadTiles.Add(new Vector2i(100, 0));

            bool Free(float x, float y) => WGPlanetPoiSystem.ClearOfSites(new Vector2(x, y), 10f, record, settings);
            Assert.That(Free(50, -10), Is.False);
            Assert.That(Free(100, 30), Is.False);
            Assert.That(Free(220, -5), Is.False);
            Assert.That(Free(100, 60), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WreckShutsDownAmeGeneratorAndBatteriesButKeepsCargo()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        await PlanetFixture.LayTiles(pair, map.Grid.Owner, new Vector2i(-1, -1), new Vector2i(6, 2));
        EntityUid ame = default, generator = default, apc = default, smes = default, cell = default;

        await server.WaitAssertion(() =>
        {
            EntityUid Spawn(string proto, int x) =>
                entities.SpawnEntity(proto, new EntityCoordinates(map.Grid.Owner, x + 0.5f, 0.5f));

            ame = Spawn("AmeController", 0);
            generator = Spawn("GeneratorCRPinchShuttle", 2);
            apc = Spawn("APCBasic", 3);
            smes = Spawn("SMESBasic", 4);
            cell = Spawn("PowerCellMedium", 5);
            server.System<AmeControllerSystem>().SetInjecting(ame, true);
            Assert.That(entities.GetComponent<AmeControllerComponent>(ame).Injecting, Is.True);
            Assert.That(entities.GetComponent<FuelGeneratorComponent>(generator).On, Is.True);
            Assert.That(entities.GetComponent<BatteryComponent>(apc).CurrentCharge, Is.Positive);
            server.System<WGPlanetPoiSystem>().DisableWreckPower(map.Grid.Owner);
            Assert.That(entities.GetComponent<AmeControllerComponent>(ame).Injecting, Is.False);
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<PowerSupplierComponent>(ame).MaxSupply, Is.Zero);
            Assert.That(entities.GetComponent<FuelGeneratorComponent>(generator).On, Is.False);
            Assert.That(entities.GetComponent<PowerSupplierComponent>(generator).Enabled, Is.False);
            Assert.That(entities.GetComponent<BatteryComponent>(apc).CurrentCharge, Is.Zero);
            Assert.That(entities.GetComponent<BatteryComponent>(smes).CurrentCharge, Is.Zero);
            Assert.That(entities.GetComponent<BatteryComponent>(cell).CurrentCharge, Is.Positive);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WreckEntersTransitImmediatelyAndCrashesOnTheGround()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await PlanetFixture.EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var layers = await PlanetFixture.BuildStandalone(pair);
        await PlanetFixture.LayTiles(pair, layers[0], new Vector2i(-12, -12), new Vector2i(12, 12));
        var staging = await pair.CreateTestMap();
        await PlanetFixture.LayTiles(pair, staging.Grid.Owner, Vector2i.Zero, new Vector2i(6, 6));
        var hull = staging.Grid.Owner;
        await server.WaitAssertion(() =>
        {
            Assert.That(server.System<WGPlanetPoiSystem>().LaunchWreck(staging.Grid, layers[^1], Vector2.Zero), Is.True);
            var map = entities.GetComponent<TransformComponent>(hull).MapUid;
            Assert.That(entities.HasComponent<CEZTransitMapComponent>(map), Is.True);
            var fall = entities.GetComponent<CEZGridFallerComponent>(hull);
            Assert.That(fall.GravityTime, Is.LessThanOrEqualTo(server.Timing.CurTime));
            Assert.That(fall.Velocity, Is.Positive);
            Assert.That(entities.GetComponent<PhysicsComponent>(hull).LinearVelocity, Is.EqualTo(Vector2.Zero));
            Assert.That(entities.GetComponent<WGLiftLostComponent>(hull).Glide, Is.EqualTo(Vector2.Zero));
        });

        await PlanetFixture.RunWorldSeconds(pair, 24f);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TransformComponent>(hull).MapUid, Is.EqualTo(layers[0]));
            Assert.That(entities.HasComponent<WGCrashImpactComponent>(hull), Is.True);
        });
        await PlanetFixture.Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }
}
