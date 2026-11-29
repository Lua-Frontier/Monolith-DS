using System.Linq;
using Content.Client._LuaM.UserInterface.Hud;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Utility;

namespace Content.Client._LuaM.Botany.UI;

/// <summary>
/// Shared pieces of the plant analyzer and hydroponics tray windows.
/// </summary>
public static class BotanyUiHelpers
{
    public static readonly Color Health = Color.FromHex("#E06C75");
    public static readonly Color Growth = Color.FromHex("#98C379");
    public static readonly Color Temperature = Color.FromHex("#E06C75");
    public static readonly Color Pressure = Color.FromHex("#61AFEF");
    public static readonly Color Light = Color.FromHex("#E3D26F");
    public static readonly Color Water = Color.FromHex("#56B6C2");
    public static readonly Color Nutrients = Color.FromHex("#E5C07B");
    public static readonly Color Weeds = Color.FromHex("#7AAB55");
    public static readonly Color Pests = Color.FromHex("#D19A66");
    public static readonly Color Toxins = Color.FromHex("#C678DD");

    /// <summary>
    /// Replaces the contents of a list with bulleted lines of markup, or a dim note when there are none.
    /// </summary>
    public static void SetLines(Control container, IEnumerable<string> lines, string emptyLoc)
    {
        container.RemoveAllChildren();
        var any = false;
        foreach (var line in lines.Where(line => !string.IsNullOrEmpty(line)))
        {
            any = true;
            var label = new RichTextLabel { Margin = new Thickness(4, 1) };
            label.SetMessage(FormattedMessage.FromMarkupPermissive($"[bullet/][font size=11]{line}[/font]"), tagsAllowed: null);
            container.AddChild(label);
        }

        if (!any)
            container.AddChild(new Label { Text = Loc.GetString(emptyLoc), StyleClasses = { "LuaMConsoleCaption" } });
    }

    /// <summary>
    /// Adds a "name: amount" row with a colored marker on its right side.
    /// </summary>
    public static void AddEntry(Control container, string name, string amount, Color color)
    {
        var row = new PanelContainer
        {
            PanelOverride = new StyleBoxFlat { BackgroundColor = HudPalette.PanelRaised },
            Margin = new Thickness(0, 0, 0, 2),
        };
        var box = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
        box.AddChild(new Label { Text = $"{name}: ", StyleClasses = { "LuaMConsoleValue" }, Margin = new Thickness(4, 1, 0, 1) });
        box.AddChild(new Label { Text = amount, StyleClasses = { "LuaMConsoleCaption" }, HorizontalExpand = true });
        box.AddChild(new PanelContainer
        {
            PanelOverride = new StyleBoxFlat { BackgroundColor = color },
            SetWidth = 3,
            VerticalExpand = true,
        });
        row.AddChild(box);
        container.AddChild(row);
    }

    /// <summary>
    /// Adds the dim note shown by an empty list.
    /// </summary>
    public static void AddEmpty(Control container, string emptyLoc)
    {
        container.AddChild(new Label { Text = Loc.GetString(emptyLoc), StyleClasses = { "LuaMConsoleCaption" } });
    }
}
