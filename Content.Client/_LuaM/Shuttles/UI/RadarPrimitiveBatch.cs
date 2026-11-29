using System.Numerics;
using System.Runtime.InteropServices;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

/// <summary>
/// Collects flat-colored primitives of one topology and draws them with one call per color.
/// Every DrawPrimitives call is its own draw call and breaks batching, radar blips and docks used to make one or two each.
/// </summary>
public sealed class RadarPrimitiveBatch
{
    /// <summary>
    /// DrawPrimitives copies the vertices onto the stack, so big buckets go in parts. Divides by 2 and 3.
    /// </summary>
    private const int ChunkSize = 6 * 1024;

    private readonly DrawPrimitiveTopology _topology;
    private readonly List<(Color Color, List<Vector2> Vertices)> _buckets = new();

    public RadarPrimitiveBatch(DrawPrimitiveTopology topology)
    {
        _topology = topology;
    }

    public List<Vector2> Get(Color color)
    {
        foreach (var (bucketColor, vertices) in _buckets)
        {
            if (bucketColor == color)
                return vertices;
        }

        var list = new List<Vector2>();
        _buckets.Add((color, list));
        return list;
    }

    /// <summary>
    /// Adds a triangle fan as a triangle list, the pivot is the first point like in a real fan.
    /// </summary>
    public void AddFan(Color color, ReadOnlySpan<Vector2> points)
    {
        if (points.Length < 3)
            return;

        var vertices = Get(color);
        for (var i = 1; i < points.Length - 1; i++)
        {
            vertices.Add(points[0]);
            vertices.Add(points[i]);
            vertices.Add(points[i + 1]);
        }
    }

    /// <summary>
    /// Adds a line strip as a line list.
    /// </summary>
    public void AddStrip(Color color, ReadOnlySpan<Vector2> points)
    {
        var vertices = Get(color);
        for (var i = 0; i < points.Length - 1; i++)
        {
            vertices.Add(points[i]);
            vertices.Add(points[i + 1]);
        }
    }

    public void Draw(DrawingHandleBase handle)
    {
        for (var b = _buckets.Count - 1; b >= 0; b--)
        {
            var (color, vertices) = _buckets[b];

            // a color not used since the last draw is dropped, the set of colors changes over time
            if (vertices.Count == 0)
            {
                _buckets.RemoveAt(b);
                continue;
            }

            var span = CollectionsMarshal.AsSpan(vertices);
            for (var i = 0; i < span.Length; i += ChunkSize)
            {
                handle.DrawPrimitives(_topology, span.Slice(i, Math.Min(ChunkSize, span.Length - i)), color);
            }

            vertices.Clear();
        }
    }
}
