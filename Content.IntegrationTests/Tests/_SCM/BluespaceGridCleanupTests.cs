/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server._Mono.GridClaimer;
using Content.Server._NF.StationEvents.Components;
using Content.Server.GameTicking;
// SCM-start
using System.Collections.Generic;
using System.Numerics;
using Content.Server.StationEvents.Components;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Server.Worldgen.Systems;
using Content.Server.Worldgen.Systems.Debris;
using Content.Server.Worldgen.Systems.GC;
using Content.Shared._SCM.Performance;
using Robust.Shared.Map;
using Robust.Shared.Maths;
// SCM-end
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class BluespaceGridCleanupTests
{
    [TestPrototypes]
    private const string Rule = """
        - type: entity
          parent: BaseGameRule
          id: SCMTestBluespaceCleanupRule
          components:
          - type: BluespaceErrorRule
            groups: {}
        """;

    // SCM-start
    [TestPrototypes]
    private const string Debris = """
        - type: entity
          id: SCMTestDebrisPiece

        - type: entity
          parent: WorldChunk
          id: SCMTestDebrisChunk
          components:
          - type: DebrisFeaturePlacerController
            densityNoiseChannel: DensityUnclipped
            randomCancelChance: 0
          - type: SimpleDebrisSelector
            debrisTable:
            - id: SCMTestDebrisPiece
        """;

    [Test]
    public async Task BudgetedChunksDropStaleLoadersAndKeepTowedClaims()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var world = server.System<WorldControllerSystem>();
            var claims = server.System<GridClaimerSystem>();
            var transform = server.System<SharedTransformSystem>();
            var controller = em.EnsureComponent<WorldControllerComponent>(map.MapUid);
            var loader = em.SpawnEntity(null, new EntityCoordinates(map.MapUid, 10, 10));
            em.EnsureComponent<WorldLoaderComponent>(loader);
            server.CfgMan.SetCVar(PerformanceCVars.ChunkLoadBudgetMs, 0.000001f);
            world.Update(1f);
            Assert.That(controller.Chunks, Has.Count.EqualTo(1));
            var origin = controller.Chunks[Vector2i.Zero];
            Assert.That(em.GetComponent<LoadedChunkComponent>(origin).Loaders, Does.Contain(loader));
            world.Update(0f);
            Assert.That(controller.Chunks, Has.Count.EqualTo(2));
            em.DeleteEntity(loader);
            world.Update(0f);
            Assert.That(controller.Chunks, Has.Count.EqualTo(2));

            var nextCoords = new Vector2i(3, 0);
#pragma warning disable RA0002
            controller.ChunkProto = "SCMTestDebrisChunk";
#pragma warning restore RA0002
            var next = world.GetOrCreateChunk(nextCoords, map.MapUid)!.Value;
            var oldPlacer = em.EnsureComponent<DebrisFeaturePlacerControllerComponent>(origin);
            var newPlacer = em.GetComponent<DebrisFeaturePlacerControllerComponent>(next);
            var wreck = em.SpawnEntity(null, new EntityCoordinates(map.MapUid, 10, 10));
            var owned = em.EnsureComponent<OwnedDebrisComponent>(wreck);
#pragma warning disable RA0002
            owned.OwningController = origin;
            owned.LastKey = new Vector2(10, 10);
            oldPlacer.OwnedDebris[owned.LastKey] = wreck;
#pragma warning restore RA0002
            var first = em.SpawnEntity(null, map.GridCoords);
            var second = em.SpawnEntity(null, map.GridCoords);
            var flag = em.EnsureComponent<GridClaimerComponent>(first);
            var otherFlag = em.EnsureComponent<GridClaimerComponent>(second);
            claims.ClaimGrid(wreck, (first, flag));
            claims.ClaimGrid(wreck, (second, otherFlag));
            transform.SetWorldPosition(wreck, new Vector2(385, 10));
            Assert.That(oldPlacer.OwnedDebris, Is.Empty);
            Assert.That(newPlacer.OwnedDebris.Values, Does.Contain(wreck));
            claims.UnclaimGrid((first, flag));
            var check = new TryCancelGC();
            em.EventBus.RaiseLocalEvent(wreck, ref check);
            Assert.That(check.Cancelled, Is.True);
            claims.UnclaimGrid((second, otherFlag));
            check = new TryCancelGC();
            em.EventBus.RaiseLocalEvent(wreck, ref check);
            Assert.That(check.Cancelled, Is.False);

            em.EnsureComponent<LoadedChunkComponent>(next);
            Assert.That(newPlacer.OwnedDebris.Values, Does.Contain(wreck));
            var keep = new HashSet<EntityUid>();
            foreach (var debris in newPlacer.OwnedDebris.Values)
            {
                if (debris is { } uid && uid != wreck)
                    keep.Add(uid);
            }
            Assert.That(keep, Is.Not.Empty);
            var placer = server.System<DebrisFeaturePlacerSystem>();
            Assert.That(placer.TryRespawnDebris((next, newPlacer, em.GetComponent<WorldChunkComponent>(next)),
                keep, 0.000001f), Is.False);
            Assert.That(em.EntityExists(wreck), Is.False);
            Assert.That(newPlacer.OwnedDebris.Values, Is.EquivalentTo(keep));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ClaimedSplitGridSurvivesParentAndPendingCollection()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var claims = server.System<GridClaimerSystem>();
            var parent = em.SpawnEntity(null, new EntityCoordinates(map.MapUid, 10, 10));
            var other = em.SpawnEntity(null, new EntityCoordinates(map.MapUid, 20, 10));
            em.EnsureComponent<LinkedLifecycleGridParentComponent>(parent);
            var split = new GridSplitEvent([map.Grid, other], parent);
            em.EventBus.RaiseLocalEvent(parent, ref split);
            Assert.That(em.HasComponent<LinkedLifecycleGridChildComponent>(map.Grid), Is.True);

            var device = em.SpawnEntity(null, map.GridCoords);
            var flag = em.EnsureComponent<GridClaimerComponent>(device);
            claims.ClaimGrid(map.Grid, (device, flag));
            em.DeleteEntity(parent);
            Assert.That(em.EntityExists(other), Is.False);
            Assert.That(em.EntityExists(map.Grid), Is.True);
            Assert.That(em.HasComponent<LinkedLifecycleGridChildComponent>(map.Grid), Is.False);

            var check = new TryCancelGC();
            em.EventBus.RaiseLocalEvent(map.Grid, ref check);
            Assert.That(check.Cancelled, Is.True);
            claims.UnclaimGrid((device, flag));
            check = new TryCancelGC();
            em.EventBus.RaiseLocalEvent(map.Grid, ref check);
            Assert.That(check.Cancelled, Is.False);
        });
        await pair.CleanReturnAsync();
    }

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
            rule = ticker.AddGameRule("SCMTestBluespaceCleanupRule");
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
    // SCM-end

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
            var rule = ticker.AddGameRule("SCMTestBluespaceCleanupRule");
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
