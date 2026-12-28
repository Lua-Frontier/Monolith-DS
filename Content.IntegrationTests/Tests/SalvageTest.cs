using Content.Shared.CCVar;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Fulton; // SCM
using Robust.Shared.Configuration;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests;

[TestFixture]
public sealed class SalvageTest
{
    // SCM-start
    [Test]
    public async Task DeletingBeaconOnlyUnlinksItsFultons()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var beacon = entities.SpawnEntity("FultonBeacon", map.GridCoords);
            var other = entities.SpawnEntity("FultonBeacon", map.GridCoords);
            var first = entities.GetComponent<FultonComponent>(entities.SpawnEntity("Fulton", map.GridCoords));
            var second = entities.GetComponent<FultonComponent>(entities.SpawnEntity("Fulton", map.GridCoords));
            first.Beacon = beacon;
            second.Beacon = other;

            entities.DeleteEntity(beacon);
            Assert.That(first.Beacon, Is.Null);
            Assert.That(second.Beacon, Is.EqualTo(other));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    /// <summary>
    /// Asserts that all salvage maps have been saved as grids and are loadable.
    /// </summary>
    [Test]
    [Ignore("Not currently used by Frontier.")] // Frontier
    public async Task AllSalvageMapsLoadableTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entManager = server.ResolveDependency<IEntityManager>();
        var mapLoader = entManager.System<MapLoaderSystem>();
        var prototypeManager = server.ResolveDependency<IPrototypeManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var mapSystem = entManager.System<SharedMapSystem>();
        Assert.That(cfg.GetCVar(CCVars.GridFill), Is.False);

        await server.WaitPost(() =>
        {
            foreach (var salvage in prototypeManager.EnumeratePrototypes<SalvageMapPrototype>())
            {
                mapSystem.CreateMap(out var mapId);
                try
                {
                    Assert.That(mapLoader.TryLoadGrid(mapId, salvage.MapPath, out var grid));
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to load salvage map {salvage.ID}, was it saved as a map instead of a grid?", ex);
                }

                try
                {
                    mapSystem.DeleteMap(mapId);
                }
                catch (Exception ex)
                {
                    throw new Exception($"Failed to delete salvage map {salvage.ID}", ex);
                }
            }
        });
        await server.WaitRunTicks(1);

        await pair.CleanReturnAsync();
    }
}
