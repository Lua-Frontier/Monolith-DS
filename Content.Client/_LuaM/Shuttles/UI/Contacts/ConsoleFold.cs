using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;

namespace Content.Client.Shuttles.UI;

// LuaM: a folding block of the console's right column. The header button opens and closes it,
// everything else put inside (one wrapper box from the XAML) is shown only while it is open.
// Folded by default; the state lives for the client session, keyed by FoldKey.
public sealed class ConsoleFold : BoxContainer
{
    private static readonly Dictionary<string, bool> OpenStates = new();

    private readonly FoldHeader _header;
    private readonly FoldArrow _arrow;
    private readonly Label _title;
    private bool _open;
    private bool _foldable = true;

    public string? FoldKey { get; set; }

    // -- без складывания: та же панель кита, всегда открыта
    public bool Foldable
    {
        get => _foldable;
        set
        {
            _foldable = value;
            _arrow.Visible = value;
            _header.DefaultCursorShape = value ? CursorShape.Hand : CursorShape.Arrow;
            if (!value)
                _open = true;
            Apply();
        }
    }

    public string Title
    {
        get => _title.Text ?? string.Empty;
        set => _title.Text = value;
    }

    public bool Open
    {
        get => _open;
        set
        {
            _open = value;
            if (FoldKey != null)
                OpenStates[FoldKey] = value;
            Apply();
        }
    }

    public ConsoleFold()
    {
        Orientation = LayoutOrientation.Vertical;
        SeparationOverride = 0;
        HorizontalExpand = true;

        _header = new FoldHeader();
        var row = new BoxContainer
        {
            Orientation = LayoutOrientation.Horizontal,
            SeparationOverride = 6,
        };
        _arrow = new FoldArrow { MinSize = new Vector2(8, 8), VerticalAlignment = VAlignment.Center };
        _title = new Label { StyleClasses = { ConsoleStyles.HeaderLabel }, HorizontalExpand = true };
        row.AddChild(_arrow);
        row.AddChild(_title);
        _header.AddChild(row);
        _header.Pressed += () =>
        {
            if (_foldable)
                Open = !_open;
        };
        AddChild(_header);
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _open = !_foldable || FoldKey != null && OpenStates.TryGetValue(FoldKey, out var open) && open;
        Apply();
    }

    protected override void ChildAdded(Control newChild)
    {
        base.ChildAdded(newChild);
        if (newChild != _header)
        {
            newChild.Visible = _open;
            newChild.Margin = new Thickness(5, 5, 5, 5);
        }
    }

    // -- рамка панели кита вокруг шапки и содержимого
    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        var box = PixelSizeBox;
        handle.DrawRect(box, HudPalette.Panel);
        StyleBoxHud.DrawFrame(handle, box, MathF.Max(1, MathF.Round(UIScale)), HudPalette.LineDim);
    }

    private void Apply()
    {
        _arrow.Open = _open;
        foreach (var child in Children)
        {
            if (child != _header)
                child.Visible = _open;
        }
    }

    private sealed class FoldHeader : PanelContainer
    {
        public event Action? Pressed;

        public FoldHeader()
        {
            HorizontalExpand = true;
            MouseFilter = MouseFilterMode.Stop;
            DefaultCursorShape = CursorShape.Hand;
            var box = HudThemeStyles.Header(null, true);
            box.Inset = 0;
            PanelOverride = box;
        }

        protected override void KeyBindDown(GUIBoundKeyEventArgs args)
        {
            base.KeyBindDown(args);
            if (args.Function != EngineKeyFunctions.UIClick)
                return;

            args.Handle();
            Pressed?.Invoke();
        }
    }

    private sealed class FoldArrow : Control
    {
        public bool Open;
        private readonly Vector2[] _tri = new Vector2[3];

        protected override void Draw(DrawingHandleScreen handle)
        {
            var size = PixelSize;
            var s = MathF.Min(size.X, size.Y);
            var o = (size - new Vector2(s)) * 0.5f;
            if (Open)
            {
                _tri[0] = o + new Vector2(0, s * 0.2f);
                _tri[1] = o + new Vector2(s, s * 0.2f);
                _tri[2] = o + new Vector2(s * 0.5f, s * 0.85f);
            }
            else
            {
                _tri[0] = o + new Vector2(s * 0.2f, 0);
                _tri[1] = o + new Vector2(s * 0.85f, s * 0.5f);
                _tri[2] = o + new Vector2(s * 0.2f, s);
            }

            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _tri, HudPalette.Advisory);
        }
    }
}
