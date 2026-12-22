using System.Collections.Generic;
using System.Linq;
using System.Threading; // LuaM
using Content.Server.Administration.Logs;
using Content.Server.GameTicking;
using Content.Shared.Database;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Player;

namespace Content.IntegrationTests.Tests.Administration.Logs;

[TestFixture]
[TestOf(typeof(AdminLogSystem))]
public sealed class QueryTests
{
    // LuaM-start
    [Test]
    public async Task MissingAndCancelledRoundQueriesDoNotBlockTheNextRequest()
    {
        await using var pair = await PoolManager.GetServerClient(AddTests.LogTestSettings);
        var server = pair.Server;
        var logs = server.ResolveDependency<IAdminLogManager>();
        var id = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<GameTicker>().RoundId;

        Assert.That(await logs.GetAdminLogRound(int.MaxValue, default), Is.Null);
        var cancelled = new CancellationToken(canceled: true);
        Assert.CatchAsync<OperationCanceledException>(async () => await logs.GetAdminLogRound(id, cancelled));

        var result = await logs.GetAdminLogRound(id, default)
            ?? throw new AssertionException($"Missing current round {id}.");
        var round = await logs.Round(id);
        Assert.That(result.Players.Keys, Is.EquivalentTo(round.Players.Select(p => p.UserId)));
        Assert.That(result.Count, Is.EqualTo(await logs.CountLogs(id)));
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task QuerySingleLog()
    {
        await using var pair = await PoolManager.GetServerClient(AddTests.LogTestSettings);
        var server = pair.Server;

        var sSystems = server.ResolveDependency<IEntitySystemManager>();
        var sPlayers = server.ResolveDependency<IPlayerManager>();

        var sAdminLogSystem = server.ResolveDependency<IAdminLogManager>();
        var sGamerTicker = sSystems.GetEntitySystem<GameTicker>();

        var date = DateTime.UtcNow;
        var guid = Guid.NewGuid();

        ICommonSession player = default;

        await server.WaitPost(() =>
        {
            player = sPlayers.Sessions.First();

            sAdminLogSystem.Add(LogType.Unknown, $"{player.AttachedEntity:Entity} test log: {guid}");
        });

        var filter = new LogFilter
        {
            Round = sGamerTicker.RoundId,
            Search = guid.ToString(),
            Types = new HashSet<LogType> { LogType.Unknown },
            After = date,
            AnyPlayers = new[] { player.UserId.UserId }
        };

        await PoolManager.WaitUntil(server, async () =>
        {
            foreach (var _ in await sAdminLogSystem.All(filter))
            {
                return true;
            }

            return false;
        });

        await pair.CleanReturnAsync();
    }
}
