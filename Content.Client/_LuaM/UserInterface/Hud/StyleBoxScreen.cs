using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client._LuaM.UserInterface.Hud;

// LuaM: the kit's sunken screen. Unpowered it gets the -45° hatching; the phosphor scanlines are always there.
public sealed class StyleBoxScreen : StyleBox
{
    public Color BackgroundColor { get; set; } = HudPalette.Background;
    public Color BorderColor { get; set; } = HudPalette.LineDim;
    public Color ScanlineColor { get; set; } = HudPalette.Fg.WithAlpha(0.035f);
    public Color HatchColor { get; set; } = Color.White.WithAlpha(0.025f);
    public float HatchPeriod { get; set; } = 5;
    public bool Unpowered { get; set; }

    protected override void DoDraw(DrawingHandleScreen handle, UIBox2 box, float uiScale)
    {
        box = new UIBox2(MathF.Round(box.Left), MathF.Round(box.Top), MathF.Round(box.Right), MathF.Round(box.Bottom));
        if (box.Width <= 0 || box.Height <= 0)
            return;

        handle.DrawRect(box, BackgroundColor);

        if (Unpowered)
        {
            // -- линии x + y = c: идут вверх-вправо, отсекаются по краям экрана
            var period = MathF.Max(3, MathF.Round(HatchPeriod * uiScale));
            for (var c = box.Left + box.Top + period; c < box.Right + box.Bottom; c += period)
            {
                var x0 = MathF.Max(box.Left, c - box.Bottom);
                var x1 = MathF.Min(box.Right, c - box.Top);
                if (x1 <= x0)
                    continue;

                handle.DrawLine(new Vector2(x0, c - x0), new Vector2(x1, c - x1), HatchColor);
            }
        }

        var scan = MathF.Max(3, MathF.Round(3 * uiScale));
        for (var y = box.Top + scan - 1; y < box.Bottom; y += scan)
            handle.DrawRect(new UIBox2(box.Left, y, box.Right, y + 1), ScanlineColor);

        StyleBoxHud.DrawFrame(handle, box, MathF.Max(1, MathF.Round(uiScale)), BorderColor);
    }
}
