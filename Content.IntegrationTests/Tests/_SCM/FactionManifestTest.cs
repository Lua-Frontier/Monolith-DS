using Content.Client.CartridgeLoader.Cartridges;
using Content.Server._NF.CryoSleep;
using Content.Server._SCM.CrewManifest;
using Content.Shared.CartridgeLoader.Cartridges;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class FactionManifestTest
{
    [Test]
    public async Task SeparateSpawnsAndCryo()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var manifest = server.System<FactionManifestSystem>();
        var snapshot = new CrewManifestUiState();

        await server.WaitAssertion(() =>
        {
            EntityUid Spawn(string job)
            {
                var body = entities.SpawnEntity(null, map.GridCoords);
                entities.EnsureComponent<PlayerJobComponent>(body);
                manifest.Register(body, "Same Name", job);
                return body;
            }

            Assert.That(ManifestJobs.TryGetFaction("Mercenary", out _), Is.False);
            Spawn("VGCommander");
            Spawn("USSPCommissar");
            Assert.That(manifest.GetManifest(ManifestFaction.ViperGroup).Active, Has.Length.EqualTo(1));
            Assert.That(manifest.GetManifest(ManifestFaction.USSP).Active, Has.Length.EqualTo(1));

            var first = Spawn("Deputy");
            var pod = entities.SpawnEntity(null, map.GridCoords);
            entities.EventBus.RaiseLocalEvent(first, new CryosleepEnterEvent(pod, null));
            Assert.That(manifest.GetManifest(ManifestFaction.TSF).Active, Is.Empty);
            entities.EventBus.RaiseLocalEvent(first, new CryosleepWakeUpEvent(pod, null));
            Assert.That(manifest.GetManifest(ManifestFaction.TSF).Active, Has.Length.EqualTo(1));
            Assert.That(manifest.GetManifest(ManifestFaction.TSF).Cryo, Is.Empty);
            entities.EventBus.RaiseLocalEvent(first, new CryosleepEnterEvent(pod, null));
            entities.DeleteEntity(first);
            Spawn("Deputy");
            snapshot = manifest.GetManifest(ManifestFaction.TSF);
            Assert.That(snapshot.Active, Has.Length.EqualTo(1));
            Assert.That(snapshot.Cryo, Has.Length.EqualTo(1));
        });

        await pair.Client.WaitAssertion(() =>
        {
            var view = new CrewManifestUiFragment();
            view.UpdateState(snapshot);
            var active = view.FindControl<BoxContainer>("ActiveList");
            var cryo = view.FindControl<BoxContainer>("CryoList");
            var toggle = view.FindControl<Button>("CryoToggle");
            Assert.That(active.ChildCount, Is.EqualTo(1));
            Assert.That(cryo.ChildCount, Is.EqualTo(1));
            Assert.That(toggle.Visible, Is.True);
            Assert.That(cryo.Visible, Is.False);

            view.UpdateState(new CrewManifestUiState());
            Assert.That(view.FindControl<PanelContainer>("Offline").Visible, Is.True);
            Assert.That(view.FindControl<ScrollContainer>("Roster").Visible, Is.False);
            Assert.That(active.ChildCount, Is.Zero);
            Assert.That(cryo.ChildCount, Is.Zero);
            Assert.That(toggle.Visible, Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
