using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

// LuaM: «Навигатор»: подписи колец и шкала масштаба
public sealed partial class ShuttleMapControl
{
    private static readonly float[] MapScaleSteps = [500f, 1000f, 2000f, 5000f, 10000f];

    public bool ShowRings = true;
    public bool ShowNebulae = true;

    private static readonly Color MapRingLabelColor = Color.FromHex("#3A4448");
    private static readonly Color MapExclusionColor = Color.FromHex("#E5533D");
    private static readonly Color MapBackgroundColor = Color.FromHex("#03060A");

    private readonly Dictionary<(string, int), string> _mapRingTexts = new();

    private void DrawMapNavigator(DrawingHandleScreen handle)
    {
        DrawMapRingLabels(handle);
        DrawMapScaleBar(handle);
    }

    private void DrawMapScaleBar(DrawingHandleScreen handle)
    {
        var scale = MinimapScale;
        if (scale <= 0f)
            return;

        var maxPixels = MathF.Min(PixelWidth * 0.25f, 160f * UIScale);
        var metres = MapScaleSteps[0];
        foreach (var step in MapScaleSteps)
        {
            if (step * scale <= maxPixels)
                metres = step;
        }

        var length = metres * scale;
        var margin = 8f * UIScale;
        var textHeight = MapMeasure(handle, "0").Y;
        // -- над строкой координат
        var y = PixelHeight - margin - textHeight * 2f - 6f * UIScale;
        var left = new Vector2(margin, y);
        var right = left + new Vector2(length, 0f);
        var tick = 4f * UIScale;
        var color = HudPalette.TextDim;

        handle.DrawLine(left, right, color);
        handle.DrawLine(left, left - new Vector2(0f, tick), color);
        handle.DrawLine(right, right - new Vector2(0f, tick), color);
        var mid = (left + right) * 0.5f;
        handle.DrawLine(mid, mid - new Vector2(0f, tick * 0.6f), color);

        var label = metres < 1000f
            ? Loc.GetString("shuttle-map-scale-km", ("value", metres / 1000.0))
            : Loc.GetString("shuttle-map-scale-km", ("value", (int) (metres / 1000f)));
        MapText(handle, left + new Vector2(0f, 2f * UIScale), "0", color);
        var size = MapMeasure(handle, label);
        MapText(handle, right + new Vector2(-size.X * 0.5f, 2f * UIScale), label, color);
    }

    // -- подпись кольца в ближайшей к центру экрана точке окружности
    private void DrawMapRingLabels(DrawingHandleScreen handle)
    {
        if (_mapZones.Count == 0 || FtlMode)
            return;

        var matty = Matrix3Helpers.CreateInverseTransform(Offset, Angle.Zero);
        var screenCentre = new Vector2(PixelWidth, PixelHeight) * 0.5f;
        var bounds = new UIBox2(4f, 4f, PixelWidth - 4f, PixelHeight - 4f);
        foreach (var zone in _mapZones)
        {
            var centre = MapToScreen(zone.Centre, matty);
            var radius = zone.Radius * MinimapScale;
            if (radius < 40f * UIScale)
                continue;

            var dir = screenCentre - centre;
            dir = dir.LengthSquared() < 1f ? new Vector2(0f, -1f) : Vector2.Normalize(dir);
            var point = centre + dir * radius;
            if (!bounds.Contains(point))
                continue;

            var text = MapRingText(zone.Name, zone.Radius);
            var size = MapMeasure(handle, text);
            var pos = point + new Vector2(-size.X * 0.5f, -size.Y - 3f * UIScale);
            pos.X = Math.Clamp(pos.X, 4f, MathF.Max(4f, PixelWidth - size.X - 4f));
            pos.Y = Math.Clamp(pos.Y, 4f, MathF.Max(4f, PixelHeight - size.Y - 4f));
            handle.DrawString(_mapMonoFont!, pos, text, UIScale, MapRingLabelColor);
        }
    }

    private string MapRingText(string name, float radius)
    {
        var key = (name, (int) radius);
        if (_mapRingTexts.TryGetValue(key, out var text))
            return text;

        // -- коротко: «ВНУТРЕННЕЕ · 7,5 км», слово «кольцо» лишнее
        var shortName = name.ToUpperInvariant().Replace(Loc.GetString("shuttle-map-ring-word").ToUpperInvariant(), string.Empty).Trim();
        var value = Math.Round(radius / 1000.0, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace(".", Loc.GetString("shuttle-map-decimal-separator"));
        text = Loc.GetString("shuttle-map-ring-label", ("name", shortName), ("value", value));
        _mapRingTexts[key] = text;
        return text;
    }
}
