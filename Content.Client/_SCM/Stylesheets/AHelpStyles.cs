using Content.Client._SCM.UserInterface.Hud;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using static Robust.Client.UserInterface.StylesheetHelpers;

namespace Content.Client.Stylesheets;

public static class AHelpStyles
{
    public const string Shell = "SCMMenuShell";
    public const string Header = "SCMMenuHeader";
    public const string Title = "SCMMenuTitle";
    public const string TextArea = "SCMMenuTextArea";
    public const string Input = "SCMMenuInput";
    public const string ProfileControl = "SCMMenuProfileControl";
    public const string ProfileControlDanger = "SCMMenuProfileControlDanger";

    internal static void AddWindowRules(List<StyleRule> rules, HudAccent? accent = null)
    {
        var shell = Element<PanelContainer>().Class(Shell);
        var header = Element<PanelContainer>().Class(Header);
        var title = Element<Label>().Class(Title);
        Color? tint = null;
        if (accent is { } id)
        {
            var style = HudAccents.Class(id);
            shell.Class(style);
            header.Class(style);
            title.Class(style);
            tint = HudAccents.Of(id);
        }

        var frame = HudThemeStyles.WindowFrame(tint);
        frame.SetContentMarginOverride(StyleBox.Margin.All, 10);
        var bar = HudThemeStyles.Header(tint, true);
        bar.SetContentMarginOverride(StyleBox.Margin.Vertical, 6);
        rules.Add(shell.Prop(PanelContainer.StylePropertyPanel, frame));
        rules.Add(header.Prop(PanelContainer.StylePropertyPanel, bar));
        rules.Add(title.Prop(Label.StylePropertyFontColor, tint ?? HudPalette.Fg));
    }

    internal static void AddRules(List<StyleRule> rules, IResourceCache resources, StyleBox input)
    {
        AddWindowRules(rules);
        rules.Add(Element<Label>().Class(Title)
            .Prop(Label.StylePropertyFont, LobbyHudStyles.MonoMediumFont(resources, 12)));

        var messages = HudThemeStyles.Flat(HudPalette.Background, HudPalette.Border);
        messages.SetContentMarginOverride(StyleBox.Margin.Horizontal, 7);
        messages.SetContentMarginOverride(StyleBox.Margin.Vertical, 6);
        rules.Add(Element<OutputPanel>().Class(TextArea).Prop(OutputPanel.StylePropertyStyleBox, messages));

        var readOnly = HudThemeStyles.Flat(HudPalette.Panel, HudPalette.LineDim);
        readOnly.SetContentMarginOverride(StyleBox.Margin.Horizontal, 7);
        readOnly.SetContentMarginOverride(StyleBox.Margin.Vertical, 4);
        rules.Add(Element<LineEdit>().Class(Input)
            .Prop(LineEdit.StylePropertyStyleBox, input)
            .Prop("font-color", HudPalette.Text));
        rules.Add(Element<LineEdit>().Class(Input, LineEdit.StyleClassLineEditNotEditable)
            .Prop(LineEdit.StylePropertyStyleBox, readOnly)
            .Prop("font-color", HudPalette.TextDim));
        rules.Add(Element<LineEdit>().Class(Input).Pseudo(LineEdit.StylePseudoClassPlaceholder)
            .Prop("font-color", HudPalette.TextDim));
    }
}
