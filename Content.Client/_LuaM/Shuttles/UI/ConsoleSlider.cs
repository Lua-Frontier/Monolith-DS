using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;

namespace Content.Client.Shuttles.UI;

// LuaM: переключатель-слайдер, как режимы движения шаттла: одна полоса, подсветка стоит под выбранным пунктом
public sealed class ConsoleSlider : Control
{
    private readonly List<Control> _segments = new();
    private readonly StyleBoxLamp _lamp = new(HudPalette.Fg, StyleBoxLamp.Lit.Fill);
    private readonly Font _font;
    private int _selected;
    private bool _hovered;

    public event Action<int>? OnSelected;

    // -- значкам сегментов нужен цвет по выбору
    public event Action<int, Color>? OnSegmentColor;

    public int Selected
    {
        get => _selected;
        set
        {
            value = Math.Clamp(value, 0, Math.Max(0, _segments.Count - 1));
            if (value == _selected)
                return;

            _selected = value;
            UpdateColors();
        }
    }

    public ConsoleSlider() : this(8)
    {
    }

    public ConsoleSlider(int fontSize)
    {
        MouseFilter = MouseFilterMode.Stop;
        HorizontalExpand = true;
        MinHeight = 22;
        _font = LobbyHudStyles.MonoFont(IoCManager.Resolve<IResourceCache>(), fontSize, true);
    }

    public void AddText(string text, string? tooltip = null)
    {
        var label = new Label
        {
            Text = text.ToUpperInvariant(),
            Align = Label.AlignMode.Center,
            VAlign = Label.VAlignMode.Center,
            MouseFilter = tooltip == null ? MouseFilterMode.Ignore : MouseFilterMode.Pass,
            FontOverride = _font,
            ToolTip = tooltip,
        };
        AddSegment(label);
    }

    public void AddIcon(Control icon, string tooltip)
    {
        icon.MouseFilter = MouseFilterMode.Pass;
        icon.ToolTip = tooltip;
        AddSegment(icon);
    }

    private void AddSegment(Control control)
    {
        _segments.Add(control);
        AddChild(control);
        UpdateColors();
    }

    private void UpdateColors()
    {
        for (var i = 0; i < _segments.Count; i++)
        {
            var color = i == _selected ? HudPalette.Void : HudPalette.TextDim;
            if (_segments[i] is Label label)
                label.FontColorOverride = color;
            else
                OnSegmentColor?.Invoke(i, color);
        }
    }

    public void RefreshColors()
    {
        UpdateColors();
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var h = 0f;
        foreach (var segment in _segments)
        {
            segment.Measure(new Vector2(float.PositiveInfinity, float.PositiveInfinity));
            h = MathF.Max(h, segment.DesiredSize.Y);
        }

        return new Vector2(0, h + 8);
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        if (_segments.Count == 0)
            return finalSize;

        var w = (finalSize.X - 4) / _segments.Count;
        var h = finalSize.Y - 4;
        for (var i = 0; i < _segments.Count; i++)
        {
            var segment = _segments[i];
            if (segment is Label)
            {
                segment.Arrange(UIBox2.FromDimensions(2 + w * i, 2, w, h));
                continue;
            }

            // -- значок ставится ровно в центр ячейки, по целым пикселям
            var size = segment.DesiredSize;
            var x = MathF.Round(2 + w * i + (w - size.X) * 0.5f);
            var y = MathF.Round(2 + (h - size.Y) * 0.5f);
            segment.Arrange(UIBox2.FromDimensions(x, y, size.X, size.Y));
        }

        return finalSize;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        if (_segments.Count == 0)
            return;

        var px = MathF.Max(1, MathF.Round(UIScale));
        var box = new UIBox2(Vector2.Zero, PixelSize);
        handle.DrawRect(box, HudPalette.Background);
        StyleBoxHud.DrawFrame(handle, box, px, _hovered ? HudPalette.BorderBright : HudPalette.Border);

        var inner = new UIBox2(box.Left + 2 * px, box.Top + 2 * px, box.Right - 2 * px, box.Bottom - 2 * px);
        var w = inner.Width / _segments.Count;
        for (var i = 1; i < _segments.Count; i++)
        {
            var x = MathF.Round(inner.Left + w * i);
            handle.DrawRect(new UIBox2(x, inner.Top + 4 * px, x + px, inner.Bottom - 4 * px), HudPalette.LineDim);
        }

        var lit = new UIBox2(MathF.Round(inner.Left + w * _selected), inner.Top, MathF.Round(inner.Left + w * (_selected + 1)), inner.Bottom);
        _lamp.Draw(handle, lit, UIScale);
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick || _segments.Count == 0)
            return;

        args.Handle();
        var px = MathF.Max(1, MathF.Round(UIScale));
        var w = (PixelSize.X - 4 * px) / _segments.Count;
        if (w <= 0)
            return;

        var index = Math.Clamp((int) ((args.RelativePixelPosition.X - 2 * px) / w), 0, _segments.Count - 1);
        if (index == _selected)
            return;

        _selected = index;
        UpdateColors();
        OnSelected?.Invoke(index);
    }

    protected override void MouseEntered()
    {
        base.MouseEntered();
        _hovered = true;
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hovered = false;
    }
}
