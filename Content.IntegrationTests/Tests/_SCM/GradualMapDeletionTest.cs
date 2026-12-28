using System.Collections.Generic;
using System.Linq;
using Content.Server._SCM.Maps;
// SCM-start
using Content.Server._Mono.Cleanup;
using Content.Server.Tabletop;
using Content.Server.Tabletop.Components;
// SCM-end
using Content.Shared._SCM.Performance;
using Content.Shared.Ghost;
using Content.Shared.Mind;
using Content.Shared.Players;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class GradualMapDeletionTest
{
    // SCM-start
    [Test]
    public async Task TabletopReopensAfterItsMapIsDeleted()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        EntityUid board = default;
        NetEntity newCamera = default;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var tabletop = server.System<TabletopSystem>();
            var player = pair.Player!;
            var user = entities.SpawnEntity("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(player, user);
            board = entities.SpawnEntity("ChessBoard", map.GridCoords);
            var game = entities.GetComponent<TabletopGameComponent>(board);
            tabletop.OpenSessionFor(player, board);
            var first = tabletop.EnsureSession(game);
            var camera = first.Players[player].Camera;
            Assert.That(entities.EntityExists(camera));

            maps.DeleteMap(first.Position.MapId);
            Assert.That(entities.EntityExists(camera), Is.False);
            Assert.That(first.Players, Is.Empty);
            Assert.That(entities.HasComponent<TabletopGamerComponent>(user), Is.False);

            tabletop.OpenSessionFor(player, board);
            var second = tabletop.EnsureSession(game);
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(entities.HasComponent<CleanupImmuneComponent>(maps.GetMap(second.Position.MapId)));
            Assert.That(entities.GetComponent<TransformComponent>(second.Players[player].Camera).MapID,
                Is.EqualTo(second.Position.MapId));
            Assert.That(second.Entities, Is.Not.Empty);
            newCamera = entities.GetNetEntity(second.Players[player].Camera);
        });
        await pair.RunTicksSync(8);
        await pair.Client.WaitAssertion(() =>
        {
            var entities = pair.Client.EntMan;
            Assert.That(entities.HasComponent<EyeComponent>(entities.GetEntity(newCamera)), Is.True);
        });
        await server.WaitAssertion(() =>
        {
            var player = pair.Player!;
            var session = server.EntMan.GetComponent<TabletopGameComponent>(board).Session;
            Assert.That(session?.Players.ContainsKey(player), Is.True);
            server.System<TabletopSystem>().CloseSessionFor(player, board);
            server.PlayerMan.SetAttachedEntity(player, null);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task MapIsDeletedOverSeveralTicks()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            DummyTicker = false,
            Connected = true,
            Dirty = true,
        });
        var server = pair.Server;
        var entities = server.EntMan;
        var mapSystem = entities.System<SharedMapSystem>();
        var player = server.ResolveDependency<IPlayerManager>().Sessions.Single();
        var testMap = await pair.CreateTestMap();
        await pair.CreateTestMap();

        var map = testMap.MapUid;
        var children = new List<EntityUid>();
        EntityUid body = default;

        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(PerformanceCVars.MapDeletionBudgetMs, 0.001f);
            for (var i = 0; i < 200; i++)
            {
                children.Add(entities.SpawnEntity(null, new MapCoordinates(i, 50, testMap.MapId)));
            }

            body = entities.SpawnEntity(null, testMap.GridCoords);
            entities.System<SharedMindSystem>().TransferTo(player.ContentData()!.Mind!.Value, body);

            entities.System<GradualMapDeletionSystem>().QueueDelete(map);
            Assert.That(mapSystem.IsPaused(map));
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(map));
            Assert.That(children.Count(entities.EntityExists), Is.InRange(1, children.Count - 1));
            Assert.That(entities.EntityExists(body), Is.False);
            var ghost = player.AttachedEntity;
            Assert.That(entities.HasComponent<GhostComponent>(ghost));
            Assert.That(entities.GetComponent<TransformComponent>(ghost!.Value).MapID, Is.Not.EqualTo(testMap.MapId));
        });

        await pair.RunTicksSync(300);

        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(map), Is.False);
            Assert.That(children.Any(entities.EntityExists), Is.False);
            Assert.That(entities.EntityExists(body), Is.False);

            var ghost = player.AttachedEntity;
            Assert.That(entities.HasComponent<GhostComponent>(ghost));
            var mapId = entities.GetComponent<TransformComponent>(ghost!.Value).MapID;
            Assert.That(mapId, Is.Not.EqualTo(MapId.Nullspace));
            Assert.That(mapId, Is.Not.EqualTo(testMap.MapId));

            server.CfgMan.SetCVar(PerformanceCVars.MapDeletionBudgetMs, PerformanceCVars.MapDeletionBudgetMs.DefaultValue);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GridIsTakenApartOverSeveralTicks()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var testMap = await pair.CreateTestMap();

        var map = testMap.MapUid;
        var grid = testMap.Grid.Owner;
        var children = new List<EntityUid>();

        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(PerformanceCVars.MapDeletionBudgetMs, 0.001f);
            for (var i = 0; i < 200; i++)
            {
                children.Add(entities.SpawnEntity(null, new EntityCoordinates(grid, 0.5f, 0.5f)));
            }

            entities.System<GradualMapDeletionSystem>().QueueDelete(map);
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(grid));
            Assert.That(children.Count(entities.EntityExists), Is.InRange(1, children.Count - 1));
        });

        await pair.RunTicksSync(300);

        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(map), Is.False);
            Assert.That(entities.EntityExists(grid), Is.False);
            Assert.That(children.Any(entities.EntityExists), Is.False);

            server.CfgMan.SetCVar(PerformanceCVars.MapDeletionBudgetMs, PerformanceCVars.MapDeletionBudgetMs.DefaultValue);
        });

        await pair.CleanReturnAsync();
    }
}
