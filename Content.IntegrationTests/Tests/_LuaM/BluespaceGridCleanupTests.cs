/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server._Mono.GridClaimer;
using Content.Server._NF.StationEvents.Components;
using Content.Server.GameTicking;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class BluespaceGridCleanupTests
{
    [TestPrototypes]
    private const string Rule = """
        - type: entity
          parent: BaseGameRule
          id: LuaMTestBluespaceCleanupRule
          components:
          - type: BluespaceErrorRule
            groups: {}
        """;

    // LuaM-start
    [TestCase(true)]
    [TestCase(false)]
    public async Task GridPreparationCanBeCancelledBeforeSpawn(bool cancel)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var ticker = server.System<GameTicker>();
        var maps = server.System<SharedMapSystem>();
        var loader = server.System<Robust.Shared.EntitySerialization.Systems.MapLoaderSystem>();
        var path = new Robust.Shared.Utility.ResPath("/SharedMaps/_Mono/Shuttles/CivilianExp/pelican.yml");
        var pending = new PendingBluespaceSpawn(new BluespaceGridSpawnGroup { NameWarp = false }, 0) { Path = path };
        EntityUid rule = default;
        BluespaceErrorRuleComponent component = default!;

        await server.WaitAssertion(() =>
        {
            rule = ticker.AddGameRule("LuaMTestBluespaceCleanupRule");
            ticker.StartGameRule(rule);
            component = server.EntMan.GetComponent<BluespaceErrorRuleComponent>(rule);
            maps.CreateMap(out var mapId);
            Assert.That(loader.TryReadFile(path, out pending.Parsed), Is.True);
#pragma warning disable RA0002
            component.SpawnMap = mapId;
            component.PendingSpawns.Enqueue(pending);
#pragma warning restore RA0002
        });

        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(pending.Prepared, Is.Not.Null);
            Assert.That(pending.Spawned, Is.Null);
            Assert.That(pending.PreInitMap, Is.Null);
            if (cancel)
                Assert.That(ticker.EndGameRule(rule), Is.True);
        });
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            if (!cancel)
            {
                Assert.That(pending.Prepared, Is.Null);
                Assert.That(pending.Spawned, Is.Not.Null);
                Assert.That(pending.PreInitMap, Is.Not.Null);
                Assert.That(ticker.EndGameRule(rule), Is.True);
            }
            Assert.That(component.PendingSpawns, Is.Empty);
            Assert.That(component.GridsUid, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [TestCase(false, false, TestName = "UnclaimedEventGridIsRemoved")]
    [TestCase(true, false, TestName = "GridClaimedBeforeEventEndsSurvives")]
    [TestCase(false, true, TestName = "GridClaimedDuringDeferredCleanupSurvives")]
    public async Task EventGridCleanupHonorsClaim(bool claimBeforeEnd, bool claimAfterEnd)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();

        await server.WaitAssertion(() =>
        {
            var ticker = server.System<GameTicker>();
            var claimer = server.System<GridClaimerSystem>();
            var rule = ticker.AddGameRule("LuaMTestBluespaceCleanupRule");
#pragma warning disable RA0002
            entities.GetComponent<BluespaceErrorRuleComponent>(rule).GridsUid.Add(map.Grid);
#pragma warning restore RA0002
            entities.EnsureComponent<ClaimableGridComponent>(map.Grid);
            var device = entities.SpawnEntity(null, map.GridCoords);
            var claiming = entities.EnsureComponent<GridClaimerComponent>(device);

            if (claimBeforeEnd)
                claimer.ClaimGrid(map.Grid, (device, claiming));

            Assert.That(ticker.EndGameRule(rule), Is.True);
            if (claimAfterEnd)
            {
                Assert.That(entities.EntityExists(map.Grid), Is.True);
                Assert.That(claimer.IsClaimable(map.Grid), Is.True);
                claimer.ClaimGrid(map.Grid, (device, claiming));
                Assert.That(entities.GetComponent<ClaimableGridComponent>(map.Grid).Claimed, Is.True);
            }
        });

        await server.WaitRunTicks(8);
        await server.WaitAssertion(() =>
            Assert.That(entities.EntityExists(map.Grid), Is.EqualTo(claimBeforeEnd || claimAfterEnd)));
        await pair.CleanReturnAsync();
    }
}
