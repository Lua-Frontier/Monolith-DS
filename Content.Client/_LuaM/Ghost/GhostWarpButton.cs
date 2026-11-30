using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._LuaM.Ghost;

// -- Кнопка телепорта, подкрашенная цветом своей категории
public sealed class GhostWarpButton : ContainerButton
{
    private readonly GhostWarpButtonStyle? _style;
    private readonly Label? _label;

    public NetEntity Target { get; }
    public string SearchText { get; }

    public GhostWarpButton(GhostWarpButtonStyle style, NetEntity target, string text, string searchText, Texture? icon)
    {
        _style = style;
        Target = target;
        SearchText = searchText;

        HorizontalExpand = true;
        MinSize = new Vector2(0, 24);

        var box = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            HorizontalExpand = true,
            SeparationOverride = 5,
        };

        if (icon != null)
        {
            box.AddChild(new TextureRect
            {
                Texture = icon,
                TextureScale = new Vector2(2, 2),
                Stretch = TextureRect.StretchMode.KeepCentered,
                VerticalAlignment = VAlignment.Center,
            });
        }

        _label = new Label
        {
            Text = text,
            ClipText = true,
            HorizontalExpand = true,
            VerticalAlignment = VAlignment.Center,
        };
        box.AddChild(_label);
        AddChild(box);

        DrawModeChanged();
    }

    protected override void DrawModeChanged()
    {
        base.DrawModeChanged();

        // -- Базовый конструктор зовёт этот метод до того, как поля заполнены
        if (_style == null || _label == null)
            return;

        StyleBoxOverride = DrawMode switch
        {
            DrawModeEnum.Hover => _style.Hover,
            DrawModeEnum.Pressed => _style.Pressed,
            _ => _style.Normal,
        };
        _label.FontColorOverride = DrawMode is DrawModeEnum.Hover or DrawModeEnum.Pressed
            ? Color.White
            : HudPalette.Cream;
    }
}

public sealed class GhostWarpButtonStyle
{
    public readonly StyleBox Normal;
    public readonly StyleBox Hover;
    public readonly StyleBox Pressed;

    public GhostWarpButtonStyle(Color color)
    {
        Normal = Box(StyleBoxLamp.Mix(color, HudPalette.Panel, 0.24f), StyleBoxLamp.Mix(color, HudPalette.Border, 0.55f));
        Hover = Box(StyleBoxLamp.Mix(color, HudPalette.Panel, 0.40f), color);
        Pressed = Box(StyleBoxLamp.Mix(color, HudPalette.Panel, 0.58f), color);
    }

    private static StyleBoxFlat Box(Color background, Color border)
    {
        var box = new StyleBoxFlat
        {
            BackgroundColor = background,
            BorderColor = border,
            BorderThickness = new Thickness(3, 1, 1, 1),
        };
        box.SetContentMarginOverride(StyleBox.Margin.Left, 7);
        box.SetContentMarginOverride(StyleBox.Margin.Right, 5);
        box.SetContentMarginOverride(StyleBox.Margin.Vertical, 2);
        return box;
    }
}
