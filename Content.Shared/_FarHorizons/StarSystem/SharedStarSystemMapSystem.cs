using System.Numerics;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._FarHorizons.StarSystem;

public abstract partial class SharedStarSystemMapSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _protoMan = default!;

    public PlanetarySystem? BuildPlanetarySystem(ProtoId<StarSystemPrototype> id, ProtoId<StarTypePrototype>? starOverride = null) // LuaM: starOverride
    {
        if (!_protoMan.TryIndex(id, out var proto) ||
            !_protoMan.TryIndex(proto.Star, out var starProto))
            return null;

        // LuaM-start: each round variant keeps its own name and optional debris disk
        var selectedStar = starOverride is { } overrideId && _protoMan.TryIndex(overrideId, out var overrideProto)
            ? overrideProto
            : starProto;
        var star = new Star(selectedStar, _protoMan);
        // LuaM-end

        var planets = new List<Planet>();
        foreach (var entry in proto.Planets)
        {
            if (!_protoMan.TryIndex(entry.Planet, out var planetProto))
                continue;

            var position = new Vector2(MathF.Cos(entry.Angle), MathF.Sin(entry.Angle)) * entry.Distance;
            planets.Add(new Planet(planetProto, _protoMan, position) { Name = entry.Name ?? planetProto.Name }); // LuaM
        }

        AsteroidBelt? belt = null;
        // LuaM: a star-specific disk overrides the system belt.
        if ((selectedStar.AsteroidBelt ?? proto.AsteroidBelt) is { } beltDef && _protoMan.TryIndex(beltDef.Type, out var beltProto))
            belt = new AsteroidBelt(beltDef, beltProto, star.Position);

        return new PlanetarySystem(star, planets, belt);
    }

    // LuaM-start
    /// <summary>The star type this round's map picked for the system, if any.</summary>
    public ProtoId<StarTypePrototype>? StarOverride(ProtoId<StarSystemPrototype> system)
    {
        var query = AllEntityQuery<StarSystemMapComponent>();
        while (query.MoveNext(out var map))
        {
            if (map.System == system && map.Star != null)
                return map.Star;
        }

        return null;
    }
    // LuaM-end
}
