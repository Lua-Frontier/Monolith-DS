using Content.Server.Atmos;
// SCM-start
using Content.Server.Atmos.Components;
using Content.Shared.Atmos.Components;
// SCM-end
using Content.Server.Atmos.EntitySystems;
using Content.Shared.Atmos;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.Atmos
{
    [TestFixture]
    [TestOf(typeof(GasMixture))]
    public sealed class GasMixtureTest
    {
        // SCM-start
        [TestCase(true)]
        [TestCase(false)]
        public async Task GasAnalyzerStopsWhenEndpointDeleted(bool deleteUser)
        {
            await using var pair = await PoolManager.GetServerClient();
            var map = await pair.CreateTestMap();
            var entities = pair.Server.EntMan;
            EntityUid analyzer = default;
            await pair.Server.WaitPost(() =>
            {
                analyzer = entities.SpawnEntity("GasAnalyzer", map.GridCoords);
                var gas = entities.GetComponent<GasAnalyzerComponent>(analyzer);
                gas.Enabled = true;
                gas.User = entities.SpawnEntity(null, map.GridCoords);
                var target = entities.SpawnEntity(null, map.GridCoords);
                gas.Target = target;
                entities.EnsureComponent<ActiveGasAnalyzerComponent>(analyzer);
                entities.DeleteEntity(deleteUser ? gas.User : target);
            });

            await pair.RunTicksSync(2);
            await pair.Server.WaitAssertion(() =>
            {
                var gas = entities.GetComponent<GasAnalyzerComponent>(analyzer);
                Assert.That(gas.Target, Is.Null);
                Assert.That(gas.Enabled, Is.False);
                Assert.That(entities.HasComponent<ActiveGasAnalyzerComponent>(analyzer), Is.False);
            });
            await pair.CleanReturnAsync();
        }
        // SCM-end

        [Test]
        public async Task TestMerge()
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;

            var atmosphereSystem = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<AtmosphereSystem>();

            await server.WaitAssertion(() =>
            {
                var a = new GasMixture(10f);
                var b = new GasMixture(10f);

                a.AdjustMoles(Gas.Oxygen, 50);
                b.AdjustMoles(Gas.Nitrogen, 50);

                // a now has 50 moles of oxygen
                Assert.Multiple(() =>
                {
                    Assert.That(a.TotalMoles, Is.EqualTo(50));
                    Assert.That(a.GetMoles(Gas.Oxygen), Is.EqualTo(50));
                });

                // b now has 50 moles of nitrogen
                Assert.Multiple(() =>
                {
                    Assert.That(b.TotalMoles, Is.EqualTo(50));
                    Assert.That(b.GetMoles(Gas.Nitrogen), Is.EqualTo(50));
                });

                atmosphereSystem.Merge(b, a);

                // b now has its contents and the contents of a
                Assert.Multiple(() =>
                {
                    Assert.That(b.TotalMoles, Is.EqualTo(100));
                    Assert.That(b.GetMoles(Gas.Oxygen), Is.EqualTo(50));
                    Assert.That(b.GetMoles(Gas.Nitrogen), Is.EqualTo(50));
                });

                // a should be the same, however.
                Assert.Multiple(() =>
                {
                    Assert.That(a.TotalMoles, Is.EqualTo(50));
                    Assert.That(a.GetMoles(Gas.Oxygen), Is.EqualTo(50));
                });
            });

            await pair.CleanReturnAsync();
        }

        [Test]
        [TestCase(0.5f)]
        [TestCase(0.25f)]
        [TestCase(0.75f)]
        [TestCase(1f)]
        [TestCase(0f)]
        [TestCase(Atmospherics.BreathPercentage)]
        public async Task RemoveRatio(float ratio)
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;

            await server.WaitAssertion(() =>
            {
                var a = new GasMixture(10f);

                a.AdjustMoles(Gas.Oxygen, 100);
                a.AdjustMoles(Gas.Nitrogen, 100);

                var origTotal = a.TotalMoles;

                // we remove moles from the mixture with a ratio.
                var b = a.RemoveRatio(ratio);

                // check that the amount of moles in the original and the new mixture are correct.
                Assert.Multiple(() =>
                {
                    Assert.That(b.TotalMoles, Is.EqualTo(origTotal * ratio));
                    Assert.That(a.TotalMoles, Is.EqualTo(origTotal - b.TotalMoles));
                });

                Assert.Multiple(() =>
                {
                    Assert.That(b.GetMoles(Gas.Oxygen), Is.EqualTo(100 * ratio));
                    Assert.That(b.GetMoles(Gas.Nitrogen), Is.EqualTo(100 * ratio));
                });

                Assert.Multiple(() =>
                {
                    Assert.That(a.GetMoles(Gas.Oxygen), Is.EqualTo(100 - b.GetMoles(Gas.Oxygen)));
                    Assert.That(a.GetMoles(Gas.Nitrogen), Is.EqualTo(100 - b.GetMoles(Gas.Nitrogen)));
                });
            });

            await pair.CleanReturnAsync();
        }
    }
}
