using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

// LuaM: the star backdrop of the sector map. It follows the current zoom every frame:
// two star layers grow around the view centre and cross-fade, one zoom octave hands over to the next,
// so the field never jumps. Panning moves it by a fraction of the map, zooming does not slide it.
public sealed partial class ShuttleMapControl
{
    private const float MapStarCell = 90f;
    private const float MapStarParallax = 0.15f;
    private const float MapStarZoomResponse = 0.35f;
    private const int MapStarAlphaSteps = 16;
    private const int MapStarCellLimit = 4096;

    private static readonly Color MapStarDim = Color.FromHex("#9AA3A6").WithAlpha(0.22f);
    private static readonly Color MapStarMid = Color.FromHex("#AEB8BB").WithAlpha(0.42f);
    private static readonly Color MapStarBright = Color.FromHex("#D6DEE0").WithAlpha(0.7f);
    private static readonly Color MapStarBlue = Color.FromHex("#8FB4D6").WithAlpha(0.5f);

    private readonly RadarPrimitiveBatch _mapStars = new(DrawPrimitiveTopology.TriangleList);
    private Vector2 _mapStarAnchor;
    private Vector2? _mapStarOffset;

    private void DrawMapStars(DrawingHandleScreen handle)
    {
        var scale = MinimapScale;
        if (scale <= 0f || UIScale <= 0f)
            return;

        // -- панорамирование двигает звёзды на долю сдвига карты, зум их не сдвигает
        var offset = new Vector2(Offset.X, -Offset.Y);
        if (_mapStarOffset is { } last)
            _mapStarAnchor += (offset - last) * scale * MapStarParallax / UIScale;
        _mapStarOffset = offset;

        var zoom = MathF.Log2(scale) * MapStarZoomResponse;
        var level = (int) MathF.Floor(zoom);
        var t = zoom - level;

        DrawMapStarLayer(level, MathF.Pow(2f, t), 1f - t);
        DrawMapStarLayer(level + 1, MathF.Pow(2f, t - 1f), t);
        _mapStars.Draw(handle);
    }

    private void DrawMapStarLayer(int seed, float layerScale, float alpha)
    {
        var steps = (int) MathF.Round(alpha * MapStarAlphaSteps);
        if (steps <= 0)
            return;

        alpha = steps / (float) MapStarAlphaSteps;
        var pixel = layerScale * UIScale;
        var center = MidPointVector;
        var min = _mapStarAnchor - center / pixel;
        var max = _mapStarAnchor + (PixelSize - center) / pixel;

        var minX = (int) MathF.Floor(min.X / MapStarCell);
        var maxX = (int) MathF.Floor(max.X / MapStarCell);
        var minY = (int) MathF.Floor(min.Y / MapStarCell);
        var maxY = (int) MathF.Floor(max.Y / MapStarCell);
        if ((long) (maxX - minX + 1) * (maxY - minY + 1) > MapStarCellLimit)
            return;

        var salt = (uint) seed * 0x632BE5ABu;
        for (var cx = minX; cx <= maxX; cx++)
        {
            for (var cy = minY; cy <= maxY; cy++)
            {
                var hash = MapStarHash((uint) cx ^ salt, (uint) cy + salt);
                var count = (int) (hash % 4u);
                for (var i = 0; i < count; i++)
                {
                    hash = MapStarHash(hash, (uint) i + 0x9E37u);
                    var local = new Vector2((hash & 0xFFFF) / 65535f, (hash >> 16) / 65535f) * MapStarCell;
                    var position = center + (new Vector2(cx * MapStarCell, cy * MapStarCell) + local - _mapStarAnchor) * pixel;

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
                    var fills = _mapStars.Get(color.WithAlpha(color.A * alpha));
                    fills.Add(a); fills.Add(b); fills.Add(c);
                    fills.Add(a); fills.Add(c); fills.Add(d);
                }
            }
        }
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
