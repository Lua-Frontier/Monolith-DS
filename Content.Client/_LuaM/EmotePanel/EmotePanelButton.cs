using System.Numerics;
using System.Text;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._LuaM.EmotePanel;

public sealed class EmotePanelButton : Button
{
    private const string Ellipsis = "…";

    private readonly string _fullText;
    private readonly string? _details;

    public EmotePanelButton(string text, string? details = null, Texture? icon = null)
    {
        _fullText = text;
        _details = details;
        Text = text;
        ToolTip = details;
        ClipText = true;
        HorizontalExpand = true;
        Label.OnResized += Fit;

        if (icon == null)
            return;

        Label.Margin = new Thickness(20, 0, 0, 0);
        AddChild(new TextureRect
        {
            Texture = icon,
            TextureScale = new Vector2(0.5f, 0.5f),
            HorizontalAlignment = HAlignment.Left,
            VerticalAlignment = VAlignment.Center,
            MouseFilter = MouseFilterMode.Ignore,
        });
    }

    private void Fit()
    {
        if (!Label.TryGetStyleProperty<Font>(Label.StylePropertyFont, out var font))
            return;

        var fits = TextWidth(font, _fullText) <= Label.PixelWidth;
        Text = fits ? _fullText : Shorten(font);
        ToolTip = fits ? _details : _details == null ? _fullText : $"{_fullText}\n{_details}";
    }

    private string Shorten(Font font)
    {
        var width = TextWidth(font, Ellipsis);
        var result = new StringBuilder();
        foreach (var rune in _fullText.EnumerateRunes())
        {
            width += font.GetCharMetrics(rune, UIScale)?.Advance ?? 0;
            if (width > Label.PixelWidth)
                break;

            result.Append(rune.ToString());
        }

        return result.ToString().TrimEnd() + Ellipsis;
    }

    private float TextWidth(Font font, string text)
    {
        var width = 0f;
        foreach (var rune in text.EnumerateRunes())
        {
            width += font.GetCharMetrics(rune, UIScale)?.Advance ?? 0;
        }

        return width;
    }
}
