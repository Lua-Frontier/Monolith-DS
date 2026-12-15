using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.Shuttles.UI;

// LuaM: the selected target data for the target block, the target reticle and the hover tag, drawn the same way on the radar and the sector map
public sealed class ContactPanel
{
    public readonly record struct Row(string Label, string Value, Color? Color);

    public EntityUid? Entity;
    public string Title = string.Empty;
    public string Kind = string.Empty;
    public Color Accent = HudPalette.Fg;
    public MapGlyphKind? Glyph;
    public readonly List<Row> Rows = new();
    public TimeSpan NextRefresh;

    public void Clear()
    {
        Entity = null;
        Title = string.Empty;
        Kind = string.Empty;
        Accent = HudPalette.Fg;
        Glyph = null;
        Rows.Clear();
        NextRefresh = TimeSpan.Zero;
    }
}

public static class ContactHud
{
    private static readonly Dictionary<int, string> GroupTexts = new();

    // -- приписка к подписи за спрятанных соседей: « +3»
    public static string GroupText(int count)
    {
        if (!GroupTexts.TryGetValue(count, out var text))
        {
            text = $" +{count}";
            GroupTexts[count] = text;
        }

        return text;
    }

    // -- строки блока цели и списка обновляются по таймеру; одинаковый текст не перезаписываем, чтобы не пересчитывать раскладку
    public static void SetText(Label label, string text)
    {
        if (label.Text != text)
            label.Text = text;
    }

    // -- захват цели: от 0 до 1 за lockTime секунд, с замедлением к концу
    public static float LockIn(TimeSpan elapsed, float lockTime)
    {
        var t = Math.Clamp((float) elapsed.TotalSeconds / lockTime, 0f, 1f);
        return 1f - (1f - t) * (1f - t);
    }

    public static string Distance(float metres)
    {
        return metres < 1000f
            ? Loc.GetString("shuttle-contact-distance-m", ("value", (int) MathF.Round(metres)))
            : Loc.GetString("shuttle-contact-distance-km", ("value", (metres / 1000f).ToString("0.0")));
    }

    // -- уголки вокруг выбранной цели; при захвате они сходятся к ней
    public static void Reticle(DrawingHandleScreen handle, UIBox2 area, Color color, float scale, float lockIn)
    {
        var grow = (4f + 10f * (1f - lockIn)) * scale;
        var box = new UIBox2(area.TopLeft - new Vector2(grow), area.BottomRight + new Vector2(grow));
        var length = MathF.Min(9f * scale, MathF.Min(box.Width, box.Height) * 0.35f);
        var alpha = 0.45f + 0.55f * lockIn;
        var line = color.WithAlpha(color.A * alpha);
        var shadow = Color.Black.WithAlpha(0.5f * alpha);

        for (var i = 0; i < 4; i++)
        {
            var corner = new Vector2(i % 2 == 0 ? box.Left : box.Right, i < 2 ? box.Top : box.Bottom);
            var dx = i % 2 == 0 ? length : -length;
            var dy = i < 2 ? length : -length;
            var offset = new Vector2(scale, scale);
            handle.DrawLine(corner + offset, corner + new Vector2(dx, 0f) + offset, shadow);
            handle.DrawLine(corner + offset, corner + new Vector2(0f, dy) + offset, shadow);
            handle.DrawLine(corner, corner + new Vector2(dx, 0f), line);
            handle.DrawLine(corner, corner + new Vector2(0f, dy), line);
            handle.DrawLine(corner + new Vector2(0f, i < 2 ? scale : -scale), corner + new Vector2(dx, i < 2 ? scale : -scale), line);
        }
    }

    // -- стрелка у края, когда выбранная цель за экраном
    public static void EdgeArrow(DrawingHandleScreen handle, Vector2 tip, Vector2 direction, Color color, float scale, Vector2[] scratch)
    {
        var side = new Vector2(-direction.Y, direction.X);
        var s = 8f * scale;
        scratch[0] = tip + direction * s * 0.6f;
        scratch[1] = tip - direction * s * 0.7f + side * s * 0.75f;
        scratch[2] = tip - direction * s * 0.35f;
        scratch[3] = tip - direction * s * 0.7f - side * s * 0.75f;
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, scratch.AsSpan(0, 4), color);
    }

    // -- короткая подпись при наведении: сбоку и выше цели, чтобы её не закрывать
    public static void HoverTag(DrawingHandleScreen handle, Font font, UIBox2 area, string name, string distance, Color nameColor, UIBox2 bounds, float scale)
    {
        var pad = 3f * scale;
        var gap = 6f * scale;
        var nameSize = handle.GetDimensions(font, name, scale);
        var distanceSize = handle.GetDimensions(font, distance, scale);
        var spacing = 6f * scale;
        var size = new Vector2(nameSize.X + spacing + distanceSize.X + pad * 2f, MathF.Max(nameSize.Y, distanceSize.Y) + pad * 2f);

        UIBox2 box = default;
        var found = false;
        for (var i = 0; i < 4 && !found; i++)
        {
            var topLeft = i switch
            {
                0 => new Vector2(area.Right + gap, area.Top - gap - size.Y),
                1 => new Vector2(area.Left - gap - size.X, area.Top - gap - size.Y),
                2 => new Vector2(area.Right + gap, area.Bottom + gap),
                _ => new Vector2(area.Left - gap - size.X, area.Bottom + gap),
            };

            box = UIBox2.FromDimensions(topLeft, size);
            found = box.Left >= bounds.Left && box.Top >= bounds.Top && box.Right <= bounds.Right && box.Bottom <= bounds.Bottom;
        }

        if (!found)
        {
            var topLeft = Vector2.Clamp(new Vector2(area.Right + gap, area.Top - gap - size.Y), bounds.TopLeft,
                Vector2.Max(bounds.TopLeft, bounds.BottomRight - size));
            box = UIBox2.FromDimensions(topLeft, size);
        }

        handle.DrawRect(box, HudPalette.Background.WithAlpha(0.82f));
        handle.DrawRect(box, HudPalette.Border, false);
        handle.DrawString(font, box.TopLeft + new Vector2(pad), name, scale, nameColor);
        handle.DrawString(font, box.TopLeft + new Vector2(pad + nameSize.X + spacing, pad), distance, scale, HudPalette.TextDim);
    }
}
