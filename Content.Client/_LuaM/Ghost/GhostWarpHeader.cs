using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._LuaM.Ghost;

// -- Заголовок категории в окне телепорта: полоса цвета категории со стрелкой сворачивания
public sealed class GhostWarpHeader : ContainerButton
{
    private readonly Color _color;
    private readonly StyleBoxFlat? _box;
    private readonly Label? _arrow;
    private readonly Label? _title;
    private bool _expanded = true;

    public GhostWarpHeader(Color color)
    {
        _color = color;
        _box = new StyleBoxFlat { BorderThickness = new Thickness(3, 1, 1, 1) };
        _box.SetContentMarginOverride(StyleBox.Margin.Left, 6);
        _box.SetContentMarginOverride(StyleBox.Margin.Right, 6);
        _box.SetContentMarginOverride(StyleBox.Margin.Vertical, 2);
        StyleBoxOverride = _box;

        HorizontalExpand = true;
        MinSize = new Vector2(0, 26);
        Margin = new Thickness(0, 5, 0, 2);

        var row = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            HorizontalExpand = true,
            SeparationOverride = 6,
        };

        _arrow = new Label
        {
            MinWidth = 12,
            VerticalAlignment = VAlignment.Center,
        };
        _title = new Label
        {
            StyleClasses = { StyleBase.StyleClassLabelHeading },
            ClipText = true,
            HorizontalExpand = true,
            VerticalAlignment = VAlignment.Center,
        };

        row.AddChild(_arrow);
        row.AddChild(_title);
        AddChild(row);

        UpdateLook();
    }

    public string? Title
    {
        get => _title?.Text;
        set
        {
            if (_title != null)
                _title.Text = value;
        }
    }

    public bool Expanded
    {
        get => _expanded;
        set
        {
            _expanded = value;
            UpdateLook();
        }
    }

    protected override void DrawModeChanged()
    {
        base.DrawModeChanged();
        UpdateLook();
    }

    private void UpdateLook()
    {
        // -- Базовый конструктор зовёт DrawModeChanged до того, как поля заполнены
        if (_box == null || _arrow == null || _title == null)
            return;

        var hovered = DrawMode is DrawModeEnum.Hover or DrawModeEnum.Pressed;
        _box.BackgroundColor = StyleBoxLamp.Mix(_color, HudPalette.Panel, hovered ? 0.36f : 0.18f);
        _box.BorderColor = hovered ? _color : StyleBoxLamp.Mix(_color, HudPalette.Border, 0.55f);

        _arrow.Text = _expanded ? "▼" : "►";
        _arrow.FontColorOverride = _color;
        _title.FontColorOverride = hovered ? Color.White : _color;
    }
}
