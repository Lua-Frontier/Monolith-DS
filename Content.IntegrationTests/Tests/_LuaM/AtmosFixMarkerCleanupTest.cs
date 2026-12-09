using Content.Server.Atmos.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class AtmosFixMarkerCleanupTest
{
    [Test]
    public async Task LoadedMarkersAreDeletedSpawnedOnesStay()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        EntityUid map = default;
        EntityUid grid = default;

        await server.WaitPost(() =>
        {
            map = entMan.System<SharedMapSystem>().CreateMap(out var mapId);
            Assert.That(entMan.System<MapLoaderSystem>().TryLoadGrid(mapId, new ResPath("/Maps/_NF/Shuttles/Scrap/canister.yml"), out var loaded));
            grid = loaded!.Value;
        });

        await pair.RunTicksSync(2);

        EntityUid spawned = default;
        await server.WaitPost(() =>
        {
            Assert.That(MarkersOn(entMan, grid), Is.Zero);
            spawned = entMan.SpawnEntity("AtmosFixBlockerMarker", new EntityCoordinates(grid, 0.5f, 0.5f));
        });

        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.EntityExists(spawned));
            entMan.DeleteEntity(map);
        });

        await pair.CleanReturnAsync();
    }

    private static int MarkersOn(IEntityManager entMan, EntityUid grid)
    {
        var count = 0;
        var query = entMan.AllEntityQueryEnumerator<AtmosFixMarkerComponent, TransformComponent>();
        while (query.MoveNext(out _, out var xform))
        {
            if (xform.GridUid == grid)
                count++;
        }

        return count;
    }
}
