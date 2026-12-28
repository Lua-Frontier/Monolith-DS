// SCM-start
using System.Linq;
using Content.Client._SCM.Console;
using Robust.Client.Console;
using Robust.Shared.Utility;
// SCM-end
using Robust.Shared.Exceptions;

namespace Content.IntegrationTests.Tests
{
    [TestFixture]
    public sealed class StartTest
    {
        // SCM-start
        [Test]
        public async Task ClientErrorBufferKeepsLastFiftyWithSyncContext()
        {
            await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
            var client = pair.Client;
            await client.WaitAssertion(() =>
            {
                var console = client.ResolveDependency<IClientConsoleHost>();
                var errors = client.System<ConsoleErrorBufferSystem>();
                for (var i = 0; i < 51; i++)
                    console.AddFormattedLine(FormattedMessage.FromUnformatted($"[ERRO] test {i}"));
                console.AddFormattedLine(FormattedMessage.FromUnformatted("[INFO] ignored"));

                var recent = errors.GetLast(100);
                Assert.That(recent, Has.Count.EqualTo(50));
                Assert.That(recent[0], Does.EndWith("[ERRO] test 1"));
                Assert.That(recent[^1], Does.Match(@"Z #\d+ fullStates=[1-9]\d* lastFullTick=[1-9]\d*\]"));
                Assert.That(errors.GetLast(1).Single(), Does.EndWith("[ERRO] test 50"));
            });
            await pair.CleanReturnAsync();
        }
        // SCM-end

        /// <summary>
        ///     Test that the server, and client start, and stop.
        /// </summary>
        [Test]
        public async Task TestClientStart()
        {
            await using var pair = await PoolManager.GetServerClient();
            var client = pair.Client;
            Assert.That(client.IsAlive);
            await client.WaitRunTicks(5);
            Assert.That(client.IsAlive);
            var cRuntimeLog = client.ResolveDependency<IRuntimeLog>();
            Assert.That(cRuntimeLog.ExceptionCount, Is.EqualTo(0), "No exceptions must be logged on client.");
            await client.WaitIdleAsync();
            Assert.That(client.IsAlive);

            var server = pair.Server;
            Assert.That(server.IsAlive);
            var sRuntimeLog = server.ResolveDependency<IRuntimeLog>();
            Assert.That(sRuntimeLog.ExceptionCount, Is.EqualTo(0), "No exceptions must be logged on server.");
            await server.WaitIdleAsync();
            Assert.That(server.IsAlive);

            await pair.CleanReturnAsync();
        }
    }
}
