using System.Collections.Generic;
using System.Linq;
using System.Numerics;
// SCM-start
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server._WG.Planets.Bounds;
using Content.Server._WG.Planets.Flight;
using Content.Server.GameTicking;
using Content.Server.Parallax;
using Content.Shared.Parallax.Biomes;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared._WG.LandingGuide;
using Content.Shared._WG.Planets;
using Content.Shared.Maps;
using Content.Shared.Movement.Systems;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
// SCM-end
using Content.Server._CE.ZLevels.Core;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._SCM.CCVar;
using Content.Shared._SCM.Salvage;
using Content.Server.Salvage.Expeditions;
using Content.Server.Salvage.Expeditions.Structure;
using Content.Server.Shuttles.Components;
using Content.Server.Station.Systems;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Salvage.Expeditions.Modifiers;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class SalvageExpeditionTest
{
    [TestCase(true, 73015)]
    [TestCase(false, 73015)]
    [TestCase(true, 73020)] // NFMineshaft with solid timber supports.
    [TestCase(false, 73020)]
    [TestCase(true, 74014)] // NFMedSci had a radar blocking the basement doorway.
    [TestCase(true, 56156)] // SCM: four groups of dilos pick the same 3x5 basement room.
    public async Task ClaimFailureAndRetry(bool twoLevels, int seed)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var home = await pair.CreateTestMap();
        var grid = home.Grid.Owner;
        var maps = server.System<SharedMapSystem>();
        var station = EntityUid.Invalid;
        var console = EntityUid.Invalid;
        var mapCount = 0;
        var mission = new SalvageMissionParams
        {
            Index = 1,
            Seed = seed,
            Difficulty = DifficultyRating.Extreme,
            MissionType = SalvageMissionType.Destruction,
        };

        void Claim(ushort index) => em.EventBus.RaiseLocalEvent(console,
            (object) new ClaimSalvageMessage { UiKey = SalvageConsoleUiKey.Expedition, Index = index });

        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, twoLevels);
            station = em.SpawnEntity(null, MapCoordinates.Nullspace);
            em.EnsureComponent<StationDataComponent>(station);
            em.EnsureComponent<ShuttleComponent>(grid);
            server.System<StationSystem>().AddGridToStation(station, grid);
            var data = em.EnsureComponent<SalvageExpeditionDataComponent>(station);
            data.Missions[1] = mission;
            console = em.SpawnEntity("ComputerSalvageExpedition", new EntityCoordinates(grid, 0.5f, 0.5f));
            mapCount = maps.GetAllMapIds().Count;

            data.Cooldown = true;
            Claim(1);
            Assert.That(data.Claimed, Is.False);
            data.Cooldown = false;
            Claim(1);
            Assert.That(data.ActiveMission, Is.EqualTo(1));

            // A stale request from the home map must not consume the early return.
            data.CanFinish = true;
            em.EventBus.RaiseLocalEvent(console, (object) new FinishSalvageMessage { UiKey = SalvageConsoleUiKey.Expedition });
            Assert.That(data.CanFinish, Is.True);
            em.RemoveComponent<ShuttleComponent>(grid);
        });

        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            var data = em.GetComponent<SalvageExpeditionDataComponent>(station);
            Assert.That(data.ActiveMission, Is.Zero);
            Assert.That(data.CanFinish, Is.False);
            Assert.That(data.Cooldown, Is.False);
            Assert.That(em.HasComponent<FTLComponent>(grid), Is.False);
            Assert.That(maps.GetAllMapIds().Count, Is.EqualTo(mapCount));
            var rewards = server.System<SharedSalvageSystem>().GetMission(mission.MissionType, mission.Difficulty, mission.Seed).Rewards;
            var query = em.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out _, out var meta, out var xform))
            {
                if (xform.MapUid == home.MapUid && meta.EntityPrototype is { } proto)
                    Assert.That(rewards, Does.Not.Contain(proto.ID));
            }

            em.EnsureComponent<ShuttleComponent>(grid);
            data.Missions[2] = mission with { Index = 2 };
            Claim(2);
            Assert.That(data.ActiveMission, Is.EqualTo(2));
        });

        var launched = false;
        for (var i = 0; i < 200 && !launched; i++)
        {
            await server.WaitRunTicks(5);
            await server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<SalvageExpeditionDataComponent>(station).ActiveMission, Is.EqualTo(2));
                launched = em.HasComponent<FTLComponent>(grid);
            });
        }

        var map = EntityUid.Invalid;
        var lower = EntityUid.Invalid;
        var network = EntityUid.Invalid;
        await server.WaitAssertion(() =>
        {
            Assert.That(launched, Is.True);
            map = em.GetComponent<FTLComponent>(grid).TargetCoordinates.EntityId;
            var expedition = em.GetComponent<SalvageExpeditionComponent>(map);
            Assert.That(expedition.Station, Is.EqualTo(station));
            Assert.That(expedition.Shuttle, Is.EqualTo(grid));
            Assert.That(expedition.Completed, Is.False);
            var objectives = em.GetComponent<SalvageStructureExpeditionComponent>(map).Structures;
            Assert.That(objectives, Has.Count.EqualTo(9));
            Assert.That(objectives, Is.Unique);
            var targets = objectives.Select(uid => em.GetComponent<TransformComponent>(uid).MapUid).ToList();
            if (twoLevels)
            {
                lower = expedition.Basement!.Value;
                network = expedition.Network!.Value;
                var upperLevel = em.GetComponent<CEZMapComponent>(map);
                var lowerLevel = em.GetComponent<CEZMapComponent>(lower);
                Assert.That(upperLevel.NetworkUid, Is.EqualTo(network));
                Assert.That(lowerLevel.NetworkUid, Is.EqualTo(network));
                Assert.That(upperLevel.Depth, Is.Zero);
                Assert.That(lowerLevel.Depth, Is.EqualTo(-1));
                Assert.That(upperLevel.MapBelow, Is.EqualTo(lower));
                Assert.That(lowerLevel.MapAbove, Is.EqualTo(map));
                Assert.That(maps.IsPaused(map) && maps.IsPaused(lower), Is.True);
                Assert.That(em.HasComponent<SalvageExpeditionComponent>(lower), Is.False);
                Assert.That(em.HasComponent<FTLDestinationComponent>(lower), Is.False);
                Assert.That(targets.Count(uid => uid == map), Is.InRange(4, 5));
                Assert.That(targets.Count(uid => uid == lower), Is.EqualTo(9 - targets.Count(uid => uid == map)));
                var prototypes = server.ResolveDependency<IPrototypeManager>();
                var config = server.System<SharedSalvageSystem>().GetMission(mission.MissionType, mission.Difficulty, seed);
                var dungeon = prototypes.Index(prototypes.Index<SalvageDungeonModPrototype>(config.Dungeon).Proto);
                var features = dungeon.ExpeditionInterior!.Furnishings.Select(f => f.Feature.Id).ToHashSet();
                var furnished = new HashSet<EntityUid>();
                var basementDilos = new List<Vector2i>(); // SCM
                var entities = em.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
                while (entities.MoveNext(out _, out var meta, out var xform))
                {
                    if (xform.MapUid is not { } floor || (floor != map && floor != lower) ||
                        meta.EntityPrototype is not { } proto)
                        continue;

                    if (features.Contains(proto.ID))
                        furnished.Add(floor);
                    // SCM-start
                    if (floor == lower && proto.ID == "MobDinosaurDiloExpeditions")
                        basementDilos.Add(xform.LocalPosition.Floored());
                    // SCM-end
                    if (proto.ID != "AirlockGlassDungeon")
                        continue;

                    foreach (var objective in objectives)
                    {
                        var target = em.GetComponent<TransformComponent>(objective);
                        if (target.MapUid == floor)
                            Assert.That((xform.LocalPosition.Floored() - target.LocalPosition.Floored()).LengthSquared, Is.GreaterThan(1));
                    }
                }
                Assert.That(furnished, Is.EquivalentTo(new[] { map, lower }));
                // SCM-start
                if (seed == 56156)
                {
                    Assert.That(basementDilos, Has.Count.EqualTo(16));
                    Assert.That(basementDilos, Is.Unique);
                }
                // SCM-end

                var hud = em.GetComponent<ExpeditionHudComponent>(lower);
                Assert.That(hud.ObjectiveTotal, Is.EqualTo(9));
                Assert.That(hud.Surface, Is.EqualTo(map));
                Assert.That(hud.EndTime, Is.EqualTo(expedition.EndTime));
                var basement = em.GetComponent<SalvageExpeditionBasementComponent>(lower);
                Assert.That(basement.Surface, Is.EqualTo(map));
                Assert.That(basement.StairOpenings, Has.Count.EqualTo(2));
                foreach (var opening in basement.StairOpenings)
                {
                    var upperGrid = em.GetComponent<MapGridComponent>(map);
                    var lowerGrid = em.GetComponent<MapGridComponent>(lower);
                    Assert.That(maps.GetTileRef(map, upperGrid, opening).Tile.IsEmpty, Is.True);
                    Assert.That(maps.GetTileRef(lower, lowerGrid, opening).Tile.IsEmpty, Is.False);
                    var stairs = maps.GetAnchoredEntities(lower, lowerGrid, opening);
                    var sticky = false;
                    while (stairs.MoveNext(out var uid))
                    {
                        if (em.TryGetComponent<CEZLevelHighGroundComponent>(uid, out var step) && step.Stick)
                            sticky = true;
                    }
                    Assert.That(sticky, Is.True);
                }
            }
            else
            {
                Assert.That(expedition.Basement, Is.Null);
                Assert.That(expedition.Network, Is.Null);
                Assert.That(targets, Is.All.EqualTo(map));
            }

            em.RemoveComponent<FTLComponent>(grid);
            var data = em.GetComponent<SalvageExpeditionDataComponent>(station);
            Assert.That(data.Claimed || data.Cooldown || data.CanFinish, Is.False);
        });

        var removed = false;
        for (var i = 0; i < 200 && !removed; i++)
        {
            await server.WaitRunTicks(5);
            await server.WaitPost(() => removed = !em.EntityExists(map) && !em.EntityExists(lower) && !em.EntityExists(network));
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(removed, Is.True);
            Assert.That(em.GetComponent<TransformComponent>(grid).MapUid, Is.EqualTo(home.MapUid));
        });
        await pair.CleanReturnAsync();
    }

    // SCM-start
    [Test]
    public async Task OversizedHullCanOnlyMoveVertically()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var levels = server.System<CEZLevelsSystem>();
        var maps = server.System<SharedMapSystem>();
        var bounds = server.System<WGPlanetBoundsSystem>();
        var air = EntityUid.Invalid;
        Entity<MapGridComponent> hull = default;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            var surface = maps.CreateMap(out var id);
            air = maps.CreateMap(out _);
            foreach (var map in new[] { surface, air })
            {
                em.EnsureComponent<WGPlanetLayerComponent>(map);
                em.EnsureComponent<ExpeditionFlightZoneComponent>(map).Center = Vector2.Zero;
            }
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new Dictionary<EntityUid, int> { [surface] = 0, [air] = 1 }));

            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[PlanetFixture.FloorTile].TileId);
            hull = maps.CreateGridEntity(id);
            maps.SetTiles(hull, hull.Comp, Enumerable.Range(-50, 100).Select(y => (new Vector2i(0, y), floor)).ToList());
            em.EnsureComponent<ShuttleComponent>(hull);
            Assert.That(bounds.HullReach(hull), Is.GreaterThan(ExpeditionFlightZoneComponent.Radius));
            var physics = server.System<SharedPhysicsSystem>();
            physics.SetBodyType(hull, BodyType.Dynamic);
            physics.SetLinearVelocity(hull, new Vector2(10f, 0f));
            physics.SetAngularVelocity(hull, 1f);
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            var body = em.GetComponent<PhysicsComponent>(hull);
            Assert.That(bounds.HullCentre(hull).Length(), Is.LessThan(0.01f));
            Assert.That(body.LinearVelocity, Is.EqualTo(Vector2.Zero));
            Assert.That(body.AngularVelocity, Is.Zero);
            Assert.That(server.System<SharedTransformSystem>().GetWorldRotation(hull), Is.EqualTo(Angle.Zero));
            Assert.That(levels.TryEnterTransit(hull, startProgress: 0.9f, preferUpperGap: true));
            Assert.That(levels.TryExitTransit(hull));
            Assert.That(em.GetComponent<TransformComponent>(hull).MapUid, Is.EqualTo(air));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RectangularHullRetainsSupportAndSurvivesLostTransit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var xform = server.System<SharedTransformSystem>();
        var home = EntityUid.Invalid;
        var surface = EntityUid.Invalid;
        Entity<MapGridComponent> ship = default;
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            home = maps.CreateMap(out var id);
            typeof(GameTicker).GetProperty(nameof(GameTicker.DefaultMap))!.SetValue(server.System<GameTicker>(), id);
            surface = maps.CreateMap(out _);
            var sky = maps.CreateMap(out _);
            foreach (var map in new[] { surface, sky })
            {
                em.EnsureComponent<WGPlanetLayerComponent>(map);
                em.EnsureComponent<ExpeditionFlightZoneComponent>(map);
            }
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(),
                new Dictionary<EntityUid, int> { [surface] = 0, [sky] = 1 }));
            var terrain = em.EnsureComponent<MapGridComponent>(surface);
            em.EnsureComponent<BiomeComponent>(surface);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[PlanetFixture.FloorTile].TileId);
            ship = maps.CreateGridEntity(id);
            for (var x = -1; x <= 7; x++)
            for (var y = -1; y <= 3; y++)
            {
                maps.SetTile(surface, terrain, new Vector2i(x, y), floor);
                if (x is >= 0 and < 3 && y is >= 0 and < 3)
                    maps.SetTile(ship, ship.Comp, new Vector2i(x, y), floor);
            }
            em.EnsureComponent<ShuttleComponent>(ship);
            var mission = em.EnsureComponent<SalvageExpeditionComponent>(surface);
            mission.Shuttle = ship;
            mission.Airspace = sky;
            mission.EndTime = server.Timing.CurTime + TimeSpan.FromMinutes(10);
            mission.MissionParams = new SalvageMissionParams { MissionType = SalvageMissionType.Destruction };
            xform.SetCoordinates(ship, new EntityCoordinates(surface, Vector2.Zero));
            Assert.That(mission.CoveredGround, Has.Count.EqualTo(9));
            Assert.That(levels.WgCanOfferLiftoff(ship));
            Assert.That(levels.GetGroundGrip(ship), Is.Positive);
            xform.SetWorldPosition(ship, new Vector2(4, 0));
        });
        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            var terrain = em.GetComponent<MapGridComponent>(surface);
            Assert.That(maps.GetTileRef(surface, terrain, Vector2i.One).Tile.IsEmpty, Is.False);
            Assert.That(maps.GetTileRef(surface, terrain, new Vector2i(5, 1)).Tile.IsEmpty, Is.True);
            var rider = em.SpawnEntity(null, new EntityCoordinates(ship, 1.5f, 1.5f));
            Assert.That(levels.TryEnterTransit(ship, startProgress: 0.5f, preferUpperGap: true));
            var gap = em.GetComponent<TransformComponent>(ship).MapUid!.Value;
            Assert.That(em.HasComponent<CEZTransitMapComponent>(gap));
            em.DeleteEntity(gap);
            Assert.That(em.EntityExists(ship) && em.EntityExists(rider));
            Assert.That(em.GetComponent<TransformComponent>(ship).MapUid, Is.EqualTo(home));
            Assert.That(em.GetComponent<TransformComponent>(rider).GridUid, Is.EqualTo(ship.Owner));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("Arkalis")]
    [TestCase("Phoenix")]
    public async Task ExpeditionShuttleFlight(string vesselId)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var bounds = server.System<WGPlanetBoundsSystem>();
        var survey = server.System<WGLandingSurveySystem>();
        var transform = server.System<SharedTransformSystem>();
        var home = EntityUid.Invalid;
        var ship = EntityUid.Invalid;
        var console = EntityUid.Invalid;
        var station = EntityUid.Invalid;
        var pilot = EntityUid.Invalid;
        var surface = EntityUid.Invalid;
        var basement = EntityUid.Invalid;
        var air = EntityUid.Invalid;
        var network = EntityUid.Invalid;
        var center = Vector2.Zero;

        EntityUid? ShipMap() => em.GetComponent<TransformComponent>(ship).MapUid;
        SalvageExpeditionDataComponent Missions() => em.GetComponent<SalvageExpeditionDataComponent>(station);

        var firstLanding = new HashSet<Vector2i>();
        void CheckLanding(bool arrival)
        {
            var terrain = em.GetComponent<MapGridComponent>(surface);
            var hull = em.GetComponent<MapGridComponent>(ship);
            var biome = em.GetComponent<BiomeComponent>(surface);
            var biomes = server.System<BiomeSystem>();
            var deck = new HashSet<Vector2i>();
            if (arrival)
            {
                var tiles = maps.GetAllTiles(ship, hull);
                while (tiles.MoveNext(out var tile))
                    deck.Add(maps.WorldToTile(surface, terrain, maps.GridTileToWorldPos(ship, hull, tile.Value.GridIndices)));
                firstLanding.UnionWith(deck);
            }
            else
                survey.GetFootprint((ship, hull), (surface, terrain), deck);

            var border = new HashSet<Vector2i>();
            Assert.That(deck, Is.Not.Empty);
            foreach (var index in deck)
            {
                Assert.That(maps.GetTileRef(surface, terrain, index).Tile.IsEmpty, Is.True, $"Under deck {index}");
                for (var x = -1; x <= 1; x++)
                for (var y = -1; y <= 1; y++)
                    border.Add(index + new Vector2i(x, y));
            }
            border.ExceptWith(deck);
            Assert.That(border, Is.Not.Empty);
            foreach (var index in border)
            {
                Assert.That(biomes.TryGetBiomeTile(index, biome.Layers, biome.Seed, (Entity<MapGridComponent>?) null, out var natural));
                Assert.That(maps.GetTileRef(surface, terrain, index).Tile.TypeId, Is.EqualTo(natural!.Value.TypeId), $"Border {index}");
                Assert.That(biomes.WgIsPinned((surface, biome), index));
                var anchored = maps.GetAnchoredEntities(surface, terrain, index);
                Assert.That(anchored.MoveNext(out _), Is.False, $"Blocked border {index}");
            }
            if (arrival)
                Assert.That(biomes.WgIsPinned((surface, biome), (center + new Vector2(47, 0)).Floored()), Is.False);
        }

        async Task WaitUntil(string phase, Func<bool> done)
        {
            for (var i = 0; i < 650; i++)
            {
                await server.WaitRunTicks(5);
                var finished = false;
                await server.WaitAssertion(() =>
                {
                    // Keep the actual flight duration. A factory-fresh Phoenix needs time to start its power network.
                    if (em.TryGetComponent<FTLComponent>(ship, out var flight) && flight.State == FTLState.Cooldown)
                        flight.StateTime = new(server.Timing.CurTime - TimeSpan.FromSeconds(1), server.Timing.CurTime);
                    finished = done();
                });
                if (finished)
                    return;
            }

            await server.WaitAssertion(() =>
            {
                levels.WgTryGetLiftRatio(ship, out var ratio);
                levels.WgGetAtmospherePower(ship, out var demand, out _, out var shortfall);
                Assert.Fail($"{vesselId} timed out during {phase} on {ShipMap()}. Lift {ratio}, power {demand}, " +
                            $"short {shortfall}, displacement {bounds.HullCentre(ship) - center}.");
            });
        }

        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(SCMCVars.ZLevelsGridNetworks, true);
            home = maps.CreateMap(out var homeId);
            // Give the evacuation system a sector without starting an entire round.
            typeof(GameTicker).GetProperty(nameof(GameTicker.DefaultMap))!.SetValue(server.System<GameTicker>(), homeId);
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            var vessel = prototypes.Index<VesselPrototype>(vesselId);
            Assert.That(server.System<MapLoaderSystem>().TryLoadGrid(homeId, vessel.ShuttlePath, out var loaded));
            ship = loaded!.Value.Owner;
            var stations = server.System<StationSystem>();
            station = stations.InitializeNewStation(prototypes.Index<GameMapPrototype>(vesselId).Stations[vesselId], [ship]);
            var consoles = em.AllEntityQueryEnumerator<SalvageExpeditionConsoleComponent, TransformComponent>();
            while (consoles.MoveNext(out var uid, out _, out var xform))
            {
                if (xform.GridUid == ship)
                    console = uid;
            }

            Assert.That(stations.GetOwningStation(console), Is.EqualTo(station));
            Missions().Missions[1] = new SalvageMissionParams
            {
                Index = 1,
                Seed = 73015,
                Difficulty = DifficultyRating.Extreme,
                MissionType = SalvageMissionType.Destruction,
            };
            em.EventBus.RaiseLocalEvent(console,
                (object) new ClaimSalvageMessage { UiKey = SalvageConsoleUiKey.Expedition, Index = 1 });
            Assert.That(Missions().Claimed, Is.True);
        });

        await WaitUntil("arrival", () => Missions().CanFinish && !em.HasComponent<FTLComponent>(ship));
        // Check a sustained supply through an entire atmospheric power cycle.
        var stable = 0;
        await WaitUntil("engine power", () =>
        {
            levels.WgGetAtmospherePower(ship, out _, out var deficit);
            stable = !deficit && levels.WgTryGetLiftRatio(ship, out var ratio) && ratio > 1f ? stable + 5 : 0;
            return stable >= pair.SecondsToTicks(3f) &&
                   em.TryGetComponent<WGConsoleOrbitTargetComponent>(PlanetFixture.FindShuttleConsole(em, ship), out var status) &&
                   status.LiftoffAvailable;
        });
        await server.WaitAssertion(() =>
        {
            surface = ShipMap()!.Value;
            var mission = em.GetComponent<SalvageExpeditionComponent>(surface);
            Assert.That(mission.Shuttle, Is.EqualTo(ship));
            basement = mission.Basement!.Value;
            air = mission.Airspace!.Value;
            network = mission.Network!.Value;
            Assert.That(em.GetComponent<CEZMapComponent>(surface).MapAbove, Is.EqualTo(air));
            Assert.That(em.GetComponent<CEZMapComponent>(air).Depth, Is.EqualTo(1));
            Assert.That(maps.IsPaused(air), Is.False);
            center = em.GetComponent<ExpeditionFlightZoneComponent>(surface).Center;
            Assert.That(em.GetComponent<ExpeditionFlightZoneComponent>(air).Center, Is.EqualTo(center));
            Assert.That(Vector2.Distance(bounds.HullCentre(ship), center), Is.LessThan(0.01f));
            Assert.That(bounds.IsHullInside(ship), Is.True);
            Assert.That(survey.IsGroundUnder(ship, surface), Is.True);
            CheckLanding(true);
            Assert.That(levels.GetGroundGrip(ship), Is.Positive, "The covered terrain must still provide friction.");
            Assert.That(Vector2.Distance(center, mission.DungeonLocation), Is.GreaterThan(ExpeditionFlightZoneComponent.Radius));

            var helm = PlanetFixture.FindShuttleConsole(em, ship);
            var status = em.GetComponent<WGConsoleOrbitTargetComponent>(helm);
            Assert.That(status.PlanetName, Is.EqualTo(em.GetComponent<MetaDataComponent>(surface).EntityName));
            Assert.That(status.Planet, Is.Null);
            pilot = em.SpawnEntity(PlanetFixture.ViewerProto, em.GetComponent<TransformComponent>(helm).Coordinates);
            em.EnsureComponent<PilotComponent>(pilot).Console = helm;
            levels.WgTryGetLiftRatio(ship, out var ratio);
            Assert.That(levels.WgCanLiftoff(ship, out var reason), Is.True, $"{vesselId} lift {ratio}: {reason}");
            Assert.That(levels.WgManeuveringFactor(ship), Is.Positive);
            em.EventBus.RaiseLocalEvent(helm, (object) new WGLiftoffMessage(em.GetNetEntity(helm))
                { Actor = pilot, UiKey = ShuttleConsoleUiKey.Key });
            Assert.That(em.HasComponent<WGLiftoffComponent>(ship), Is.True);
        });

        await WaitUntil("liftoff", () => ShipMap() == air);
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<PhysicsComponent>(ship).BodyStatus, Is.EqualTo(BodyStatus.InAir));
            Assert.That(survey.TryGetLandingGround(ship, out var ground) && ground == surface);
            var terrain = em.GetComponent<MapGridComponent>(surface);
            foreach (var tile in firstLanding)
                Assert.That(maps.GetTileRef(surface, terrain, tile).Tile.IsEmpty, Is.False, $"Hole after liftoff {tile}");
            Entity<MapGridComponent> hull = (ship, em.GetComponent<MapGridComponent>(ship));
            Assert.That(survey.ObstacleUnder(hull, (surface, em.GetComponent<MapGridComponent>(surface))), Is.False);
            em.GetComponent<PilotComponent>(pilot).HeldButtons = ShuttleButtons.StrafeRight;
        });
        var landingPosition = Vector2.Zero;
        await WaitUntil("lateral flight", () => Vector2.DistanceSquared(bounds.HullCentre(ship), center) >= 4f);
        await server.WaitAssertion(() =>
        {
            em.GetComponent<PilotComponent>(pilot).HeldButtons = ShuttleButtons.None;
            Assert.That(ShipMap(), Is.EqualTo(air));
            Assert.That(bounds.IsHullInside(ship), Is.True);
            landingPosition = transform.GetWorldPosition(ship);
            var beyond = landingPosition + Vector2.UnitX * (ExpeditionFlightZoneComponent.Radius + 5);
            transform.SetWorldPosition(ship, beyond);
            Assert.That(bounds.IsHullInside(ship), Is.False);
            Assert.That(levels.TryEnterTransit((ship, em.GetComponent<MapGridComponent>(ship))), Is.False);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(bounds.IsHullInside(ship), Is.True);
            // Resume the pilot's actual approach after injecting an invalid position.
            transform.SetWorldPosition(ship, landingPosition);
            em.GetComponent<PilotComponent>(pilot).HeldButtons = ShuttleButtons.DescendZ;
        });
        await WaitUntil("landing", () => ShipMap() == surface);
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            em.DeleteEntity(pilot);
            Assert.That(em.GetComponent<PhysicsComponent>(ship).BodyStatus, Is.EqualTo(BodyStatus.OnGround));
            CheckLanding(false);
            Assert.That(bounds.IsHullInside(ship), Is.True);
            Assert.That(Vector2.Distance(bounds.HullCentre(ship), center), Is.GreaterThan(1f));
            Assert.That(Missions().CanFinish, Is.True);
            em.EventBus.RaiseLocalEvent(console, (object) new FinishSalvageMessage { UiKey = SalvageConsoleUiKey.Expedition });
            Assert.That(Missions().CanFinish, Is.False);
            em.GetComponent<SalvageExpeditionComponent>(surface).EndTime = server.Timing.CurTime;
        });

        await WaitUntil("evacuation", () => ShipMap() == home && !em.HasComponent<FTLComponent>(ship) &&
            !em.EntityExists(surface) && !em.EntityExists(air) && !em.EntityExists(basement) && !em.EntityExists(network));
        await server.WaitAssertion(() =>
        {
            Assert.That(Missions().Claimed, Is.False);
            Assert.That(em.GetComponent<TransformComponent>(console).GridUid, Is.EqualTo(ship));
            Assert.That(em.GetComponent<PhysicsComponent>(ship).BodyStatus, Is.EqualTo(BodyStatus.InAir));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task EmptyObjectivesDoNotCompleteMission()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitPost(() =>
        {
            var expedition = server.EntMan.EnsureComponent<SalvageExpeditionComponent>(map.MapUid);
            expedition.MissionParams = new SalvageMissionParams { MissionType = SalvageMissionType.Destruction };
            expedition.EndTime = server.ResolveDependency<IGameTiming>().CurTime + TimeSpan.FromMinutes(30);
            server.EntMan.EnsureComponent<SalvageStructureExpeditionComponent>(map.MapUid);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
            Assert.That(server.EntMan.GetComponent<SalvageExpeditionComponent>(map.MapUid).Completed, Is.False));
        await pair.CleanReturnAsync();
    }
}
