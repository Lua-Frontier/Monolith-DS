using System.Numerics;
using Content.Shared.Decals;
using Robust.Shared.Map.Enumerators;
using static Content.Shared.Decals.DecalGridComponent;

namespace Content.Client._SCM.Decals;

/// <summary>Tracks a layer by its grid and decal ID, never by a cached decal or a chunk's iteration order.</summary>
internal sealed class DecalPicker(Predicate<string> hasPrototype)
{
    private const float Radius = 0.5f;
    private readonly List<(uint Id, Decal Decal)> _layers = new();
    private (EntityUid Grid, uint Id)? _selected;

    public void Reset()
    {
        _selected = null;
        _layers.Clear();
    }

    public Decal? Pick(EntityUid grid, Dictionary<Vector2i, DecalChunk> chunks, Vector2 cursor, int step = 0)
    {
        // Decals are stored by lower-left corner, but picked by distance to their center.
        var origin = cursor - new Vector2(0.5f);
        var indices = new ChunkIndicesEnumerator(origin, Radius, SharedDecalSystem.ChunkSize);
        _layers.Clear();
        while (indices.MoveNext(out var index))
        {
            if (!chunks.TryGetValue(index.Value, out var chunk))
                continue;

            foreach (var (id, decal) in chunk.Decals)
            {
                if (Vector2.DistanceSquared(decal.Coordinates, origin) <= Radius * Radius && hasPrototype(decal.Id))
                    _layers.Add((id, decal));
            }
        }

        if (_layers.Count == 0)
        {
            _selected = null;
            return null;
        }

        // Reverse the painter's order in DecalOverlay so the visible layer is picked first.
        _layers.Sort(static (a, b) =>
        {
            var z = b.Decal.ZIndex.CompareTo(a.Decal.ZIndex);
            return z != 0 ? z : b.Id.CompareTo(a.Id);
        });

        var current = 0;
        if (_selected is { } previous && previous.Grid == grid)
        {
            for (var i = 0; i < _layers.Count; i++)
            {
                if (_layers[i].Id != previous.Id)
                    continue;

                current = i;
                break;
            }
        }

        var layer = _layers[(current + step + _layers.Count) % _layers.Count];
        _selected = (grid, layer.Id);
        return layer.Decal;
    }
}
