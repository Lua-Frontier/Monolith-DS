using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using static Robust.Client.UserInterface.StylesheetHelpers;

namespace Content.Client._SCM.RpPanel;

public static class RpPanelStyles
{
    public const string Section = "RpPanelSection";
    public const string List = "RpPanelList";
    public const string IconFrame = "RpPanelIconFrame";
    public const string Accent = "RpPanelAccent";
    public const string AccentDanger = "RpPanelAccentDanger";
    public const string Category = "RpPanelCategory";
    public const string Option = "RpPanelOption";
    public const string Text = "RpPanelText";
    public const string Muted = "RpPanelMuted";
    public const string Heading = "RpPanelHeading";
    public const string Toggle = "RpPanelToggle";

    public static readonly Color HeaderBg = Color.FromHex("#202631F5");
    public static readonly Color HeaderBorder = Color.FromHex("#5D6A7C");
    public static readonly Color ControlBg = Color.FromHex("#111923F0");
    public static readonly Color ControlBorder = Color.FromHex("#2D4757");
    public static readonly Color HoverBg = Color.FromHex("#162638F4");
    public static readonly Color HoverBorder = Color.FromHex("#1D7E9D");
    public static readonly Color PressedBg = Color.FromHex("#18344AF5");
    public static readonly Color PressedBorder = Color.FromHex("#2EA7D0");
    public static readonly Color DisabledBg = Color.FromHex("#10161FC8");
    public static readonly Color DisabledBorder = Color.FromHex("#293844");
    public static readonly Color InputBg = Color.FromHex("#0D1219F6");
    public static readonly Color TextColor = Color.FromHex("#F1F3F6");
    public static readonly Color TextMuted = Color.FromHex("#9BA6AD");
    public static readonly Color TextPlaceholder = Color.FromHex("#7A8590");
    public static readonly Color AccentColor = Color.FromHex("#4EC6E8");
    public static readonly Color DangerColor = Color.FromHex("#F85149");

    // SCM-start
    public static StyleRule[] GetRules(IResourceCache resCache)
    {
        var inset = HudThemeStyles.Flat(InputBg, ControlBorder);
        var category = new StyleBoxFlat
        {
            BackgroundColor = HeaderBg,
            BorderColor = HeaderBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            ContentMarginLeftOverride = 4,
            ContentMarginRightOverride = 8,
        };
        category.SetContentMarginOverride(StyleBox.Margin.Vertical, 6);

        var option = HudThemeStyles.Flat(ControlBg, ControlBorder);
        option.SetContentMarginOverride(StyleBox.Margin.Vertical, 4);
        option.SetContentMarginOverride(StyleBox.Margin.Horizontal, 9);

        var pressedToggle = ButtonState<Button>(Toggle, ContainerButton.StylePseudoClassPressed,
            option, HoverBorder.WithAlpha(0.55f), AccentColor);

        return
        [
            Panel(Section, HudThemeStyles.Flat(ControlBg, ControlBorder)),
            Panel(List, inset),
            Panel(IconFrame, inset),
            Panel(Accent, new StyleBoxFlat(AccentColor)),
            Panel(AccentDanger, new StyleBoxFlat(DangerColor)),

            Element<ContainerButton>().Class(Category).Prop(ContainerButton.StylePropertyStyleBox, category),
            ButtonState<ContainerButton>(Category, ContainerButton.StylePseudoClassHover, category, HoverBg, HoverBorder),
            ButtonState<ContainerButton>(Category, ContainerButton.StylePseudoClassPressed, category, PressedBg, PressedBorder),

            Element<OptionButton>().Class(Option).Prop(ContainerButton.StylePropertyStyleBox, option),
            ButtonState<OptionButton>(Option, ContainerButton.StylePseudoClassHover, option, HoverBg, HoverBorder),
            ButtonState<OptionButton>(Option, ContainerButton.StylePseudoClassPressed, option, PressedBg, PressedBorder),
            ButtonState<OptionButton>(Option, ContainerButton.StylePseudoClassDisabled, option, DisabledBg, DisabledBorder),

            Element<Label>().Class(Text)
                .Prop(Label.StylePropertyFontColor, TextColor),
            Element<Label>().Class(Muted)
                .Prop(Label.StylePropertyFontColor, TextMuted),
            Element<Label>().Class(Heading)
                .Prop(Label.StylePropertyFont, resCache.NotoStack(variation: "Bold", size: 12))
                .Prop(Label.StylePropertyFontColor, TextColor),

            pressedToggle,
            Child().Parent(pressedToggle.Selector).Child(Element<Label>())
                .Prop(Label.StylePropertyFont, resCache.NotoStack(variation: "Bold"))
                .Prop(Label.StylePropertyFontColor, TextColor),
        ];
    }

    private static StyleRule Panel(string styleClass, StyleBoxFlat box) =>
        Element<PanelContainer>().Class(styleClass).Prop(PanelContainer.StylePropertyPanel, box);

    private static StyleRule ButtonState<T>(
        string styleClass, string pseudoClass, StyleBoxFlat layout, Color background, Color border)
        where T : ContainerButton
    {
        var box = new StyleBoxFlat(layout) { BackgroundColor = background, BorderColor = border };
        return Element<T>().Class(styleClass).Pseudo(pseudoClass).Prop(ContainerButton.StylePropertyStyleBox, box);
    }
    // SCM-end
}
