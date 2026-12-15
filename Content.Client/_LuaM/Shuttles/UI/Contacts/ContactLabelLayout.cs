using System.Numerics;

namespace Content.Client.Shuttles.UI;

// LuaM: label placement shared by the radar and the sector map.
// Labels are placed from the most important contact down; a label that finds no free spot is hidden,
// unless it is important (stations, POI, the selected target), then it takes the first spot inside the bounds.
public sealed class ContactLabelLayout
{
    public enum Side : byte
    {
        Right,
        Left,
        Below,
        Above,
    }

    private readonly List<UIBox2> _taken = new();
    private UIBox2 _bounds;

    public UIBox2 Bounds => _bounds;

    public void Begin(UIBox2 bounds)
    {
        _taken.Clear();
        _bounds = bounds;
    }

    public void Reserve(UIBox2 box)
    {
        _taken.Add(box);
    }

    public bool InBounds(UIBox2 box)
    {
        return box.Left >= _bounds.Left && box.Top >= _bounds.Top && box.Right <= _bounds.Right && box.Bottom <= _bounds.Bottom;
    }

    public bool Fits(UIBox2 box)
    {
        if (!InBounds(box))
            return false;

        foreach (var taken in _taken)
        {
            if (taken.Intersects(box))
                return false;
        }

        return true;
    }

    public bool TryPlace(UIBox2 area, Vector2 size, float gap, bool force, out UIBox2 placed, out Side side)
    {
        for (var i = 0; i < 8; i++)
        {
            var box = Candidate(area, size, gap, i, out side);
            if (!Fits(box))
                continue;

            _taken.Add(box);
            placed = box;
            return true;
        }

        if (force)
        {
            // -- важная подпись в тесной группе: ищем свободную строку выше или ниже
            var step = size.Y + 1f;
            for (var k = 1; k <= 6; k++)
            {
                for (var s = 0; s < 4; s++)
                {
                    var box = Candidate(area, size, gap, s < 2 ? 0 : 1, out side);
                    box = box.Translated(new Vector2(0f, (s % 2 == 0 ? k : -k) * step));
                    if (!Fits(box))
                        continue;

                    _taken.Add(box);
                    placed = box;
                    return true;
                }
            }

            for (var i = 0; i < 8; i++)
            {
                var box = Candidate(area, size, gap, i, out side);
                if (!InBounds(box))
                    continue;

                _taken.Add(box);
                placed = box;
                return true;
            }
        }

        placed = default;
        side = Side.Right;
        return false;
    }

    // -- сначала по бокам у самой метки, потом по углам, потом чуть дальше
    private static UIBox2 Candidate(UIBox2 area, Vector2 size, float gap, int index, out Side side)
    {
        var center = area.Center;
        var far = gap * 4f;
        Vector2 topLeft;
        switch (index)
        {
            case 0:
                side = Side.Right;
                topLeft = new Vector2(area.Right + gap, center.Y - size.Y * 0.5f);
                break;
            case 1:
                side = Side.Left;
                topLeft = new Vector2(area.Left - gap - size.X, center.Y - size.Y * 0.5f);
                break;
            case 2:
                side = Side.Below;
                topLeft = new Vector2(center.X - size.X * 0.5f, area.Bottom + gap);
                break;
            case 3:
                side = Side.Above;
                topLeft = new Vector2(center.X - size.X * 0.5f, area.Top - gap - size.Y);
                break;
            case 4:
                side = Side.Right;
                topLeft = new Vector2(area.Right + gap, area.Top - size.Y);
                break;
            case 5:
                side = Side.Left;
                topLeft = new Vector2(area.Left - gap - size.X, area.Top - size.Y);
                break;
            case 6:
                side = Side.Right;
                topLeft = new Vector2(area.Right + gap, area.Bottom);
                break;
            default:
                side = Side.Right;
                topLeft = new Vector2(area.Right + far, center.Y - size.Y * 0.5f);
                break;
        }

        return UIBox2.FromDimensions(topLeft, size);
    }

    public static float AlignX(UIBox2 box, Side side, float width)
    {
        return side switch
        {
            Side.Right => box.Left,
            Side.Left => box.Right - width,
            _ => box.Left + (box.Width - width) * 0.5f,
        };
    }
}
