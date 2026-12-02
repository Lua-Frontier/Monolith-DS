using System.Linq;
using System.Numerics;
using Content.Server._LuaM.Worldgen; // LuaM
using Content.Server._NF.Worldgen.Components.Carvers;
using Content.Server.Worldgen.Systems.Debris;
using Robust.Shared.Map; // LuaM
using Robust.Shared.Prototypes; // LuaM
using Robust.Shared.Random;

namespace Content.Server._NF.Worldgen.Systems.Carvers;

/// <summary>
/// This carves out holes in world gen based on distance from a set of known points.
/// </summary>
public sealed partial class PointSetDistanceCarverSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IPrototypeManager _proto = default!; // LuaM
    // Cache points for lookup

    /// <inheritdoc />
    public override void Initialize()
    {
        SubscribeLocalEvent<WorldGenDistanceCarverComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<PointSetDistanceCarverComponent, PrePlaceDebrisFeatureEvent>(OnPrePlaceDebris);
        SubscribeLocalEvent<PointSetDistanceCarverComponent, PlaceDebrisAttemptEvent>(OnPlaceDebrisAttempt); // LuaM
    }

    private void OnInit(Entity<WorldGenDistanceCarverComponent> ent,
        ref ComponentInit args)
    {
        // LuaM-start
        ent.Comp.SquaredDistanceThresholds = SquareThresholds(ent.Comp.DistanceThresholds);
        ent.Comp.SquaredDroneDistanceThresholds = SquareThresholds(ent.Comp.DroneDistanceThresholds);
        // LuaM-end
    }

    // LuaM-start
    private static List<WorldGenDistanceThreshold> SquareThresholds(List<WorldGenDistanceThreshold> thresholds)
    {
        return thresholds
            .OrderByDescending(x => x.MaxDistance)
            .Select(x => new WorldGenDistanceThreshold { MaxDistance = x.MaxDistance * x.MaxDistance, Prob = x.Prob })
            .ToList();
    }
    // LuaM-end

    private void OnPrePlaceDebris(EntityUid uid, PointSetDistanceCarverComponent component,
        ref PrePlaceDebrisFeatureEvent args)
    {
        // Frontier: something handled this, nothing to do
        if (args.Handled)
            return;
        // End Frontier

        // LuaM-start
        if (!_random.Prob(GetSpawnProb(args.Coords, drone: false)))
            args.Handled = true;
    }

    private void OnPlaceDebrisAttempt(Entity<PointSetDistanceCarverComponent> ent, ref PlaceDebrisAttemptEvent args)
    {
        if (args.Cancelled || !_proto.Index<EntityPrototype>(args.DebrisProto).HasComp<DroneDebrisComponent>(Factory))
            return;

        if (!_random.Prob(GetSpawnProb(args.Coords, drone: true)))
            args.Cancelled = true;
    }

    private float GetSpawnProb(EntityCoordinates entityCoords, bool drone)
    {
        var coords = _transform.ToMapCoordinates(entityCoords);
        // LuaM-end

        var prob = 1.0f;
        var query = EntityQueryEnumerator<WorldGenDistanceCarverComponent, TransformComponent>();
        while (query.MoveNext(out _, out var carver, out var xform))
        {
            var distanceSquared = Vector2.DistanceSquared(_transform.ToMapCoordinates(xform.Coordinates).Position, coords.Position);
            float? newProb = null;
            foreach (var threshold in drone ? carver.SquaredDroneDistanceThresholds : carver.SquaredDistanceThresholds) // LuaM: drone
            {
                if (distanceSquared > threshold.MaxDistance)
                    break;

                newProb = threshold.Prob;
            }
            if (newProb != null)
                prob = float.Min(prob, newProb.Value);
        }

        return prob; // LuaM
    }
}

