using Content.Server.GameTicking;
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random; // LuaM

namespace Content.Server._FarHorizons.StarSystem;

public sealed partial class StarSystemMapSystem : SharedStarSystemMapSystem
{
    [Dependency] private IPrototypeManager _protoMan = default!;
    [Dependency] private MapSystem _map = default!;
    [Dependency] private MetaDataSystem _metadata = default!;
    [Dependency] private PvsOverrideSystem _pvs = default!;
    [Dependency] private IRobustRandom _random = default!; // LuaM

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PostGameMapLoad>(OnPostMapLoad);
    }

    private void OnPostMapLoad(PostGameMapLoad ev)
    {
        if (!_map.TryGetMap(ev.Map, out var mapUid)) return;
        var comp = EnsureComp<StarSystemMapComponent>(mapUid.Value);

        if (comp.System is { } system)
            SetSystem((mapUid.Value, comp), system);
    }

    public void SetSystem(Entity<StarSystemMapComponent> ent, ProtoId<StarSystemPrototype> system)
    {
        // LuaM-start: roll the round's star before the ID becomes the planet network variant
        if (_protoMan.TryIndex(system, out var systemProto) && systemProto.RandomStars.Count > 0)
            ent.Comp.Star = _random.Pick(systemProto.RandomStars);
        // LuaM-end
        system = _wgPlanets.SectorLayout(system); // LuaM: clients reconstruct the same layout from this ID
        ent.Comp.System = system;
        ent.Comp.StarSystem = BuildPlanetarySystem(system, ent.Comp.Star); // LuaM: Star
        Dirty(ent);

        EnsureComp<StarLightComponent>(ent);

        SpawnEntities(ent);
    }

    // LuaM-start
    /// <summary>Changes the visible star live, preserving planets and existing navigation entities.</summary>
    public bool SetStar(Entity<StarSystemMapComponent> ent, ProtoId<StarTypePrototype> star)
    {
        if (ent.Comp.System is not { } system || !_protoMan.HasIndex(star) ||
            BuildPlanetarySystem(system, star) is not { } replacement)
            return false;

        ent.Comp.Star = star;
        if (ent.Comp.StarSystem is { } current)
        {
            current.Star = replacement.Star;
            current.AsteroidBelt = replacement.AsteroidBelt;
        }
        else
        {
            ent.Comp.StarSystem = replacement;
        }
        Dirty(ent);

        var query = EntityQueryEnumerator<MetaDataComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var metadata, out var transform))
        {
            if (transform.MapUid == ent.Owner && metadata.EntityPrototype?.ID == Star.STAR_ENTITY)
                _metadata.SetEntityName(uid, replacement.Star.Name, metadata);
        }
        return true;
    }
    // LuaM-end

    private void SpawnEntities(Entity<StarSystemMapComponent> ent)
    {
        if (ent.Comp.StarSystem == null)
            return;

        if (_protoMan.TryIndex<EntityPrototype>(Star.STAR_ENTITY, out var starEnt))
        {
            var coords = new EntityCoordinates(ent, ent.Comp.StarSystem.Star.Position);
            var spawned = SpawnAtPosition(starEnt.ID, coords);
            _metadata.SetEntityName(spawned, ent.Comp.StarSystem.Star.Name);
            WgPinBody(ent, spawned, ent.Comp.StarSystem.Star.Position); // WOLFGATE(Planets): keep the star off hulls that arrive on top of it.
            _pvs.AddGlobalOverride(spawned);
        }

        if (_protoMan.TryIndex<EntityPrototype>(Planet.PLANET_ENTITY, out var planetEnt))
        {
            foreach (var planet in ent.Comp.StarSystem.Planets)
            {
                var planetCoords = new EntityCoordinates(ent, planet.Position);
                var spawnedPlanet = SpawnAtPosition(planetEnt.ID, planetCoords);
                _metadata.SetEntityName(spawnedPlanet, planet.Name);
                _pvs.AddGlobalOverride(spawnedPlanet);
                WgPlanetSpawned(ent, spawnedPlanet, planet); // WOLFGATE(Planets): register sector bodies that have a Wolfgate surface.
            }
        }
    }
}
