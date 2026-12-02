using System.Linq;
using Content.Server.Store.Systems;
using Content.Shared.Mind;
using Content.Shared.Roles;
using Content.Shared.Store.Components;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

/// <summary>
/// The leaders' sets are listed at the faction requisition stations for the leaders only.
/// </summary>
[TestFixture]
public sealed class FactionLeaderSetsTest
{
    private static readonly (string Machine, string Listing, string[] Leaders, string Outsider)[] Cases =
    {
        ("VendingMachineTSFMCUplink", "UplinkSecurityColonelSet", new[] { "Sheriff", "Bailiff" }, "Deputy"),
        ("VendingMachinePDVUplink", "UplinkPirateCommanderSet", new[] { "PirateCaptain", "PirateFirstMate" }, "Pirate"),
    };

    [Test]
    public async Task LeaderSetsAtRequisitionStations()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var store = entities.System<StoreSystem>();
            var minds = entities.System<SharedMindSystem>();
            var roles = entities.System<SharedRoleSystem>();

            EntityUid Buyer(string job)
            {
                var mob = entities.SpawnEntity("MobHuman", map.GridCoords);
                var mind = minds.CreateMind(null);
                minds.TransferTo(mind, mob, createGhost: false);
                roles.MindAddJobRole(mind, silent: true, jobPrototype: job);
                return mob;
            }

            Assert.Multiple(() =>
            {
                foreach (var (machineId, listing, leaders, outsider) in Cases)
                {
                    var machine = entities.SpawnEntity(machineId, map.GridCoords);
                    var storeComp = entities.GetComponent<StoreComponent>(machine);

                    Assert.That(storeComp.FullListingsCatalog.Any(l => l.ID == listing), $"{machineId} has no {listing} in its catalog");

                    foreach (var job in leaders)
                    {
                        var listed = store.GetAvailableListings(Buyer(job), machine, storeComp).Select(l => l.ID).ToList();
                        Assert.That(listed, Does.Contain(listing), $"{job} doesn't see {listing} at {machineId}");
                    }

                    var other = store.GetAvailableListings(Buyer(outsider), machine, storeComp).Select(l => l.ID).ToList();
                    Assert.That(other, Does.Not.Contain(listing), $"{outsider} sees {listing} at {machineId}");
                }
            });
        });

        await pair.CleanReturnAsync();
    }
}
