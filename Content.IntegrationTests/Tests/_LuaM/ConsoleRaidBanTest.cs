using System.Linq;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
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

    public enum Access { Player, Host, DeAdmin, DatabaseOnly, Suspended }

    [TestCase(Access.Player, false)]
    [TestCase(Access.Host, true)]
    [TestCase(Access.DeAdmin, true)]
    [TestCase(Access.DatabaseOnly, true)]
    [TestCase(Access.Suspended, false)]
    public async Task RemoteSubmissionBansOnlyNonAdmins(Access access, bool exempt)
    {
        var staff = access is Access.Host or Access.DeAdmin;
        var deAdmin = access == Access.DeAdmin;
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (server, client) = pair;
        var players = server.ResolveDependency<IPlayerManager>();
        var database = server.ResolveDependency<IServerDbManager>();
        var console = client.ResolveDependency<IConsoleHost>();
        var net = client.ResolveDependency<IClientNetManager>();
        var sender = players.Sessions.Single();
        var admins = server.ResolveDependency<IAdminManager>();
        await server.WaitPost(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.ConsoleLoginLocal, false);
            if (staff)
                admins.PromoteHost(sender);
            else
                admins.ReloadAdmin(sender);
        });
        await pair.RunTicksSync(5);
        if (deAdmin)
            await server.WaitPost(() => admins.DeAdmin(sender));
        Assert.That(admins.IsAdmin(sender, includeDeAdmin: true), Is.EqualTo(staff));
        Assert.That(admins.IsAdmin(sender), Is.EqualTo(staff && !deAdmin));
        var userId = sender.UserId;
        // Leave the session cache empty to cover commands arriving before admin data loads.
        if (access is Access.DatabaseOnly or Access.Suspended)
        {
            await database.AddAdminAsync(new Content.Server.Database.Admin
            {
                UserId = userId.UserId,
                Suspended = access == Access.Suspended,
                Flags = new(),
            });
        }

        var address = sender.Channel.RemoteEndPoint.Address;
        var text = string.Join(' ', Enumerable.Repeat("explain", 10)).PadRight(4097);
        await client.WaitPost(() => console.RemoteExecuteCommand(null, text));
        await pair.RunTicksSync(10);

        Assert.That(net.IsConnected, Is.EqualTo(exempt));
        var bans = await database.GetServerBansAsync(null, userId, null, null, includeUnbanned: false);
        if (exempt)
        {
            Assert.That(bans, Is.Empty);
            await pair.CleanReturnAsync();
            return;
        }

        Assert.That(bans, Has.Count.EqualTo(1));
        var ban = bans.Single();
        Assert.That(ban.UserId, Is.EqualTo(userId));
        Assert.That(ban.Reason, Is.EqualTo(BanManager.RaidBanReason));
        Assert.That(ban.ExpirationTime, Is.Null);
        Assert.That(ban.BanningAdmin, Is.Null);
        Assert.That(ban.Address, Is.Null);
        Assert.That(ban.HWId, Is.Null);
        Assert.That(await database.GetServerBansAsync(address, new NetUserId(Guid.NewGuid()), null, null), Is.Empty);
        await pair.CleanReturnAsync();
    }
}
