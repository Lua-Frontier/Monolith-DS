/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Server._Mono.FireControl;
using Content.Server.Shuttles.Components;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.Planets;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._LuaM.Planets;

// -- Снаряд корабельного орудия в небе планеты летит на высоте стрелка. Из зазора между слоями он идёт по этажу нижнего
// -- слоя и бьёт его стены, как таран. Корабли он задевает на любой высоте в пределах одного уровня от своей: на слоях
// -- и в зазорах, вверх и вниз. Землю не трогает
public sealed partial class LuaMShipFireLayersSystem : EntitySystem
{
    [Dependency] private CEZLevelsSystem _zLevels = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const float ProbeHalfSize = 0.1f;

    // -- На сколько уровней по высоте снаряд достаёт корабль
    private const float ShipReach = 1f;

    private readonly List<EntityUid> _targets = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private readonly List<(EntityUid Shot, MapCoordinates To)> _moves = new();
    private readonly Dictionary<EntityUid, List<(EntityUid Gap, CEZTransitMapComponent Comp)>> _gapsByLower = new();
    private readonly List<EntityUid> _goneLayers = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<FireControllableComponent, AmmoShotEvent>(OnShot);
    }

    private void OnShot(Entity<FireControllableComponent> ent, ref AmmoShotEvent args)
    {
        var xform = Transform(ent);
        if (xform.GridUid is not { } shooter || !IsSkyMap(xform.MapUid) || xform.MapUid is not { } shooterMap)
            return;

        var altitude = _zLevels.GetAbsoluteAltitude(shooter);
        EntityUid? storey = null;
        if (TryComp<CEZTransitMapComponent>(shooterMap, out var transit) && transit.LowerMap is { } lower
            && TryComp<CEZMapComponent>(lower, out var lowerZ) && lowerZ.Depth > 0)
            storey = lower;

        foreach (var shot in args.FiredProjectiles)
        {
            // LuaM-start
            // The event holds a snapshot. Earlier callbacks may already have removed an entry.
            if (TerminatingOrDeleted(shot) || EntityManager.IsQueuedForDeletion(shot))
                continue;
            // LuaM-end

            var comp = EnsureComp<LuaMShipShotComponent>(shot);
            comp.Altitude = altitude;
            comp.Shooter = shooter;
            comp.ShooterMap = shooterMap;
            comp.Storey = storey;
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _moves.Clear();
        _goneLayers.Clear();
        foreach (var (layer, list) in _gapsByLower)
        {
            list.Clear();
            if (!Exists(layer))
                _goneLayers.Add(layer);
        }

        foreach (var layer in _goneLayers)
        {
            _gapsByLower.Remove(layer);
        }

        var gaps = EntityQueryEnumerator<CEZTransitMapComponent>();
        while (gaps.MoveNext(out var gap, out var gapComp))
        {
            if (gapComp.LowerMap is not { } lower)
                continue;

            if (!_gapsByLower.TryGetValue(lower, out var list))
                _gapsByLower[lower] = list = new List<(EntityUid, CEZTransitMapComponent)>();
            list.Add((gap, gapComp));
        }

        var query = EntityQueryEnumerator<LuaMShipShotComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var shot, out var xform))
        {
            if (xform.MapUid is not { } map)
                continue;

            var pos = _transform.GetWorldPosition(xform);

            // -- Корабль в другом месте по высоте: снаряд переходит к нему и бьёт его там
            CollectTargetMaps(shot, map);
            var hit = false;
            foreach (var target in _targets)
            {
                if (!ShipAt(target, pos, shot.Shooter))
                    continue;

                _moves.Add((uid, new MapCoordinates(pos, Transform(target).MapID)));
                hit = true;
                break;
            }

            if (hit || shot.Storey is not { } storey || map == storey)
                continue;

            // -- Из зазора снаряд уходит на этаж под ним, как только вышел из своего корпуса
            if (map == shot.ShooterMap && ShipAt(map, pos, null))
                continue;

            _moves.Add((uid, new MapCoordinates(pos, Transform(storey).MapID)));
        }

        foreach (var (shot, to) in _moves)
        {
            if (TerminatingOrDeleted(shot) || !TryComp<LuaMShipShotComponent>(shot, out var comp))
                continue;

            // -- Ушедший на этаж снаряд дальше ищет корабли, попавший к кораблю на чужой высоте остаётся там
            if (comp.Storey is { } storey && to.MapId == Transform(storey).MapID)
                comp.Storey = null;
            else
                RemComp<LuaMShipShotComponent>(shot);

            _transform.SetMapCoordinates(shot, to);
        }
    }

    private bool IsSkyMap(EntityUid? map)
    {
        if (map is not { } uid || HasComp<WGOrbitLayerComponent>(uid))
            return false;

        if (TryComp<CEZTransitMapComponent>(uid, out var transit))
            return transit.LowerMap is { } lower && HasComp<WGPlanetLayerComponent>(lower);

        return HasComp<WGPlanetLayerComponent>(uid) && TryComp<CEZMapComponent>(uid, out var zMap) && zMap.Depth > 0;
    }

    // -- Слои выше земли и зазоры, чья высота в пределах ShipReach от снаряда, кроме карты, где он уже летит
    private void CollectTargetMaps(LuaMShipShotComponent shot, EntityUid current)
    {
        _targets.Clear();

        var level = TryComp<CEZTransitMapComponent>(current, out var currentGap) ? currentGap.LowerMap : current;
        if (level is not { } levelUid || !TryComp<CEZMapComponent>(levelUid, out var levelZ))
            return;

        var low = (int) MathF.Floor(shot.Altitude - ShipReach) - levelZ.Depth;
        var high = (int) MathF.Ceiling(shot.Altitude + ShipReach) - levelZ.Depth;
        for (var offset = low; offset <= high; offset++)
        {
            if (!_zLevels.TryMapOffset(levelUid, offset, out var layer))
                continue;

            if (layer.Owner != current && layer.Comp.Depth > 0
                && MathF.Abs(layer.Comp.Depth - shot.Altitude) <= ShipReach)
                _targets.Add(layer.Owner);

            if (!_gapsByLower.TryGetValue(layer.Owner, out var gaps))
                continue;

            foreach (var (gap, gapComp) in gaps)
            {
                if (gap == current || gap == shot.ShooterMap)
                    continue;

                if (MathF.Abs(layer.Comp.Depth + _zLevels.GetTransitProgress(gapComp) - shot.Altitude) <= ShipReach)
                    _targets.Add(gap);
            }
        }
    }

    private bool ShipAt(EntityUid map, Vector2 pos, EntityUid? ignore)
    {
        _grids.Clear();
        var box = Box2.CenteredAround(pos, new Vector2(ProbeHalfSize * 2f));
        _map.FindGridsIntersecting(map, box, ref _grids, includeMap: false);
        foreach (var grid in _grids)
        {
            if (grid.Owner == map || grid.Owner == ignore || !HasComp<ShuttleComponent>(grid))
                continue;

            if (_map.TryGetTileRef(grid.Owner, grid.Comp, _map.WorldToTile(grid.Owner, grid.Comp, pos), out var tile)
                && !tile.Tile.IsEmpty)
                return true;
        }

        return false;
    }
}

// -- Снаряд корабельного орудия в небе планеты, ещё не ушедший к кораблю на другой высоте
[RegisterComponent]
public sealed partial class LuaMShipShotComponent : Component
{
    // -- Высота стрелка в момент выстрела
    [DataField]
    public float Altitude;

    [DataField]
    public EntityUid? Shooter;

    [DataField]
    public EntityUid? ShooterMap;

    // -- Этаж, по которому идёт снаряд из зазора, пока он не вышел из корпуса стрелка
    [DataField]
    public EntityUid? Storey;
}
