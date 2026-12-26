#nullable enable
using System;
using Content.Shared._Goobstation.Autosurgeon;
using Content.Shared._Mono.Traits.Physical;
using Content.Shared.Buckle;
using Content.Shared.Item.ItemToggle;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._SCM;

/// <summary>Platelet factories are not for IPCs, neither as a trait nor from an autosurgeon.</summary>
[TestFixture]
[TestOf(typeof(AutoSurgeonSystem))]
public sealed class AutosurgeonSpeciesTest
{
    [Test]
    public async Task IpcCantGetPlateletFactories(
        [Values("AutosurgeonPlateletFactories", "AutosurgeonPlateletFactoriesMieyo", "AutosurgeonPlateletFactoriesPDV")] string surgeon,
        [Values("MobIPC", "MobHuman")] string patient,
        [Values] bool buckled)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid device = default, target = default;

        await server.WaitAssertion(() =>
        {
            device = em.SpawnEntity(surgeon, map.GridCoords);
            target = em.SpawnEntity(patient, map.GridCoords);
            em.GetComponent<AutoSurgeonComponent>(device).DoAfterTime = TimeSpan.FromSeconds(0.1);

            // Whoever is buckled is operated on, no matter who turns it on.
            var user = target;
            if (buckled)
            {
                user = em.SpawnEntity(patient == "MobIPC" ? "MobHuman" : "MobIPC", map.GridCoords);
                Assert.That(server.System<SharedBuckleSystem>().TryBuckle(target, user, device));
            }

            server.System<ItemToggleSystem>().TryActivate(device, user);
        });
        await pair.RunTicksSync(30);

        await server.WaitAssertion(() =>
        {
            var allowed = patient == "MobHuman";
            Assert.Multiple(() =>
            {
                Assert.That(em.HasComponent<PlateletFactoriesComponent>(target), Is.EqualTo(allowed));
                Assert.That(em.GetComponent<AutoSurgeonComponent>(device).Used, Is.EqualTo(allowed), "A refused autosurgeon must not be used up.");
            });
        });
        await pair.CleanReturnAsync();
    }
}
