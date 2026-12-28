/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
using System.Numerics;
using Content.Shared.Maps;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization; // SCM

namespace Content.Shared.Parallax.Biomes.Layers;

public sealed partial class BiomeTileLayer
{
    /// <summary>Optional landing island band, relative to this planet's actual centre.</summary>
    public Vector2 WGIslandCentre;

    /// <summary>Nominal radius of this band before shoreline variation.</summary>
    public float WGIslandRadius;

    // SCM-start
    [Serializable, NetSerializable]
    public enum IslandCover : byte
    {
        Band,
        Beach,
        Grass,
        Meadow,
        Grove,
    }

    public IslandCover SCMCover;
    // SCM-end

    /// <summary>Reuse the height field and island shape without mutating the shared surface prototype.</summary>
    public BiomeTileLayer WGAsSeabed(ProtoId<ContentTileDefinition> tile) => new()
    {
        Tile = tile,
        Noise = Noise,
        Invert = Invert,
        Threshold = Threshold,
        WGIslandCentre = WGIslandCentre,
        WGIslandRadius = WGIslandRadius,
        SCMCover = SCMCover, // SCM
    };

    /// <summary>Leave the landing circle clear and break up the shore outside it.</summary>
    public bool WGInsideIsland(Vector2i cell)
    {
        var offset = (Vector2) cell + new Vector2(0.5f) - WGIslandCentre;
        if (offset.LengthSquared() > (WGIslandRadius + 3f) * (WGIslandRadius + 3f))
            return false;
        var coast = 1.65f * MathF.Sin(offset.X * 0.19f + offset.Y * 0.08f) +
                    1.25f * MathF.Cos(offset.Y * 0.27f - offset.X * 0.06f);
        // SCM-start
        if (SCMCover != IslandCover.Band)
            return InsideLandingIsland(offset, coast);
        // SCM-end
        return offset.Length() <= WGIslandRadius + coast;
    }

    // SCM-start
    private bool InsideLandingIsland(Vector2 p, float coast)
    {
        // The pier keeps its original shallows. Sampling the same point along a ray
        // keeps the bays connected to the sea instead of punching holes in the beach.
        var distance = p.Length();
        var shore = WGIslandRadius;
        if (distance > WGIslandRadius - 9f)
        {
            var weight = p.X > 0f ? Math.Clamp((MathF.Abs(p.Y) - 3f) / 8f, 0f, 1f) : 1f;
            var rim = p * (WGIslandRadius / distance);
            var coves = 2.8f * Noise.GetNoise(rim.X * 0.04f, rim.Y * 0.04f)
                        + 0.8f * Noise.GetNoise(rim.X * 0.09f, rim.Y * 0.09f);
            shore += Math.Clamp(coast + weight * coves, -4f, MathF.Min(3f, coast + 2.5f));
            if (distance > shore)
                return false;
        }

        if (SCMCover == IslandCover.Beach)
            return true;

        // Broad wet and dry patches, with a second, smaller scale to break up their edges.
        var moisture = 0.78f * Noise.GetNoise(p.X * 0.045f + 43f, p.Y * 0.045f - 19f)
                       + 0.22f * Noise.GetNoise(p.X * 0.17f, p.Y * 0.17f + 37f);
        // The surf shader needs a fringe of beach sand. Let pale grass meet the sand.
        var edge = MathF.Min(shore - 3f, WGIslandRadius - 6f + 9f * moisture);
        if (moisture < -0.69f || distance > edge)
            return false;

        if (moisture < -0.16f || distance > edge - 2f)
            return SCMCover == IslandCover.Meadow;
        return SCMCover == (moisture > 0.6f ? IslandCover.Grove : IslandCover.Grass);
    }
    // SCM-end
}
