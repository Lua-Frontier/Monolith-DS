using System.Collections.Generic;
using System.Linq;
// SCM-start
using Content.Server._SCM.Research;
using Content.Server.Research.Disk;
using Robust.Shared.Map;
using Robust.Shared.Maths;
// SCM-end
using Content.Shared.Lathe;
using Content.Shared.Research.Prototypes;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Content.Shared.Research.TechnologyDisk.Components;
using Content.Shared.Research.Components;

namespace Content.IntegrationTests.Tests;

[TestFixture]
public sealed class ResearchTest
{
    // SCM-start
    [Test]
    public async Task OverlappingServerMagnetsCreditDiskOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            ResearchServerComponent SpawnServer(int x)
            {
                server.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, 0), map.Tile.Tile);
                var uid = em.SpawnEntity("ResearchAndDevelopmentServer", new EntityCoordinates(map.Grid, x + 0.5f, 0.5f));
                var magnet = em.GetComponent<ResearchServerMagnetComponent>(uid);
                magnet.MagnetEnabled = true;
                magnet.DisableAt = server.Timing.CurTime + magnet.ActiveDuration;
                return em.GetComponent<ResearchServerComponent>(uid);
            }

            var left = SpawnServer(-1);
            var right = SpawnServer(1);
            var disk = em.SpawnEntity("ResearchDisk", new EntityCoordinates(map.Grid, 0.5f, 0.5f));
            var points = em.GetComponent<ResearchDiskComponent>(disk).Points;
            var before = left.Points + right.Points;

            server.System<ResearchServerMagnetSystem>().Update(0f);

            Assert.That(em.IsQueuedForDeletion(disk), Is.True);
            Assert.That(left.Points + right.Points - before, Is.EqualTo(points));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task DisciplineValidTierPrerequesitesTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var protoManager = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            var allTechs = protoManager.EnumeratePrototypes<TechnologyPrototype>().ToList();

            Assert.Multiple(() =>
            {
                foreach (var discipline in protoManager.EnumeratePrototypes<TechDisciplinePrototype>())
                {
                    foreach (var tech in allTechs)
                    {
                        if (tech.Discipline != discipline.ID)
                            continue;

                        // we ignore these, anyways
                        if (tech.Tier == 1)
                            continue;

                        Assert.That(tech.Tier, Is.GreaterThan(0), $"Technology {tech} has invalid tier {tech.Tier}.");
                        Assert.That(discipline.TierPrerequisites.ContainsKey(tech.Tier),
                            $"Discipline {discipline.ID} does not have a TierPrerequisites definition for tier {tech.Tier}");
                    }
                }
            });
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task AllTechPrintableTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var compFact = server.ResolveDependency<IComponentFactory>();

        var latheSys = entMan.System<SharedLatheSystem>();

        await server.WaitAssertion(() =>
        {
            var allEnts = protoManager.EnumeratePrototypes<EntityPrototype>();
            var latheTechs = new HashSet<ProtoId<LatheRecipePrototype>>();
            foreach (var proto in allEnts)
            {
                if (proto.Abstract)
                    continue;

                if (pair.IsTestPrototype(proto))
                    continue;

                if (!proto.TryComp<LatheComponent>(out var lathe, compFact))
                    continue;

                latheSys.AddRecipesFromPacks(latheTechs, lathe.DynamicPacks);

                if (proto.TryComp<EmagLatheRecipesComponent>(out var emag, compFact))
                    latheSys.AddRecipesFromPacks(latheTechs, emag.EmagDynamicPacks);
            }

            Assert.Multiple(() =>
            {
                // check that every recipe a tech adds can be made on some lathe
                var unlockedTechs = new HashSet<ProtoId<LatheRecipePrototype>>();
                foreach (var tech in protoManager.EnumeratePrototypes<TechnologyPrototype>())
                {
                    unlockedTechs.UnionWith(tech.RecipeUnlocks);
                    foreach (var recipe in tech.RecipeUnlocks)
                    {
                        Assert.That(latheTechs, Does.Contain(recipe), $"Recipe '{recipe}' from tech '{tech.ID}' cannot be unlocked on any lathes.");
                    }
                }
                // Mono: Tech Disk Check.
                var techDiskRecipes = new HashSet<ProtoId<LatheRecipePrototype>>();
                foreach (var proto in allEnts)
                {
                    if (proto.Abstract)
                        continue;

                    if (pair.IsTestPrototype(proto))
                        continue;

                    if (proto.TryComp<TechnologyDiskComponent>(out var techDisk, compFact) && techDisk.Recipes != null)
                        techDiskRecipes.UnionWith(techDisk.Recipes);

                    if (proto.TryComp<BlueprintComponent>(out var blueprint, compFact) && blueprint.ProvidedRecipes != null)
                        techDiskRecipes.UnionWith(blueprint.ProvidedRecipes);

                }

                unlockedTechs.UnionWith(techDiskRecipes);
                // now check that every dynamic recipe a lathe lists can be unlocked
                // mono: or has a tech disk recipe or blueprint recipe
                foreach (var recipe in latheTechs)
                {
                    Assert.That(unlockedTechs, Does.Contain(recipe), $"Recipe '{recipe}' is dynamic on a lathe but cannot be unlocked by research, tech disk, or blueprint.");
                }
            });
        });

        await pair.CleanReturnAsync();
    }
}
