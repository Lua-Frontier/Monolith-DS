using System.Linq;
using Content.Server.Administration.Managers;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Moq;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class SCMForceAdminCommandTest
{
    [Test]
    public async Task ToggleRequiresPermissionsAndExistingAdmin()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var player = server.ResolveDependency<IPlayerManager>().Sessions.Single();
        var admins = (AdminManager) server.ResolveDependency<IAdminManager>();
        var console = server.ResolveDependency<IConsoleHost>();
        await server.WaitPost(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.ConsoleLoginLocal, false);
            admins.ReloadAdmin(player);
        });
        await pair.RunTicksSync(5);
        await server.WaitPost(() =>
        {
            var shell = new Mock<IConsoleShell>();
            console.AvailableCommands["forcereadmin"].Execute(shell.Object, player.Name, [player.Name]);
            shell.Verify(x => x.WriteError(It.IsAny<string>()), Times.Once);
            Assert.That(admins.IsAdmin(player, includeDeAdmin: true), Is.False);
            admins.PromoteHost(player);
        });
        await pair.RunTicksSync(5);
        await server.WaitPost(() =>
        {
            var data = admins.GetAdminData(player)!;
            data.Flags = AdminFlags.Admin;
            Assert.That(admins.CanCommand(player, "forcedeadmin"), Is.False);
            Assert.That(admins.CanCommand(player, "forcereadmin"), Is.False);
            data.Flags = AdminFlags.Permissions;
            Assert.That(admins.CanCommand(player, "forcedeadmin"), Is.True);
            Assert.That(admins.CanCommand(player, "forcereadmin"), Is.True);

            var timing = server.ResolveDependency<IGameTiming>();
            var before = timing.RealTime;
            console.ExecuteCommand($"forcedeadmin {player.Name}");
            var after = timing.RealTime;
            Assert.That(admins.GetReAdminDelay(player.UserId, before + TimeSpan.FromSeconds(299)), Is.GreaterThan(TimeSpan.Zero));
            Assert.That(admins.GetReAdminDelay(player.UserId, after + TimeSpan.FromMinutes(5)), Is.EqualTo(TimeSpan.Zero));
            console.ExecuteCommand(player, "readmin");
            Assert.That(admins.IsAdmin(player), Is.False);
            Assert.That(admins.IsAdmin(player, includeDeAdmin: true), Is.True);
            console.ExecuteCommand($"forcereadmin {player.Name}");
            Assert.That(admins.IsAdmin(player), Is.True);
            Assert.That(data.Flags, Is.EqualTo(AdminFlags.Permissions));

            console.ExecuteCommand(player, "deadmin");
            Assert.That(admins.IsAdmin(player), Is.False);
            console.ExecuteCommand(player, "readmin");
            Assert.That(admins.IsAdmin(player), Is.True);

            console.ExecuteCommand($"forcedeadmin {player.Name}");
            admins.ReloadAdmin(player);
        });
        await pair.RunTicksSync(5);
        await server.WaitPost(() =>
        {
            Assert.That(admins.IsAdmin(player), Is.False);
            Assert.That(admins.IsAdmin(player, includeDeAdmin: true), Is.True);
            console.ExecuteCommand($"forcereadmin {player.Name}");
            Assert.That(admins.IsAdmin(player), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
