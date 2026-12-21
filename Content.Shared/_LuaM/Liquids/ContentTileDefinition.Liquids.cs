/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
using Robust.Shared.Prototypes;

namespace Content.Shared.Maps;

/// <summary>Terrain supplies the unmodified water column without spawning a reservoir.</summary>
public sealed partial class ContentTileDefinition
{
    /// <summary>Standing depth in metres. Only open water has a permanent column.</summary>
    [DataField("wgWaterDepth")]
    public float WGWaterDepth { get; private set; }

    /// <summary>Matching bottom tile for automatic ocean maps. Other terrain forms island foundations.</summary>
    [DataField("wgSeabedTile")]
    public ProtoId<ContentTileDefinition>? WGSeabedTile { get; private set; }

    /// <summary>Local water depth above this seabed, in metres.</summary>
    [DataField("wgBedDepth")]
    public float WGBedDepth { get; private set; }

    /// <summary>Colour of the undisturbed surface.</summary>
    [DataField("wgWaterColor")]
    public Color WGWaterColor { get; private set; } = Color.FromHex("#1A3E55");

    public float WGLiquidDepth => WGWaterDepth;
}
