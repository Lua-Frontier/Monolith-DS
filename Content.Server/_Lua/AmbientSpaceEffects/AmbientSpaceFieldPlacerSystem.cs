// LuaCorp - This file is licensed under AGPLv3
// Copyright (c) 2026 LuaCorp Contributors
// See AGPLv3.txt for details.

using System.Numerics;
using Content.Server._Lua.SpaceHazards;
using Content.Server._LuaM.Nebula; // LuaM
using Content.Shared._Crescent.SpaceBiomes; // LuaM
using Content.Shared._LuaM.Nebula; // LuaM
using Content.Server._NF.GameTicking.Events;
using Content.Server.GameTicking;
using Content.Shared._Lua.AmbientSpaceEffects;
using Content.Shared._Lua.CCVar;
using Content.Shared._Lua.SpaceHazards;
using Robust.Server.GameStates;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Lua.AmbientSpaceEffects;

/// <summary>
/// Scatters nebulae over a map that got <see cref="AmbientSpaceFieldPlacerControllerComponent"/>
/// and sets up every nebula that appears, placed by it or by hand.
/// </summary>
public sealed partial class AmbientSpaceFieldPlacerSystem : EntitySystem
{
    private const float WeatherOffPaletteChance = 0.18f;
    internal const float RadiationFogMinRadius = 980f; // LuaM: private > internal, NebulaShiftRuleSystem
    private const float RadiationFogFullWeightRadius = 1500f;

    // The weather wakes up when a ship gets this close to the edge of the cloud.
    internal const float ActivationMargin = 256f; // LuaM: private > internal

    internal static readonly ProtoId<NebulaWeatherPrototype> RadiationFogWeather = "NebulaRadiationFog"; // LuaM: private > internal

    // Indexed like AmbientSpacePalette.Colors: the weather a cloud of that color usually carries.
    internal static readonly ProtoId<NebulaWeatherPrototype>[] WeatherByColorIndex = // LuaM: private > internal
    [
        "NebulaLightning",
        "NebulaCorrosion",
        "NebulaEmpStorm",
        "NebulaVeil",
        "NebulaRadiationFog",
        "NebulaHeatWash",
        "NebulaHeatWash",
    ];

    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SpaceHazardActivitySystem _activity = default!;
    [Dependency] private PvsOverrideSystem _pvs = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private NebulaWeatherExclusionSystem _exclusion = default!; // LuaM

    private bool _enabled = true;
    private readonly List<(Vector2 Pos, float Extent)> _gridScratch = new();
    // LuaM-start
    private const float RingChance = 0.4f;
    private const int SpotCandidates = 16;
    private float _radiusScale = 1f;
    private const float RingSpread = 1200f;
    private const int NearCount = 4;
    private const int NearAttempts = 200;
    private const float NearMin = 4500f;
    private const float NearMax = 10000f;
    private readonly List<(Vector2 Center, float Radius)> _ringScratch = new();
    // LuaM-end

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, LuaCVars.AmbientSpaceEffectsEnabled, v => _enabled = v, true);
        SubscribeLocalEvent<AmbientSpaceFieldPlacerControllerComponent, ComponentStartup>(OnPlacerStartup);
        SubscribeLocalEvent<AmbientSpaceFieldComponent, MapInitEvent>(OnFieldMapInit);
        SubscribeLocalEvent<StationsGeneratedEvent>(_ => GenerateAll());
        SubscribeLocalEvent<RoundStartedEvent>(_ => GenerateAll());
    }

    private void OnFieldMapInit(Entity<AmbientSpaceFieldComponent> ent, ref MapInitEvent args)
    {
        // A nebula is seen and drawn on the radar from far outside of the normal PVS range.
        _pvs.AddGlobalOverride(ent);

        var xform = Transform(ent);
        if (xform.MapUid is { } mapUid && xform.ParentUid != mapUid)
            _transform.SetCoordinates(ent, xform, new EntityCoordinates(mapUid, _transform.GetWorldPosition(xform)));

        // Spawned by hand or mapped, it has no shape yet.
        if (ent.Comp.Seed == 0)
        {
            ent.Comp.Seed = _random.Next(1, int.MaxValue);
            Dirty(ent);
        }

        UpdateActivationRange(ent);
    }

    private void UpdateActivationRange(Entity<AmbientSpaceFieldComponent> ent)
    {
        if (ent.Comp.HasWeather)
            _activity.SetActivationRange(ent.Owner, ent.Comp.Radius + ActivationMargin);
    }

    private void OnPlacerStartup(EntityUid uid, AmbientSpaceFieldPlacerControllerComponent component, ComponentStartup args)
    {
        if (_ticker.RunLevel == GameRunLevel.InRound)
            Generate(uid, component);
    }

    private void GenerateAll()
    {
        var query = EntityQueryEnumerator<AmbientSpaceFieldPlacerControllerComponent>();
        while (query.MoveNext(out var uid, out var placer))
        {
            Generate(uid, placer);
        }
    }

    private void Generate(EntityUid mapUid, AmbientSpaceFieldPlacerControllerComponent placer)
    {
        if (!_enabled || placer.Spawned)
            return;

        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        placer.Spawned = true;
        _radiusScale = MathF.Max(placer.RadiusScale, 0.01f); // LuaM

        if (!_prototypes.HasIndex<EntityPrototype>(placer.FieldPrototype))
        {
            Log.Error($"Ambient space field prototype '{placer.FieldPrototype}' missing");
            return;
        }

        var count = _random.Next(placer.MinCount, placer.MaxCount + 1);
        var minDist = MathF.Max(0f, placer.MinDistance);
        var maxDist = MathF.Max(minDist + 1f, placer.MaxDistance);
        var maxDistSq = maxDist * maxDist;
        var dangerous = 0;
        var maxAttempts = Math.Max(count * 24, count + 256);
//        var placed = new List<(Vector2 Pos, float Radius)>(count); // Commented by LuaM
        var placed = new List<(Vector2 Pos, float Radius, NebulaForm Body)>(count); // LuaM
        var candidates = new List<(EntityUid Uid, AmbientSpaceFieldComponent Field, int Seed)>(); // LuaM
        var nearPlaced = 0; // LuaM
        CollectGrids(map.MapId, _gridScratch);
        CollectRings(map.MapId, minDist, maxDist); // LuaM

        for (var attempt = 0; attempt < maxAttempts && placed.Count < count; attempt++)
        {
            var seed = _random.Next();
            if (seed == 0)
                seed = 1;

//            var radius = AmbientSpacePalette.RadiusFromSeed(seed); // Commented by LuaM
            // LuaM-start
            // -- Сначала несколько безопасных кучевых облаков во втором кольце, чтобы центр не пустовал
            var near = nearPlaced < NearCount && attempt < NearAttempts;
            var (baseRadius, form) = near ? PickNear(seed) : PickSize(seed);
            var radius = baseRadius * placer.RadiusScale;
            // LuaM-end
//            var minCenterDist = minDist + radius; // Commented by LuaM
            var minCenterDist = near ? NearMin : minDist + radius * 0.5f; // LuaM
            var spotMax = near ? NearMax : maxDist; // LuaM
            if (minCenterDist >= spotMax) // LuaM
                continue;

// LuaM-commented-start
//            var angle = _random.NextFloat() * MathF.Tau;
//            var minCenterDistSq = minCenterDist * minCenterDist;
//            var dist = MathF.Sqrt(minCenterDistSq + _random.NextFloat() * (maxDistSq - minCenterDistSq));
//            var pos = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * dist;
//
//            if (OverlapsPlaced(placed, pos, radius, placer.Spacing))
//                continue;
// LuaM-commented-end
            // LuaM-start
            if (!TryPickSpot(placer, placed, seed, radius, form, minCenterDist, spotMax, out var pos, out var shape, out var body))
                continue;

            if (near)
                nearPlaced++;
            // LuaM-end

            var ent = Spawn(placer.FieldPrototype, new EntityCoordinates(mapUid, pos));
            if (!TryComp<AmbientSpaceFieldComponent>(ent, out var field))
            {
                QueueDel(ent);
                continue;
            }

            // LuaM-start: no weather near the protected stations; with a fixed count the dangerous ones are picked after the loop
            var canHaveWeather = form != NebulaForm.Cumulus &&
                                 !NearGrid(pos, radius, body, placer.DangerClearance) &&
                                 !_exclusion.IsExcluded(map.MapId, pos, radius);
            if (canHaveWeather && placer.DangerCount != null)
                candidates.Add((ent, field, seed));

            var hasWeather = canHaveWeather && placer.DangerCount == null && _random.Prob(placer.DangerChance);
            // LuaM-end
            ApplyDeterministicVisuals(field, seed, radius, hasWeather);
            // LuaM-start
            field.Facing = shape.Facing;
            field.Stretch = shape.Stretch;
            field.Bend = shape.Bend;
            field.Form = shape.Form;
            // LuaM-end
            Dirty(ent, field);
            UpdateActivationRange((ent, field));
//            placed.Add((pos, radius)); // Commented by LuaM
            placed.Add((pos, radius, body)); // LuaM
            if (field.HasWeather)
                dangerous++;
        }

        // LuaM-start
        if (placer.DangerCount is { } dangerCount)
        {
            var center = _ringScratch.Count > 0 ? _ringScratch[0].Center : Vector2.Zero;
            var remoteness = new Dictionary<EntityUid, float>(candidates.Count);
            foreach (var (uid, _, _) in candidates)
            {
                remoteness[uid] = (_transform.GetWorldPosition(uid) - center).Length() * _random.NextFloat(0.85f, 1.15f);
            }

            candidates.Sort((a, b) => remoteness[b.Uid].CompareTo(remoteness[a.Uid]));
            var chosen = new List<(EntityUid Uid, AmbientSpaceFieldComponent Field)>(dangerCount);
            foreach (var (uid, field, seed) in candidates)
            {
                if (dangerous >= dangerCount)
                    break;

                ApplyDeterministicVisuals(field, seed, field.Radius, true);
                if (!field.HasWeather)
                    continue;

                chosen.Add((uid, field));
                dangerous++;
            }

            SortWeathersByDistance(chosen, center);
            foreach (var (uid, field) in chosen)
            {
                Dirty(uid, field);
                UpdateActivationRange((uid, field));
            }

            if (dangerous < dangerCount)
                Log.Warning($"Only {dangerous}/{dangerCount} nebulae with weather fit on {ToPrettyString(mapUid)}");
        }
        // LuaM-end

        _gridScratch.Clear();
        _ringScratch.Clear(); // LuaM
        Log.Info($"Generated {placed.Count}/{count} nebulae on {ToPrettyString(mapUid)}, {dangerous} with weather");
    }

    private static bool OverlapsPlaced(List<(Vector2 Pos, float Radius)> placed, Vector2 pos, float radius, float spacing)
    {
        foreach (var (otherPos, otherRadius) in placed)
        {
            var minDist = radius + otherRadius + spacing;
            if ((pos - otherPos).LengthSquared() < minDist * minDist)
                return true;
        }

        return false;
    }

    private void CollectGrids(MapId mapId, List<(Vector2 Pos, float Extent)> output)
    {
        output.Clear();
        var query = EntityQueryEnumerator<MapGridComponent, TransformComponent>();
        while (query.MoveNext(out _, out var grid, out var xform))
        {
            if (xform.MapID != mapId)
                continue;

            var aabb = grid.LocalAABB;
            var center = Vector2.Transform(aabb.Center, _transform.GetWorldMatrix(xform));
            output.Add((center, aabb.Size.Length() * 0.5f));
        }
    }

    // LuaM-start
    private bool TryPickSpot(
        AmbientSpaceFieldPlacerControllerComponent placer,
        List<(Vector2 Pos, float Radius, NebulaForm Body)> placed,
        int seed,
        float radius,
        int form,
        float minCenterDist,
        float maxDist,
        out Vector2 pos,
        out NebulaShape shape,
        out NebulaForm body)
    {
        var center = _ringScratch.Count > 0 ? _ringScratch[0].Center : Vector2.Zero;
        pos = default;
        shape = default;
        body = default!;
        var bestScore = float.MinValue;
        var minSq = minCenterDist * minCenterDist;
        var maxSq = maxDist * maxDist;

        for (var i = 0; i < SpotCandidates; i++)
        {
            var angle = _random.NextFloat() * MathF.Tau;
            var dist = MathF.Sqrt(minSq + _random.NextFloat() * (maxSq - minSq));
            if (_ringScratch.Count > 0 && _random.Prob(RingChance))
                dist = Math.Clamp(_random.Pick(_ringScratch).Radius + _random.NextFloat(-RingSpread, RingSpread), minCenterDist, maxDist);

            var candidate = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * dist;
            var candidateShape = NebulaShape.AlongRing(candidate, center, radius, 2f) with { Stretch = 1f, Form = form };
            var candidateBody = NebulaForm.Create(seed, radius, candidateShape);
            if (OverlapsBodies(placed, candidate, radius, candidateBody, placer.Spacing) ||
                NearGrid(candidate, radius, candidateBody, placer.GridClearance))
            {
                continue;
            }

            var score = float.MaxValue;
            foreach (var (otherPos, otherRadius, _) in placed)
            {
                score = MathF.Min(score, (candidate - otherPos).Length() - otherRadius - radius);
            }

            if (score <= bestScore)
                continue;

            bestScore = score;
            pos = candidate;
            shape = candidateShape;
            body = candidateBody;
        }

        return bestScore > float.MinValue;
    }

    // -- Мелкие кучевые или закрученные, средние змеи и кучевые, крупные чаще с лопастями
    private static (float BaseRadius, int Form) PickSize(int seed)
    {
        var h = unchecked((uint) seed * 0x27D4EB2Du);
        h ^= h >> 15;
        var size = (h >> 8 & 0xFFFu) / 4095f;
        var jitter = (h >> 20 & 0xFFu) / 255f;
        var kind = (h & 0xFFu) / 255f;
        return size switch
        {
            < 0.26f => (550f + jitter * 275f, kind < 0.55f ? NebulaForm.Curl : NebulaForm.Cumulus),
            < 0.6f => (960f + jitter * 470f, kind < 0.15f ? NebulaForm.Cumulus : kind < 0.75f ? NebulaForm.Serpent : NebulaForm.Lobed),
            < 0.86f => (1510f + jitter * 690f, kind < 0.65f ? NebulaForm.Lobed : NebulaForm.Serpent),
            _ => (2500f + jitter * 800f, kind < 0.5f ? NebulaForm.Lobed : NebulaForm.Serpent),
        };
    }

    private static (float BaseRadius, int Form) PickNear(int seed)
    {
        var jitter = (unchecked((uint) seed * 0x165667B1u) >> 20 & 0xFFu) / 255f;
        return (560f + jitter * 320f, NebulaForm.Cumulus);
    }

    private static bool OverlapsBodies(List<(Vector2 Pos, float Radius, NebulaForm Body)> placed, Vector2 pos, float radius, NebulaForm body, float spacing)
    {
        foreach (var (otherPos, otherRadius, otherBody) in placed)
        {
            var reach = radius + otherRadius + spacing;
            if ((pos - otherPos).LengthSquared() >= reach * reach)
                continue;

            if (NebulaForm.Gap(body, pos, otherBody, otherPos) < spacing)
                return true;
        }

        return false;
    }

    private bool NearGrid(Vector2 pos, float radius, NebulaForm body, float clearance)
    {
        foreach (var (gridPos, extent) in _gridScratch)
        {
            var reach = radius + extent + clearance;
            if ((gridPos - pos).LengthSquared() >= reach * reach)
                continue;

            if (body.BodyDistance(gridPos - pos) - extent < clearance)
                return true;
        }

        return false;
    }

    private void CollectRings(MapId mapId, float minDist, float maxDist)
    {
        _ringScratch.Clear();
        var query = EntityQueryEnumerator<SpaceBiomeSourceComponent, TransformComponent>();
        while (query.MoveNext(out _, out var source, out var xform))
        {
            if (xform.MapID != mapId || source.SwapDistance is not { } radius || radius < minDist || radius > maxDist)
                continue;

            _ringScratch.Add((_transform.GetWorldPosition(xform), radius));
        }
    }

    private static int DangerRank(List<ProtoId<NebulaWeatherPrototype>> weathers)
    {
        var top = 0;
        var sum = 0;
        foreach (var weather in weathers)
        {
            var rank = weather.Id switch
            {
                "NebulaVeil" => 1,
                "NebulaEmpStorm" => 2,
                "NebulaCorrosion" or "NebulaHeatWash" => 3,
                _ => 4,
            };
            top = Math.Max(top, rank);
            sum += rank;
        }

        return top * 10 + sum;
    }

    private void SortWeathersByDistance(List<(EntityUid Uid, AmbientSpaceFieldComponent Field)> farthestFirst, Vector2 center)
    {
        farthestFirst.Sort((a, b) =>
            (_transform.GetWorldPosition(b.Uid) - center).LengthSquared().CompareTo((_transform.GetWorldPosition(a.Uid) - center).LengthSquared()));
        var pool = new List<List<ProtoId<NebulaWeatherPrototype>>>(farthestFirst.Count);
        foreach (var (_, field) in farthestFirst)
        {
            pool.Add(new List<ProtoId<NebulaWeatherPrototype>>(field.Weathers));
        }

        pool.Sort((a, b) => DangerRank(b).CompareTo(DangerRank(a)));
        foreach (var (_, field) in farthestFirst)
        {
            var radiationAllowed = RadiationWeight(field.Radius / _radiusScale) > 0f;
            var pick = pool.FindIndex(w => radiationAllowed || !w.Contains(RadiationFogWeather));
            if (pick < 0)
                pick = 0;

            field.Weathers.Clear();
            field.Weathers.AddRange(pool[pick]);
            pool.RemoveAt(pick);
        }
    }
    // LuaM-end

    private static bool OverlapsGrid(List<(Vector2 Pos, float Extent)> grids, Vector2 pos, float clearance)
    {
        foreach (var (gridPos, extent) in grids)
        {
            var minDist = clearance + extent;
            if ((pos - gridPos).LengthSquared() < minDist * minDist)
                return true;
        }

        return false;
    }

    private void ApplyDeterministicVisuals(AmbientSpaceFieldComponent field, int seed, float radius, bool hasWeather)
    {
        field.Seed = seed;
        field.Density = AmbientSpacePalette.DensityFromSeed(seed);
        field.Radius = radius;
        field.Color = AmbientSpacePalette.ColorFromSeed(seed);
        field.Weathers.Clear();
        radius /= _radiusScale; // LuaM
        if (!hasWeather || RollWeather(seed, radius) is not { } primaryWeather)
            return;

        field.Weathers.Add(primaryWeather);
        var colorIdx = AmbientSpacePalette.ColorIndexFromSeed(seed);
        var colorWeather = WeatherByColorIndex[Math.Clamp(colorIdx, 0, WeatherByColorIndex.Length - 1)];
        if (colorWeather != primaryWeather && CanAddSecondaryWeather(colorWeather, seed, radius))
            field.Weathers.Add(colorWeather);
    }

    private bool CanAddSecondaryWeather(ProtoId<NebulaWeatherPrototype> weatherId, int seed, float radius)
    {
        if (!_prototypes.HasIndex(weatherId))
            return false;

        if (weatherId != RadiationFogWeather)
            return true;

        var radiationRoll = (unchecked((uint) seed) >> 24 & 0xFFu) / 255f;
        var radiationWeight = RadiationWeight(radius);
        return radiationWeight > 0f && radiationRoll < radiationWeight;
    }

    // Radiation fog only fills big clouds.
    private static float RadiationWeight(float radius)
    {
        return Math.Clamp(
            (radius - RadiationFogMinRadius) / (RadiationFogFullWeightRadius - RadiationFogMinRadius),
            0f,
            1f);
    }

    private ProtoId<NebulaWeatherPrototype>? RollWeather(int seed, float radius)
    {
        var u = unchecked((uint) seed);
        var radiationWeight = RadiationWeight(radius);
        var radiationRoll = (u >> 24 & 0xFFu) / 255f;
        if (radiationWeight > 0f && radiationRoll < radiationWeight * 0.35f && _prototypes.HasIndex(RadiationFogWeather))
            return RadiationFogWeather;

        var colorIdx = AmbientSpacePalette.ColorIndexFromSeed(seed);
        var preferred = WeatherByColorIndex[Math.Clamp(colorIdx, 0, WeatherByColorIndex.Length - 1)];
        if (preferred == RadiationFogWeather && radiationRoll >= radiationWeight)
            preferred = WeatherByColorIndex[(colorIdx + 1) % WeatherByColorIndex.Length];

        var offPalette = ((u >> 4) & 0xFFu) / 255f < WeatherOffPaletteChance;
        if (!offPalette)
            return _prototypes.HasIndex(preferred) ? preferred : (ProtoId<NebulaWeatherPrototype>?) null;

        var pickIdx = (int) ((u >> 8) % (uint) WeatherByColorIndex.Length);
        var alt = WeatherByColorIndex[pickIdx];
        if (alt == RadiationFogWeather && radiationRoll >= radiationWeight)
            alt = preferred;

        if (_prototypes.HasIndex(alt))
            return alt;

        if (_prototypes.HasIndex(preferred))
            return preferred;

        return null;
    }
}
