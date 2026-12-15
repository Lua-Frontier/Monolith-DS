using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.Client.Shuttles.UI;

// LuaM: the selected target in the console's right column, the same kit panel on NAV and MAP.
// The radar or the map fills a ContactPanel, this block only shows it; the host puts its buttons in Buttons.
// With nothing selected the screen goes unpowered (hatched, "no target") but keeps its size, so the column never jumps.
public sealed class ContactTargetBlock : PanelContainer
{
    private const int MaxRows = 6;
    private const string Blank = " ";

    private readonly Label _caption;
    private readonly Label _kind;
    private readonly Label _title;
    private readonly MapGlyphIcon _glyph = new() { Visible = false, Margin = new Thickness(0, 0, 6, 0) };
    private readonly Label _empty;
    private readonly BoxContainer _data;
    private readonly StyleBoxScreen _screen = new();
    private readonly Label[] _keys = new Label[MaxRows];
    private readonly Label[] _values = new Label[MaxRows];
    private TimeSpan _shown = TimeSpan.MinValue;
    private EntityUid? _shownEntity;
    private bool _powered = true;

    public readonly BoxContainer Buttons;

    public EntityUid? Entity => _shownEntity;

    public string Caption
    {
        get => _caption.Text ?? string.Empty;
        set => _caption.Text = value;
    }

    public string EmptyText
    {
        get => _empty.Text ?? string.Empty;
        set => _empty.Text = value;
    }

    public ContactTargetBlock()
    {
        PanelOverride = HudThemeStyles.Flat(HudPalette.Panel, HudPalette.LineDim);
        HorizontalExpand = true;

        var box = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical };

        var header = HudThemeStyles.Header(null, true);
        header.Inset = 0;
        var head = new PanelContainer { PanelOverride = header };
        var headRow = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 6 };
        _caption = new Label { StyleClasses = { ConsoleStyles.HeaderLabel }, HorizontalExpand = true };
        _kind = new Label { StyleClasses = { ConsoleStyles.Key }, VAlign = Label.VAlignMode.Center };
        headRow.AddChild(_caption);
        headRow.AddChild(_kind);
        head.AddChild(headRow);
        box.AddChild(head);

        var screen = new PanelContainer { PanelOverride = _screen, Margin = new Thickness(5, 5, 5, 0) };
        _data = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            Margin = new Thickness(7, 4, 7, 5),
            SeparationOverride = 1,
        };
        _title = new Label { StyleClasses = { ConsoleStyles.Value }, ClipText = true, FontColorOverride = HudPalette.Cream, Text = Blank };
        _title.HorizontalExpand = true;
        _data.AddChild(new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, Children = { _glyph, _title } });

        var grid = new GridContainer { Columns = 2, HorizontalExpand = true };
        for (var i = 0; i < MaxRows; i++)
        {
            _keys[i] = new Label { StyleClasses = { ConsoleStyles.Key }, Text = Blank };
            _values[i] = new Label
            {
                StyleClasses = { ConsoleStyles.Value },
                HorizontalExpand = true,
                Align = Label.AlignMode.Right,
                ClipText = true,
                Text = Blank,
            };
            grid.AddChild(_keys[i]);
            grid.AddChild(_values[i]);
        }

        _data.AddChild(grid);
        screen.AddChild(_data);

        // -- надпись заглушки поверх пустых строк: строки держат высоту экрана
        _empty = new Label
        {
            StyleClasses = { ConsoleStyles.HeaderLabel },
            FontColorOverride = HudPalette.TextDim,
            HorizontalAlignment = HAlignment.Center,
            VerticalAlignment = VAlignment.Center,
        };
        screen.AddChild(_empty);
        box.AddChild(screen);

        Buttons = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 3,
            HorizontalExpand = true,
            Margin = new Thickness(5, 5, 5, 5),
        };
        box.AddChild(Buttons);
        AddChild(box);

        SetPowered(false);
    }

    public void Show(ContactPanel? panel)
    {
        if (panel?.Entity is not { } entity)
        {
            if (_shownEntity != null || _powered)
            {
                _shownEntity = null;
                _shown = TimeSpan.MinValue;
                SetPowered(false);
            }

            return;
        }

        if (entity == _shownEntity && panel.NextRefresh == _shown)
            return;

        _shownEntity = entity;
        _shown = panel.NextRefresh;
        SetPowered(true);

        ContactHud.SetText(_title, panel.Title);
        // -- значок и имя в цвете объекта, если хозяин блока знает его тип
        _glyph.Visible = panel.Glyph != null;
        _glyph.Kind = panel.Glyph ?? MapGlyphKind.Unknown;
        _glyph.Color = panel.Accent;
        _title.FontColorOverride = panel.Glyph != null ? panel.Accent : HudPalette.Cream;
        ContactHud.SetText(_kind, panel.Kind);
        _kind.FontColorOverride = panel.Accent;

        for (var i = 0; i < MaxRows; i++)
        {
            if (i >= panel.Rows.Count)
            {
                ContactHud.SetText(_keys[i], Blank);
                ContactHud.SetText(_values[i], Blank);
                continue;
            }

            var row = panel.Rows[i];
            ContactHud.SetText(_keys[i], row.Label);
            ContactHud.SetText(_values[i], row.Value);
            _values[i].FontColorOverride = row.Color;
        }
    }

    private void SetPowered(bool powered)
    {
        _powered = powered;
        _screen.Unpowered = !powered;
        _data.Modulate = powered ? Color.White : Color.Transparent;
        _empty.Visible = !powered;
        _kind.Visible = powered;
    }
}
