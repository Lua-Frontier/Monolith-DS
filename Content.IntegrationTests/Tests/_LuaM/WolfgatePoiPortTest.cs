/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server.Construction;
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets;
using Content.Server._WG.Planets.Bounds;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.PlanetPois;
using Content.Shared._WG.Planets;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._LuaM;

// -- POI, перенесённые из Wolfgate: аванпост связи на каждом мире, источник жизни на Карциноме
[TestFixture]
public sealed class WolfgatePoiPortTest
{
    private static readonly ProtoId<WGPlanetPoiTablePrototype> VerdaTable = "WGPoisAsclepiu";

    [TestPrototypes]
    private const string Prototypes = @"
- type: wgWreckTheme
  id: LuaMTestWreckLootOnly
  lootChance: 1
  loot: !type:EntSelector
    id: Crowbar
";

    private const string OutpostPath = "/Maps/_WG/PlanetComms/comms_outpost.yml";
    private const string FountainPath = "/Maps/_WG/PlanetPois/carcinoma_fountain_of_life.yml";

    private static readonly string[] Tables =
    {
        "WGPoisAsclepiu", "WGPoisMerak", "WGPoisFervidus", "WGPoisThrascias", "WGPoisAerumna", "WGPoisCarcinoma",
    };

    [Test]
    public async Task VerdaReservesSlotsForOptionalSites()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var prototypes = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            var table = prototypes.Index(VerdaTable);
            var random = new RobustRandom();
            random.SetSeed(31415);
            var seen = new HashSet<WGPlanetPoiEntry>();
            var counts = new HashSet<int>();
            var required = table.Entries.Sum(entry => entry.MinCount);
            Assert.That(table.MinCount - required, Is.GreaterThanOrEqualTo(2));

            for (var i = 0; i < 128; i++)
            {
                var picks = WGPlanetPoiSystem.SelectEntries(table, random);
                counts.Add(picks.Count);
                seen.UnionWith(picks);
                Assert.That(picks.Count, Is.InRange(table.MinCount, table.MaxCount));
                foreach (var entry in table.Entries)
                {
                    var count = picks.Count(site => site == entry);
                    Assert.That(count, Is.InRange(entry.MinCount, entry.MaxCount ?? table.MaxCount));
                }
            }

            Assert.That(counts, Does.Contain(table.MinCount));
            Assert.That(counts, Does.Contain(table.MaxCount));
            Assert.That(seen, Is.EquivalentTo(table.Entries.Where(entry => entry.MinCount > 0 || entry.Weight > 0)));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WreckLootDoesNotRequireFauna()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var pois = server.System<WGPlanetPoiSystem>();
        ProtoId<WGWreckThemePrototype> lootOnly = "LuaMTestWreckLootOnly";
        Task? spawn = null;
        await server.WaitPost(() => spawn = pois.SpawnWreckFaunaAsync(map.Grid, server.ProtoMan.Index(lootOnly)));
        await spawn!;

        await server.WaitAssertion(() =>
        {
            var count = 0;
            var query = server.EntMan.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out _, out var meta, out var xform))
            {
                if (meta.EntityPrototype?.ID == "Crowbar" && xform.GridUid == map.Grid.Owner)
                    count++;
            }

            Assert.That(count, Is.EqualTo(1));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EveryWorldHasAnOutpostWithARepairableTransceiver()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var prototypes = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            foreach (var id in Tables)
            {
                var outposts = prototypes.Index<WGPlanetPoiTablePrototype>(id).Entries.Where(entry => entry.MapPath == OutpostPath).ToList();
                Assert.That(outposts, Has.Count.EqualTo(1), $"{id} has no comms outpost entry.");
                Assert.That(outposts[0].MinCount, Is.EqualTo(1), $"{id} doesn't always place its comms outpost.");
            }

            var maps = server.System<SharedMapSystem>();
            maps.CreateMap(out var mapId);
            Assert.That(server.System<MapLoaderSystem>().TryLoadGrid(mapId, new ResPath(OutpostPath), out var grid), Is.True);

            var wrecks = new List<EntityUid>();
            var query = entMan.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var meta, out var xform))
            {
                if (meta.EntityPrototype?.ID == "WGMassTransceiverBroken" && xform.GridUid == grid!.Value.Owner)
                    wrecks.Add(uid);
            }

            Assert.That(wrecks, Has.Count.EqualTo(1), "The outpost should hold one wrecked mass transceiver.");
            Assert.That(server.System<ConstructionSystem>().ChangeNode(wrecks[0], null, "working"), Is.True);
            maps.DeleteMap(mapId);
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("WGSurfaceCarcinoma", false)] // LuaM: Источник жизни отключён в таблице точек интереса
    [TestCase("WGSurfaceAsclepiu", false)]
    public async Task WorldPlacesTheNewSites(string surfaceId, bool fountain)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var proto = server.ResolveDependency<IPrototypeManager>();

        await PlanetFixture.EnableFeature(pair);
        var layers = new List<EntityUid>();
        var holds = new List<Task>();
        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(PlanetCVars.Bounds, true);
            var surface = proto.Index<WGPlanetSurfacePrototype>(surfaceId);
            var network = server.System<WGPlanetNetworkSystem>().BuildNetwork(surface, Vector2.Zero, surfaceId, null);
            Assert.That(network, Is.Not.Null);
            layers.AddRange(entMan.GetComponent<WGPlanetNetworkComponent>(network!.Value).Layers);

            var radius = server.System<WGPlanetBoundsSystem>().RadiusFor(surface);
            var starting = new WGPlanetPreloadStartingEvent(layers[0], Vector2.Zero, radius, holds);
            entMan.EventBus.RaiseEvent(EventSource.Local, ref starting);
        });

        try
        {
            for (var attempt = 0; attempt < 900 && holds.Any(hold => !hold.IsCompleted); attempt++)
                await pair.RunTicksSync(10);

            Assert.That(holds.All(hold => hold.IsCompletedSuccessfully), Is.True, "The sites and roads were not laid.");

            await server.WaitAssertion(() =>
            {
                var record = entMan.GetComponent<WGPlanetPoiComponent>(layers[0]);
                TestContext.Out.WriteLine($"sites: {string.Join(", ", record.Sites.Select(s => s.MapPath ?? s.Name.Id))}");
                Assert.That(record.GenerationError, Is.Null);
                Assert.That(record.Sites.Count(site => site.MapPath == OutpostPath), Is.EqualTo(1));
                Assert.That(record.Sites.Count(site => site.MapPath == FountainPath), Is.EqualTo(fountain ? 1 : 0));
            });
        }
        finally
        {
            await PlanetFixture.Teardown(pair, layers);
        }

        await pair.CleanReturnAsync();
    }
}
