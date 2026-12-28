using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._FarHorizons.StarSystem;
using Content.Server._WG.Planets;
using Content.Shared.Cargo.Prototypes;
using Content.Shared.Lathe;
using Content.Shared.Maps; // SCM
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Preferences;
using Content.Shared.Research.Prototypes;
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Content.Shared._SCM.CCVar;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.GroundCover;
using Content.Shared._WG.PlanetCities; // SCM
using Content.Shared._WG.Planets;
using Content.Shared._WG.WolfWeather;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM;

// -- Миры включаются cvar'ами без правки кода: scm.planet_networks — Fervidus, Merak и Thrascias, scm.planet_verda и
// -- scm.planet_neris включают свои планеты отдельно. Без scm.zlevels_grid_networks миров нет, выключенный мир остаётся в секторе декорацией
[TestFixture]
[TestOf(typeof(WGPlanetNetworkSystem))]
public sealed class PlanetsSwitchedOffTest
{
    private static readonly ProtoId<CargoProductPrototype> Timepiece = "WGPlanetTimepiece";
    private static readonly ProtoId<WGPlanetSurfacePrototype> VerdaSurface = "WGSurfaceVerda"; // SCM
    private static readonly ProtoId<WGFixedCityPrototype> VerdanskCity = "WGCityVerdansk"; // SCM

    private static readonly string[] AllWorlds = { "Fervidus", "Merak", "Верда", "Aerumna", "Thrascias", "Neris" }; // SCM

    [TestCase(false, false, false)]
    [TestCase(false, true, true)]
    [TestCase(true, false, false)]
    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, true, true)]
    [TestCase(false, false, true, true)]
    [TestCase(false, false, false, true)]
    [TestCase(false, true, true, true)]
    public async Task SectorAndEquipmentFollowTheSwitches(bool networks, bool verda, bool gridNetworks, bool neris = false)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var enabled = (networks || verda || neris) && gridNetworks;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.PlanetNetworks, networks);
            server.CfgMan.SetCVar(SCMCVars.PlanetVerda, verda);
            server.CfgMan.SetCVar(SCMCVars.PlanetNeris, neris);
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, gridNetworks);
            var registry = server.System<WGPlanetRegistrySystem>();
            var stars = server.System<StarSystemMapSystem>();
            var layout = registry.SectorLayout("SystemKyphrus");
            var system = stars.BuildPlanetarySystem(layout);
            if (!enabled)
            {
                var sector = server.EntMan.EnsureComponent<StarSystemMapComponent>(map.MapUid);
                stars.SetSystem((map.MapUid, sector), "SystemKyphrus");
                Assert.That(sector.System, Is.EqualTo(layout));
                system = sector.StarSystem;
                Assert.That(server.EntMan.Count<WGSectorPlanetComponent>(), Is.Zero);
            }

            if (enabled)
            {
                // Every body stays in the sector; only the switched-on ones get a surface, the rest are decorations.
                Assert.That(system.Planets.Select(planet => planet.Name), Is.EqualTo(AllWorlds));
                Assert.That(system.Planets[2].Position.Length(), Is.EqualTo(11500).Within(0.1));
                Assert.That(system.Planets[4].Position.Length(), Is.EqualTo(14500).Within(0.1));

                var built = new List<string>();
                foreach (var entry in server.ProtoMan.Index<StarSystemPrototype>(layout).Planets)
                {
                    var surface = server.ProtoMan.EnumeratePrototypes<WGPlanetSurfacePrototype>()
                        .FirstOrDefault(s => s.PlanetType == entry.Planet);
                    if (surface != null && PlanetCVars.SurfaceEnabled(server.CfgMan, surface))
                        built.Add(entry.Name ?? server.ProtoMan.Index(entry.Planet).Name);
                }

                var expected = new List<string>();
                if (networks)
                    expected.AddRange(new[] { "Fervidus", "Merak", "Thrascias" });
                if (verda)
                    expected.Add("Верда"); // SCM
                if (neris)
                    expected.Add("Neris");
                Assert.That(built, Is.EquivalentTo(expected));
            }
            else
            {
                Assert.That(system.Planets, Has.Count.EqualTo(5));
                Assert.That(system.Planets[2].Name, Is.EqualTo("Asclepiu"));
                Assert.That(system.Planets[2].Position.Length(), Is.EqualTo(12800).Within(0.1));
                Assert.That(system.Planets[3].Position.Length(), Is.EqualTo(17500).Within(0.1));
                Assert.That(system.Planets[4].Position.Length(), Is.EqualTo(27500).Within(0.1));
            }

            var recipes = new HashSet<ProtoId<LatheRecipePrototype>>();
            server.System<SharedLatheSystem>().AddRecipesFromPacks(recipes, ["WGPlanetStatic", "EngineeringBoardsStatic", "ToolsStatic"]);
            Assert.That(recipes.Contains("WGParachute"), Is.EqualTo(enabled));
            Assert.That(recipes.Contains("WGLandingThrusterKit"), Is.EqualTo(enabled));
            Assert.That(recipes.Contains("WGWeatherForecastComputerCircuitboard"), Is.EqualTo(enabled));
            Assert.That(recipes.Contains("WGBilgePumpMachineCircuitboard"), Is.EqualTo(enabled && neris)); // SCM
            Assert.That(recipes.Contains("Shovel"), Is.EqualTo(enabled));
            Assert.That(recipes.Contains("Wrench"), Is.True);

            Assert.That(server.ProtoMan.Index(Timepiece).Available(server.CfgMan), Is.EqualTo(enabled));
            server.System<SharedWolfWeatherSystem>().SetWeather(map.MapUid, "WGRainLight", null, 1);
            var deps = server.ResolveDependency<IEntitySystemManager>().DependencyCollection;
            var role = new RoleLoadout("JobContractor");
            var profile = HumanoidCharacterProfile.DefaultWithSpecies();
            Assert.That(role.IsHidden(profile, null, "WGPlanetTimepiece", deps), Is.EqualTo(!enabled));
            Assert.That(role.IsValid(profile, null, "WGPlanetTimepiece", deps, out _), Is.EqualTo(enabled));
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() => Assert.That(server.EntMan.HasComponent<WGGroundWeatherComponent>(map.MapUid),
            Is.EqualTo(enabled)));
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public async Task VerdanskStationAndBothPlanetNamesResolveOnVerda()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var city = server.ProtoMan.Index(VerdanskCity);
            Assert.That(city.Surface, Is.EqualTo(VerdaSurface));
            var source = server.ProtoMan.Index<GameMapPrototype>(city.GameMap);
            Assert.That(source.Stations.ContainsKey(city.Station), Is.True);

            var registry = server.System<WGPlanetRegistrySystem>();
            var body = server.EntMan.SpawnEntity(null, map.GridCoords);
            server.System<MetaDataSystem>().SetEntityName(body, "Верда");
            registry.ApplySurface(body, server.ProtoMan.Index(city.Surface));
            foreach (var name in new[] { "Верда", "Verda" })
            {
                Assert.That(registry.TryGetPlanetByName(name, out var found), Is.True);
                Assert.That(found.Owner, Is.EqualTo(body));
            }
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task NoWorldsUnlessBothCVarsAreOn()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var cfg = server.CfgMan;
        var proto = server.ResolveDependency<IPrototypeManager>();
        var networks = server.System<WGPlanetNetworkSystem>();

        await server.WaitAssertion(() =>
        {
            Assert.That(cfg.GetCVar(SCMCVars.PlanetNetworks), Is.False);
            Assert.That(cfg.GetCVar(SCMCVars.ZLevelsGridNetworks), Is.False);

            var surface = proto.Index(VerdaSurface); // SCM
            Assert.That(networks.BuildNetwork(surface, Vector2.Zero, "Верда", null), Is.Null); // SCM

            cfg.SetCVar(SCMCVars.PlanetVerda, true);
            Assert.That(networks.BuildNetwork(surface, Vector2.Zero, "Верда", null), Is.Null); // SCM

            cfg.SetCVar(SCMCVars.PlanetVerda, false);
            cfg.SetCVar(SCMCVars.PlanetNeris, true);
            cfg.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            Assert.That(networks.BuildNetwork(surface, Vector2.Zero, "Верда", null), Is.Null); // SCM
            Assert.That(server.EntMan.Count<WGPlanetNetworkComponent>(), Is.Zero);
        });

        await pair.CleanReturnAsync();
    }
}
