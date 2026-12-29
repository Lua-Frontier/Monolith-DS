#nullable enable // SCM
using System.Collections.Generic;
using System.Linq;
using Content.Server._SCM.Maps;
using Content.Shared._SCM.Performance;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class StagedMapInitTest
{
    [Test]
    public async Task GridIsMapInitializedOverSeveralTicks()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var maps = entMan.System<SharedMapSystem>();
        var staged = entMan.System<StagedMapInitSystem>();
        EntityUid map = default;
        // SCM-start
        var loader = entMan.System<MapLoaderSystem>();
        var path = new ResPath("/SharedMaps/_Mono/Shuttles/CivilianExp/pelican.yml");
        // SCM-end

        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(PerformanceCVars.MapInitBudgetMs, 0.001f);
            map = maps.CreateMap(out var mapId, runMapInit: false);
            Assert.That(loader.TryLoadGrid(mapId, path, out _), Is.True);
            staged.Queue(map);
        });

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(staged.IsPending(map));
            Assert.That(maps.IsPaused(map));
            Assert.That(OnMap(entMan, map).Any(m => m.EntityLifeStage < EntityLifeStage.MapInitialized));
        });

        for (var i = 0; i < 100 && staged.IsPending(map); i++)
        {
            await pair.RunTicksSync(50);
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(staged.IsPending(map), Is.False);
            Assert.That(maps.IsInitialized(map));
            Assert.That(maps.IsPaused(map), Is.False);
            Assert.That(OnMap(entMan, map).All(m => m.EntityLifeStage == EntityLifeStage.MapInitialized));
            server.CfgMan.SetCVar(PerformanceCVars.MapInitBudgetMs, PerformanceCVars.MapInitBudgetMs.DefaultValue);
            entMan.DeleteEntity(map);
        });

        await pair.CleanReturnAsync();
    }

    private static IEnumerable<MetaDataComponent> OnMap(IEntityManager entMan, EntityUid map)
    {
        var query = entMan.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
        var list = new List<MetaDataComponent>();
        while (query.MoveNext(out _, out var meta, out var xform))
        {
            if (xform.MapUid == map)
                list.Add(meta);
        }

        return list;
    }
}
