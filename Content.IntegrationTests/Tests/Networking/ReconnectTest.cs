using Content.Server._SCM.Captcha; // SCM
using Robust.Client; // SCM
using Robust.Client.Console;
using Robust.Shared.Configuration; // SCM
using Robust.Shared.Network;

namespace Content.IntegrationTests.Tests.Networking
{
    [TestFixture]
    public sealed class ReconnectTest
    {
        // SCM-start
        [Test]
        public async Task RequiredCaptchaBlocksLoginOnStockEngine()
        {
            await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
            var (server, client) = pair;
            var config = server.ResolveDependency<IConfigurationManager>();
            var net = client.ResolveDependency<IClientNetManager>();
            var game = client.ResolveDependency<IBaseClient>();
            string reason = null;
            await server.WaitPost(() =>
            {
                config.SetCVar(CaptchaCVars.Enabled, true);
                server.ResolveDependency<IServerNetManager>().Connecting += args =>
                {
                    reason = args.DenyReason;
                    return Task.CompletedTask;
                };
            });

            client.SetConnectTarget(server);
            await client.WaitPost(() => game.ConnectToServer("localhost", 1212));
            await pair.RunTicksSync(5);
            Assert.That(reason, Is.Not.Null.And.Not.Empty);
            Assert.That(net.IsConnected, Is.False);

            await server.WaitPost(() => config.SetCVar(CaptchaCVars.Enabled, false));
            await client.WaitPost(() => game.ConnectToServer("localhost", 1212));
            await pair.RunTicksSync(10);
            Assert.That(net.IsConnected, Is.True);
            await pair.CleanReturnAsync();
        }
        // SCM-end

        [Test]
        public async Task Test()
        {
            await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
            var server = pair.Server;
            var client = pair.Client;

            var host = client.ResolveDependency<IClientConsoleHost>();
            var netManager = client.ResolveDependency<IClientNetManager>();

            await client.WaitPost(() => host.ExecuteCommand("disconnect"));

            // Run some ticks for the disconnect to complete and such.
            await pair.RunTicksSync(5);

            await Task.WhenAll(client.WaitIdleAsync(), server.WaitIdleAsync());

            // Reconnect.
            client.SetConnectTarget(server);

            await client.WaitPost(() => netManager.ClientConnect(null, 0, null));

            // Run some ticks for the handshake to complete and such.
            await pair.RunTicksSync(10);

            await Task.WhenAll(client.WaitIdleAsync(), server.WaitIdleAsync());
            await pair.CleanReturnAsync();
        }
    }
}
