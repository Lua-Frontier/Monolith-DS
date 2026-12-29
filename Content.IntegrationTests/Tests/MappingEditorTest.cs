using Content.Client.Gameplay;
using Content.Client.Mapping;
// SCM-start
using Content.Server.Administration.Managers;
using Content.Server.Sandbox;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Placement;
// SCM-end
using Robust.Client.State;

namespace Content.IntegrationTests.Tests;

[TestFixture]
public sealed class MappingEditorTest
{
    // SCM-start
    [Test]
    public async Task PlacementRequiresSandboxOrSpawnPermission()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var player = pair.Player!;
        var admins = server.ResolveDependency<IAdminManager>();
        var sandbox = server.System<SandboxSystem>();

        void CheckRequests(bool allowed)
        {
            foreach (var type in Enum.GetValues<PlacementRequestType>())
            {
                var request = new PlacementRequestAttemptEvent(player, type);
                server.EntMan.EventBus.RaiseEvent(EventSource.Local, ref request);
                Assert.That(request.Cancelled, Is.EqualTo(!allowed), type.ToString());
            }
        }

        await server.WaitPost(() =>
        {
            server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.ConsoleLoginLocal, false);
            admins.ReloadAdmin(player);
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() =>
        {
            CheckRequests(false);
            sandbox.IsSandboxEnabled = true;
            CheckRequests(true);
            sandbox.IsSandboxEnabled = false;
            CheckRequests(false);
            admins.PromoteHost(player);
        });
        await pair.RunTicksSync(5);
        await server.WaitAssertion(() => CheckRequests(true));
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task StopHardCodingWidgetsJesusChristTest()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings
        {
            Connected = true
        });
        var client = pair.Client;
        var state = client.ResolveDependency<IStateManager>();

        await client.WaitPost(() =>
        {
            Assert.DoesNotThrow(() =>
            {
                state.RequestStateChange<MappingState>();
            });
        });

        // arbitrary short time
        await client.WaitRunTicks(30);

        await client.WaitPost(() =>
        {
            Assert.DoesNotThrow(() =>
            {
                state.RequestStateChange<GameplayState>();
            });
        });

        await pair.CleanReturnAsync();
    }
}
