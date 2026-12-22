/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1207.
 * See AGPLv3.txt for details.
 */
using Content.Server._WG.Liquids;
using Content.Shared._CE.ZLevels.Core.Components;

namespace Content.Server._CE.ZLevels.Core;

public sealed partial class CEZLevelsSystem
{
    /// <summary>Reject docked and multi-level hulls before streaming any seabed chunks.</summary>
    internal bool WgCanSinkHull(EntityUid hull)
    {
        if (TryGetGridNetwork(hull, out var network) && network.Comp.Grids.Count > 1)
            return false;

        foreach (var dock in _dockSystem.GetDocks(hull))
        {
            if (dock.Comp.Docked)
                return false;
        }
        return true;
    }

    /// <summary>Transfer riders and cargo to the linked seabed after checking the landing.</summary>
    internal bool WgSinkHull(EntityUid hull, EntityUid target)
    {
        if (!TryComp<WGOceanLayerComponent>(Transform(hull).MapUid, out var surface) || surface.Submerged ||
            surface.Other != target || !TryComp<CEZMapComponent>(target, out var bed))
            return false;

        var group = new HashSet<EntityUid> { hull };
        MoveGridSetToMap(group, target, -1, bed.Depth);
        return Transform(hull).MapUid == target;
    }
}
