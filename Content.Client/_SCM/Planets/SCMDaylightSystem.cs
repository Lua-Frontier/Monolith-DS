/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Client._WG.Roofs;
// SCM-start
using Content.Shared._WG.Liquids;
using Content.Shared._WG.Planets;
using Content.Shared.Maps;
// SCM-end
using Content.Shared.Light.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._SCM.Planets;

/// <summary>
/// Diffuse skylight on a planet floor. Only the fraction of visible daylight is cached.
/// The roof overlay applies the current sky colour, including weather and the day cycle.
/// </summary>
public sealed partial class SCMDaylightSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private WGRoofSystem _roofSystem = default!; // SCM
    [Dependency] private ITileDefinitionManager _tileDefs = default!; // SCM
    [Dependency] private EntityQuery<OccluderComponent> _occluders = default!;
    [Dependency] private EntityQuery<IsRoofComponent> _roofs = default!;

    private const int Size = 16;
    private const int Reach = 14;
    private const int Width = Size + 2 * Reach;
    private const float SampleInterval = 0.08f;

    private enum Cell : byte
    {
        Covered,
        Sky,
        Opaque,
    }

    private sealed class Chunk
    {
        public readonly Cell[] Cells = new Cell[Width * Width];
        public readonly float[] Exposure = new float[Size * Size];
        public int Sample = -1;
    }

    private readonly Dictionary<(EntityUid Grid, Vector2i Index), Chunk> _chunks = new();
    private readonly float[] _first = new float[Width * Width];
    private readonly float[] _second = new float[Width * Width];
    private int _sample;
    private float _elapsed;

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        _elapsed += frameTime;
        if (_elapsed < SampleInterval)
            return;

        _elapsed = 0f;
        _sample++;
        if (_sample % 16 != 0)
            return;

        foreach (var (key, chunk) in _chunks)
        {
            if (_sample - chunk.Sample > 16)
                _chunks.Remove(key);
        }
    }

    // SCM-start
    public bool Applies(EntityUid map, EntityUid grid) =>
        HasComp<WGPlanetLayerComponent>(map) && !_roofSystem.Underground(map) &&
        !HasComp<WGSwimBelowComponent>(map) &&
        (grid == map || HasComp<WGSwimSurfaceComponent>(map) && HasComp<WGSurfaceSiteComponent>(grid));

    public bool ImplicitlyCovered(Tile tile) =>
        !tile.IsEmpty && _tileDefs[tile.TypeId] is not ContentTileDefinition { MapAtmosphere: true };

    public Color Shade(Entity<MapGridComponent, RoofComponent?> grid, Vector2i tile, Color roof, Color ambient)
    {
        var share = Exposure(grid, tile);
        return new Color(MathF.Max(roof.R, ambient.R * share),
            MathF.Max(roof.G, ambient.G * share),
            MathF.Max(roof.B, ambient.B * share), roof.A);
    }

    public float Exposure(Entity<MapGridComponent, RoofComponent?> grid, Vector2i tile)
    // SCM-end
    {
        var index = SharedMapSystem.GetChunkIndices(tile, Size);
        var key = (grid.Owner, index);
        if (!_chunks.TryGetValue(key, out var chunk))
            _chunks.Add(key, chunk = new Chunk());

        // Sample only visible roof chunks. This also catches PVS changes, predicted doors
        // and network corrections that don't change tiles or anchor state.
        if (chunk.Sample != _sample)
        {
            var origin = index * Size - new Vector2i(Reach, Reach);
            if (Sample(grid, origin, chunk.Cells))
                Spread(chunk);

            chunk.Sample = _sample;
        }

        var relative = SharedMapSystem.GetChunkRelative(tile, Size);
        return chunk.Exposure[relative.Y * Size + relative.X];
    }

    private bool Sample(Entity<MapGridComponent, RoofComponent?> grid, Vector2i origin, Cell[] cells) // SCM
    {
        var changed = false;
        for (var y = 0; y < Width; y++)
        for (var x = 0; x < Width; x++)
        {
            var tile = origin + new Vector2i(x, y);
            // SCM-start
            // On an implicit roof the edge of the floor and open grating admit daylight.
            var covered = grid.Comp2 is { } roofData
                ? WGRoofSystem.IsRoofed(roofData, tile)
                : _maps.TryGetTile(grid.Comp1, tile, out var floor) && ImplicitlyCovered(floor);
            var cell = covered ? Cell.Covered : Cell.Sky;
            // SCM-end
            var anchored = _maps.GetAnchoredEntities(grid.Owner, grid.Comp1, tile);
            while (anchored.MoveNext(out var uid))
            {
                if (_occluders.TryComp(uid, out var occluder) && occluder.Enabled)
                {
                    cell = Cell.Opaque;
                    break;
                }

                if (_roofs.TryComp(uid, out var roof) && roof.Enabled)
                    cell = Cell.Covered;
            }

            var i = y * Width + x;
            changed |= cells[i] != cell;
            cells[i] = cell;
        }

        return changed;
    }

    private void Spread(Chunk chunk)
    {
        var cells = chunk.Cells;
        var current = _first;
        var next = _second;
        for (var i = 0; i < cells.Length; i++)
            current[i] = next[i] = cells[i] == Cell.Sky ? 1f : 0f;

        // Shrink the halo by one tile per step. Every output tile has the same
        // neighbourhood, even across chunk boundaries. No diagonal leaks through corners.
        for (var step = 1; step <= Reach; step++)
        {
            for (var y = step; y < Width - step; y++)
            for (var x = step; x < Width - step; x++)
            {
                var i = y * Width + x;
                if (cells[i] != Cell.Covered)
                    continue;

                var left = current[i - 1];
                var right = current[i + 1];
                var down = current[i - Width];
                var up = current[i + Width];
                var strongest = MathF.Max(MathF.Max(left, right), MathF.Max(down, up));
                var diffuse = (left + right + down + up) * 0.25f;
                // Narrow openings give a local pool of light. A wider bank of windows
                // feeds it from multiple sides. Both contributions decay with distance.
                next[i] = 0.52f * strongest + 0.41f * diffuse;
            }

            (current, next) = (next, current);
        }

        for (var y = 0; y < Size; y++)
            Array.Copy(current, (y + Reach) * Width + Reach, chunk.Exposure, y * Size, Size);
    }
}
