using System.Linq;
using Content.Server.Administration.Managers;
using Content.Server.Database;
using Robust.Server.Player;
using Robust.Shared.Console;
using Robust.Shared.Network;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class ConsoleRaidBanTest
{
    [Test]
    public void OnlyRepeatedCommandTokensMatch()
    {
        var nine = string.Join(' ', Enumerable.Repeat("explain", 9));
        var ten = nine + " explain";
        Assert.That(BanManager.IsExplainSpam(nine), Is.False);
        Assert.That(BanManager.IsExplainSpam(ten), Is.True);
        Assert.That(BanManager.IsExplainSpam("  EXPLAIN\t" + ten), Is.True);
        Assert.That(BanManager.IsExplainSpam(ten + "ed"), Is.False);
        Assert.That(BanManager.IsExplainSpam("say " + ten), Is.False);
        Assert.That(BanManager.IsExplainSpam("explain entities"), Is.False);
    }

    [Test]
    public async Task RemoteSubmissionBansOnlySenderBeforeLengthCheck()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (server, client) = pair;
        var players = server.ResolveDependency<IPlayerManager>();
        var database = server.ResolveDependency<IServerDbManager>();
        var console = client.ResolveDependency<IConsoleHost>();
        var net = client.ResolveDependency<IClientNetManager>();
        var sender = players.Sessions.Single();
        var userId = sender.UserId;
        var address = sender.Channel.RemoteEndPoint.Address;
        var text = string.Join(' ', Enumerable.Repeat("explain", 10)).PadRight(4097);
        await client.WaitPost(() => console.RemoteExecuteCommand(null, text));
        await pair.RunTicksSync(10);

        Assert.That(net.IsConnected, Is.False);
        var bans = await database.GetServerBansAsync(null, userId, null, null, includeUnbanned: false);
        Assert.That(bans, Has.Count.EqualTo(1));
        var ban = bans.Single();
        Assert.That(ban.UserId, Is.EqualTo(userId));
        Assert.That(ban.Reason, Is.EqualTo("П.0 Набег"));
        Assert.That(ban.ExpirationTime, Is.Null);
        Assert.That(ban.BanningAdmin, Is.Null);
        Assert.That(ban.Address, Is.Null);
        Assert.That(ban.HWId, Is.Null);
        Assert.That(await database.GetServerBansAsync(address, new NetUserId(Guid.NewGuid()), null, null), Is.Empty);
        await pair.CleanReturnAsync();
    }
}
