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
            layers.Add(layer.WGAsSeabed(ProtoManager.Index(layer.Tile).WGSeabedTile ?? "WGIslandBase"));
        below.Comp.Layers = layers;
        Dirty(below.Owner, below.Comp);
    }

    /// <summary>Add concentric terrain bands to this map's recipe before radar takes its copy.</summary>
    public void WgLandingIsland(EntityUid uid, Vector2 centre, float radius, bool below, Vector2[] islands)
    {
        if (radius <= 0 || !TryComp<BiomeComponent>(uid, out var biome))
            return;
        biome.Layers = new(biome.Layers);
        Band(17f, below ? "WGReefBed" : "WGSeaReef");
        Band(12f, below ? "WGSandBed" : "WGSeaShallows");
        Band(8f, below ? "WGIslandBase" : "WGBeachSand");
        Band(3f, below ? "WGIslandBase" : "FloorGrass");
        Dirty(uid, biome);

        void Band(float extra, string id)
        {
            // Lay all reefs before any sand so overlapping islands share a continuous beach.
            Add(centre, radius + extra, id);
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
    public void WgLoadStairsLanding(Entity<BiomeComponent, MapGridComponent> biome, Vector2i stairs)
    {
        var reach = new Vector2i(6, 6);
        var low = SharedMapSystem.GetChunkIndices(stairs - reach, ChunkSize);
        var high = SharedMapSystem.GetChunkIndices(stairs + reach, ChunkSize);
        for (var x = low.X; x <= high.X; x++)
        for (var y = low.Y; y <= high.Y; y++)
            WgLoadChunk(biome, new Vector2i(x, y) * ChunkSize, hold: false);
    }
}
