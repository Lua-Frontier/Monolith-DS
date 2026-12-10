using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

// LuaM
public sealed partial class ShuttleMapControl
{
    private const float MapStarCell = 90f;
    private const float MapStarParallax = 0.15f;
    private const int MapStarCellLimit = 4096;

    private static readonly Color MapStarDim = Color.FromHex("#9AA3A6").WithAlpha(0.22f);
    private static readonly Color MapStarMid = Color.FromHex("#AEB8BB").WithAlpha(0.42f);
    private static readonly Color MapStarBright = Color.FromHex("#D6DEE0").WithAlpha(0.7f);
    private static readonly Color MapStarBlue = Color.FromHex("#8FB4D6").WithAlpha(0.5f);

    private readonly RadarPrimitiveBatch _mapStars = new(DrawPrimitiveTopology.TriangleList);

    private void DrawMapStars(DrawingHandleScreen handle)
    {
        var cell = MapStarCell * UIScale;
        if (cell <= 1f)
            return;

        var shift = new Vector2(Offset.X, -Offset.Y) * MinimapScale * MapStarParallax;
        var minX = (int) MathF.Floor(shift.X / cell);
        var maxX = (int) MathF.Floor((PixelWidth + shift.X) / cell);
        var minY = (int) MathF.Floor(shift.Y / cell);
        var maxY = (int) MathF.Floor((PixelHeight + shift.Y) / cell);
        if ((long) (maxX - minX + 1) * (maxY - minY + 1) > MapStarCellLimit)
            return;

        for (var cx = minX; cx <= maxX; cx++)
        {
            for (var cy = minY; cy <= maxY; cy++)
            {
                var hash = MapStarHash((uint) cx, (uint) cy);
                var count = (int) (hash % 4u);
                for (var i = 0; i < count; i++)
                {
                    hash = MapStarHash(hash, (uint) i + 0x9E37u);
                    var local = new Vector2((hash & 0xFFFF) / 65535f, (hash >> 16) / 65535f) * cell;
                    var position = new Vector2(cx * cell, cy * cell) + local - shift;

                    var tier = MapStarHash(hash, 0x51EDu) % 20u;
                    var (color, size) = tier switch
                    {
                        19 => (MapStarBright, 2f),
                        18 => (MapStarBlue, 1.5f),
                        >= 14 => (MapStarMid, 1f),
                        _ => (MapStarDim, 1f),
                    };

                    var half = size * UIScale * 0.5f;
                    var a = position + new Vector2(-half, -half);
                    var b = position + new Vector2(half, -half);
                    var c = position + new Vector2(half, half);
                    var d = position + new Vector2(-half, half);
                    var fills = _mapStars.Get(color);
                    fills.Add(a); fills.Add(b); fills.Add(c);
                    fills.Add(a); fills.Add(c); fills.Add(d);
                }
            }
        }

        _mapStars.Draw(handle);
    }

    private static uint MapStarHash(uint x, uint y)
    {
        var h = x * 0x8DA6B343u ^ y * 0xD8163841u;
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        h *= 0x297A2D39u;
        h ^= h >> 15;
        return h;
    }
}
