using System.Linq;
using System.Numerics;
using Content.Server._NF.Worldgen.Components.Debris;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Random;
using Stopwatch = System.Diagnostics.Stopwatch; // SCM

namespace Content.Server.Worldgen.Systems.Debris;

public sealed partial class DebrisFeaturePlacerSystem
{
    /// <summary>
    /// Deletes the debris of a loaded chunk and places new debris at new points, as if the chunk was generated again.
    /// Debris on a grid from <paramref name="keep"/> stays, new debris doesn't spawn on top of it.
    /// </summary>
    // SCM-start
    public bool TryRespawnDebris(Entity<DebrisFeaturePlacerControllerComponent, WorldChunkComponent> chunk,
        HashSet<EntityUid> keep, float budgetMs)
    {
        var uid = chunk.Owner;
        var placer = chunk.Comp1;
        var worldChunk = chunk.Comp2;

        // Resume from the remaining live entries, rechecking occupants and claims on every pass.
        var start = Stopwatch.GetTimestamp();
        foreach (var debris in placer.OwnedDebris.Values.ToList())
        {
            if (debris is not { } ent || keep.Contains(ent) || TerminatingOrDeleted(ent) || IsClaimed(ent))
                continue;

            Del(ent);
            if (budgetMs > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= budgetMs)
                return false;
        }

        foreach (var (point, debris) in placer.OwnedDebris.ToList())
        {
            if (debris is not { } ent || TerminatingOrDeleted(ent))
                placer.OwnedDebris.Remove(point);
        }

        if (!TryComp<MapComponent>(worldChunk.Map, out var map))
            return true;

        var densityChannel = placer.DensityNoiseChannel;
        var density = _noiseIndex.Evaluate(uid, densityChannel, worldChunk.Coordinates + new Vector2(0.5f, 0.5f));
        if (density == 0)
            return true;
        // SCM-end

        // The same placement as OnChunkLoaded, only always at new points.
        var points = GeneratePointsInChunk(uid, density, worldChunk.Coordinates, worldChunk.Map);
        var safetyBounds = Box2.UnitCentered.Enlarged(placer.SafetyZoneRadius);
        foreach (var point in points)
        {
            if (placer.OwnedDebris.ContainsKey(point))
                continue;

            var pointDensity = _noiseIndex.Evaluate(uid, densityChannel, WorldGen.WorldToChunkCoords(point));
            if (pointDensity == 0 && placer.DensityClip || _random.Prob(placer.RandomCancellationChance))
                continue;

            if (HasCollisions(map.MapId, safetyBounds.Translated(point)))
                continue;

            var coords = new EntityCoordinates(worldChunk.Map, point);

            var preEv = new PrePlaceDebrisFeatureEvent(coords, uid);
            RaiseLocalEvent(uid, ref preEv);
            if (preEv.Handled)
                continue;

            var debrisFeatureEv = new TryGetPlaceableDebrisFeatureEvent(coords, uid);
            RaiseLocalEvent(uid, ref debrisFeatureEv);
            if (debrisFeatureEv.DebrisProto == null)
                continue;

            var attemptEv = new PlaceDebrisAttemptEvent(coords, debrisFeatureEv.DebrisProto);
            RaiseLocalEvent(uid, ref attemptEv);
            if (attemptEv.Cancelled)
                continue;

            var ent = Spawn(debrisFeatureEv.DebrisProto, coords);
            placer.OwnedDebris.Add(point, ent);

            var owned = EnsureComp<OwnedDebrisComponent>(ent);
            owned.OwningController = uid;
            owned.LastKey = point;

            EnsureComp<SpaceDebrisComponent>(ent);
        }

        return true; // SCM
    }
}
