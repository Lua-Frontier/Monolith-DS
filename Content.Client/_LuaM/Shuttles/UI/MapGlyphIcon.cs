using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client._LuaM.UserInterface.Hud;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;

namespace Content.Client.Shuttles.UI;

// LuaM: значок объекта карты в интерфейсе: список, фильтр, блок объекта
public sealed class MapGlyphIcon : Control
{
    private readonly List<Vector2> _fill = new();

    public MapGlyphKind Kind;
    public Color Color;

    public MapGlyphIcon() : this(MapGlyphKind.Unknown, HudPalette.TextDim)
    {
    }

    public MapGlyphIcon(MapGlyphKind kind, Color color)
    {
        Kind = kind;
        Color = color;
        MinSize = new Vector2(12f, 12f);
        MaxSize = new Vector2(12f, 12f);
        HorizontalAlignment = HAlignment.Center;
        VerticalAlignment = VAlignment.Center;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);

        _fill.Clear();
        var center = new Vector2(PixelWidth * 0.5f, PixelHeight * 0.5f);
        MapGlyphs.Append(_fill, Kind, center, MathF.Min(PixelWidth, PixelHeight) * 0.5f, new Vector2(0f, -1f));

        if (_fill.Count > 0)
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, CollectionsMarshal.AsSpan(_fill), Color);
    }
}
