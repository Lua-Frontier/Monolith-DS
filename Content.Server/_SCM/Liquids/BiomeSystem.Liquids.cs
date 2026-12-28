/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
using System.Linq;
using System.Numerics;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Layers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using IslandCover = Content.Shared.Parallax.Biomes.Layers.BiomeTileLayer.IslandCover; // SCM

namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    /// <summary>Load only the seabed chunk receiving a loose object, without pinning it.</summary>
    public void WgLoadSeabedTile(Entity<BiomeComponent, MapGridComponent> biome, Vector2i index)
    {
        WgLoadChunk(biome, SharedMapSystem.GetChunkIndices(index, ChunkSize) * ChunkSize, hold: false);
    }

    /// <summary>Copy only the terrain recipe. Surface entities, decals and markers stay above water.</summary>
    public void WgDeriveSeabed(Entity<BiomeComponent> below, BiomeComponent surface)
    {
        SetSeed(below, below.Comp, surface.Seed, false);
        var layers = new List<IBiomeLayer>();
        foreach (var layer in surface.Layers.OfType<BiomeTileLayer>())
        {
            // SCM: grass and sand share one solid island base.
            if (layer.SCMCover is not (IslandCover.Band or IslandCover.Beach))
                continue;
            layers.Add(layer.WGAsSeabed(ProtoManager.Index(layer.Tile).WGSeabedTile ?? "WGIslandBase"));
        }
        below.Comp.Layers = layers;
        Dirty(below.Owner, below.Comp);
    }

    /// <summary>Add island terrain to this map's recipe before radar takes its copy.</summary>
    public void WgLandingIsland(EntityUid uid, Vector2 centre, float radius, bool below, Vector2[] islands)
    {
        if (radius <= 0 || !TryComp<BiomeComponent>(uid, out var biome))
            return;
        biome.Layers = new(biome.Layers);
        Band(17f, below ? "WGReefBed" : "WGSeaReef");
        Band(12f, below ? "WGSandBed" : "WGSeaShallows");
        // SCM-start
        var neris = !below && biome.Template?.Id == "WGArchipelago";
        Band(8f, below ? "WGIslandBase" : "WGBeachSand", !neris);
        if (neris)
        {
            Cover(IslandCover.Beach, "WGBeachSand");
            Cover(IslandCover.Grove, "FloorPlanetGrassVerdansk");
            Cover(IslandCover.Meadow, "WGFloorVerdaMeadowGrass");
            Cover(IslandCover.Grass, "FloorPlanetGrass");
        }
        Band(3f, below ? "WGIslandBase" : "FloorGrass", !neris);
        Dirty(uid, biome);

        void Cover(IslandCover cover, string tile)
        {
            var layer = new BiomeTileLayer
            {
                Tile = tile,
                WGIslandCentre = centre,
                WGIslandRadius = radius + 8f,
                SCMCover = cover,
            };
            layer.Noise.SetSeed(biome.Seed);
            layer.Noise.SetFrequency(1f);
            biome.Layers.Add(layer);
        }

        void Band(float extra, string id, bool main = true)
        {
            if (main)
                Add(centre, radius + extra, id);
            // SCM-end
            foreach (var offset in islands)
                Add(centre + offset, 10f + extra, id);
        }

        void Add(Vector2 at, float size, string id)
        {
            biome.Layers.Add(new BiomeTileLayer
            {
                Tile = id,
                WGIslandCentre = at,
                WGIslandRadius = size,
            });
        }
    }

    /// <summary>Load the far landing before checking a vehicle footprint, without holding the chunks open.</summary>
    // SCM-start
    public void WgLoadStairsLanding(Entity<BiomeComponent, MapGridComponent> biome, Vector2i stairs) =>
        WgLoadSiteArea(biome, stairs, new Vector2i(6, 6));

    public void WgLoadSiteArea(Entity<BiomeComponent, MapGridComponent> biome, Vector2i centre, Vector2i reach)
    {
        var low = SharedMapSystem.GetChunkIndices(centre - reach, ChunkSize);
        var high = SharedMapSystem.GetChunkIndices(centre + reach, ChunkSize);
        // SCM-end
        for (var x = low.X; x <= high.X; x++)
        for (var y = low.Y; y <= high.Y; y++)
            WgLoadChunk(biome, new Vector2i(x, y) * ChunkSize, hold: false);
    }
}
