using Content.Goobstation.Shared.Fishing.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class FishingSpotCleanupTest
{
    [Test]
    public async Task DeletingOrphanedLureFreesSpot()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        EntityUid spot = default;
        await server.WaitAssertion(() =>
        {
            var position = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            spot = entities.SpawnEntity("FishingSpotWater", position);
            var lure = entities.SpawnEntity("FishingLure", position);
            var active = entities.EnsureComponent<ActiveFishingSpotComponent>(spot);
            active.AttachedFishingLure = lure;
            active.IsActive = true;
            entities.GetComponent<FishingLureComponent>(lure).AttachedEntity = spot;

            entities.DeleteEntity(lure);
            Assert.That(active.AttachedFishingLure, Is.Null);
        });
        await server.WaitRunTicks(1);
        await server.WaitAssertion(() => Assert.That(entities.HasComponent<ActiveFishingSpotComponent>(spot), Is.False));
        await pair.CleanReturnAsync();
    }
}
