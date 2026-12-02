using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._LuaM.Ghost;

// -- Карточка гостроли, подкрашенная цветом своей категории
public sealed class GhostRoleCard : PanelContainer
{
    public readonly BoxContainer Body;
    public string SearchText { get; }
    public int RoleCount { get; }

    public GhostRoleCard(Color color, string name, string description, int roleCount)
    {
        SearchText = $"{name} {description}";
        RoleCount = roleCount;
        HorizontalExpand = true;
        Margin = new Thickness(0, 0, 0, 4);

        var box = new StyleBoxFlat
        {
            BackgroundColor = StyleBoxLamp.Mix(color, HudPalette.Panel, 0.12f),
            BorderColor = StyleBoxLamp.Mix(color, HudPalette.Border, 0.55f),
            BorderThickness = new Thickness(3, 1, 1, 1),
        };
        box.SetContentMarginOverride(StyleBox.Margin.Left, 9);
        box.SetContentMarginOverride(StyleBox.Margin.Right, 6);
        box.SetContentMarginOverride(StyleBox.Margin.Vertical, 5);
        PanelOverride = box;

        Body = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            HorizontalExpand = true,
        };

        var title = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            HorizontalExpand = true,
        };
        title.AddChild(new Label
        {
            Text = name,
            StyleClasses = { StyleNano.StyleClassLabelKeyText },
            FontColorOverride = HudPalette.Cream,
            HorizontalExpand = true,
            ClipText = true,
        });

        if (roleCount > 1)
        {
            title.AddChild(new Label
            {
                Text = $"×{roleCount}",
                FontColorOverride = color,
                Margin = new Thickness(6, 0, 0, 0),
            });
        }

        Body.AddChild(title);

        var text = new RichTextLabel
        {
            HorizontalExpand = true,
            Margin = new Thickness(0, 2, 0, 5),
        };
        text.SetMessage(description, HudPalette.Text);
        Body.AddChild(text);

        AddChild(Body);
    }
}
