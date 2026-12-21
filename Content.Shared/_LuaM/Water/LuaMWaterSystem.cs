/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Diagnostics.CodeAnalysis;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared._WG.GroundCover;
using Content.Shared.Buckle.Components;
using Content.Shared.Maps; // LuaM
using Content.Shared.Tag;
using Content.Shared.Throwing;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Water;

public sealed partial class LuaMWaterSystem : EntitySystem
{
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TagSystem _tags = default!;

    private static readonly ProtoId<TagPrototype> CatwalkTag = "Catwalk";

    private EntityQuery<LuaMWaterComponent> _waterQuery;

    public override void Initialize()
    {
        base.Initialize();

        _waterQuery = GetEntityQuery<LuaMWaterComponent>();
    }

    // LuaM-start
    private readonly record struct Surface(MapGridComponent? Grid, Vector2i Tile, Entity<LuaMWaterComponent>? Water, bool Covered);

    public bool TryGetWater(EntityUid uid, [NotNullWhen(true)] out Entity<LuaMWaterComponent>? water, out bool covered, TransformComponent? xform = null)
    {
        var surface = GetSurface(uid, xform);
        water = surface.Water;
        covered = surface.Covered;
        return water != null;
    }

    private Surface GetSurface(EntityUid uid, TransformComponent? xform)
    {
        if (!Resolve(uid, ref xform, false) ||
            xform.GridUid is not { } grid ||
            !TryComp<MapGridComponent>(grid, out var gridComp))
        {
            return default;
        }

        Entity<LuaMWaterComponent>? water = null;
        var covered = false;
        var tile = _map.TileIndicesFor(grid, gridComp, xform.Coordinates);
        // LuaM-end
        var anchored = _map.GetAnchoredEntities(grid, gridComp, tile);
        while (anchored.MoveNext(out var ent))
        {
            // -- Замёрзшая вода держит как мостки: не топит и не тормозит технику
            if (TryComp<WGFreezableWaterComponent>(ent, out var ice) && ice.Frozen)
            {
                covered = true;
            }
            else if (_waterQuery.TryComp(ent, out var comp))
            {
                if (water == null || comp.Depth > water.Value.Comp.Depth)
                    water = (ent.Value, comp);
            }
            else if (_tags.HasTag(ent.Value, CatwalkTag))
            {
                covered = true;
            }
        }

        return new Surface(gridComp, tile, water, covered); // LuaM
    }

    public bool CanSubmerge(EntityUid uid)
    {
        return !_container.IsEntityInContainer(uid) &&
               !(TryComp<BuckleComponent>(uid, out var buckle) && buckle.Buckled) &&
               !(TryComp<ThrownItemComponent>(uid, out var thrown) && !thrown.Landed);
    }

    // LuaM-start
    public float GetVehicleSpeedFactor(EntityUid vehicle, VehicleWeightClass weight, TransformComponent? xform = null)
    {
        var surface = GetSurface(vehicle, xform);
        if (surface.Covered || surface.Grid == null)
            return 1f;

        // Вода заменяет грунт под ней. Мостки и лёд перекрывают оба слоя.
        if (surface.Water is { } water)
            return Math.Clamp(water.Comp.VehicleSpeedFactors.GetValueOrDefault(weight, 1f), 0f, 1f);

        return _map.TryGetTileDef(surface.Grid, surface.Tile, out var tile) && tile is ContentTileDefinition ground
            ? Math.Clamp(ground.VehicleSpeedFactor, 0f, 1f)
            : 1f;
    }
    // LuaM-end
}
