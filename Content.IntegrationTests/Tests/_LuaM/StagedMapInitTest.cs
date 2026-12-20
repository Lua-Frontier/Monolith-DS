#nullable enable // LuaM
using System.Collections.Generic;
using System.Linq;
using Content.Server._LuaM.Maps;
using Content.Shared._LuaM.Performance;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class StagedMapInitTest
{
    [TestCase(false)] // LuaM
    [TestCase(true)] // LuaM
    public async Task GridIsMapInitializedOverSeveralTicks(bool prepareFirst)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var profiler = server.ResolveDependency<Robust.Shared.Profiling.ProfManager>(); // LuaM
        var maps = entMan.System<SharedMapSystem>();
        var staged = entMan.System<StagedMapInitSystem>();
        EntityUid map = default;
        // LuaM-start
        var loader = entMan.System<MapLoaderSystem>();
        var path = new ResPath("/SharedMaps/_Mono/Shuttles/CivilianExp/pelican.yml");
        MapLoaderSystem.PreparedGrid? prepared = null;
        if (prepareFirst)
        {
            await server.WaitAssertion(() =>
            {
                server.CfgMan.SetCVar(Robust.Shared.CVars.ProfEnabled, true);
                Assert.That(loader.TryReadFile(path, out var data), Is.True);
                Assert.That(loader.TryPrepareGrid(data!, path.ToString(), out prepared), Is.True);
            });
            await pair.RunTicksSync(1);
        }
        // LuaM-end

        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(Robust.Shared.CVars.ProfEnabled, true); // LuaM
            server.CfgMan.SetCVar(PerformanceCVars.MapInitBudgetMs, 0.001f);
            map = maps.CreateMap(out var mapId, runMapInit: false);
            // LuaM-start
            if (prepareFirst)
                Assert.That(loader.TryFinishGrid(prepared!, mapId, out _), Is.True);
            else
                Assert.That(loader.TryLoadGrid(mapId, path, out _), Is.True);
            // LuaM-end
            staged.Queue(map);
        });

        await pair.RunTicksSync(2);
        await server.WaitAssertion(() =>
        {
            // LuaM-start
            foreach (var phase in new[] { "read", "process", "create", "merge", "set id", "transform", "start", "merged MapInit", "staged MapInit" })
                Assert.That(profiler.GetStringIdx($"Map load: {phase}"), Is.Not.Null, phase);
            // LuaM-end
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
