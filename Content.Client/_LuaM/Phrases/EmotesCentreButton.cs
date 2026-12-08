using System.Numerics;
using Content.Client.UserInterface.Controls;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._LuaM.Phrases;

public sealed class EmotesCentreButton : RadialMenuTextureButtonBase
{
    private const float Diameter = 88f;
    private const int Segments = 32;
    private const float IconScale = 1.5f;
    private const float CrossOffset = 0.45f;
    private const float GearOffset = 0.5f;

    private static readonly Color Background = Color.ToSrgb(new Color(30, 30, 33, 128));
    private static readonly Color HoverBackground = Color.ToSrgb(new Color(107, 107, 112, 128));
    private static readonly Color Border = Color.ToSrgb(new Color(255, 255, 255, 70));

    private readonly TextureButton _cross;
    private readonly TextureButton _gear;
    private readonly Vector2[] _top = new Vector2[Segments + 2];
    private readonly Vector2[] _bottom = new Vector2[Segments + 2];
    private readonly Vector2[] _outline = new Vector2[Segments * 2];
    private Vector2i _shapeSize;

    private bool _split;
    private bool _hoverTop = true;
    private bool _pressedTop = true;

    public event Action? OnClose;
    public event Action? OnSettings;

    public EmotesCentreButton(Texture gear)
    {
        SetSize = new Vector2(Diameter, Diameter);
        HorizontalAlignment = HAlignment.Center;
        VerticalAlignment = VAlignment.Center;
        ToolTip = Loc.GetString("emote-menu-phrases-close");

        _cross = Icon(null);
        _gear = Icon(gear);
        _gear.Margin = new Thickness(0f, Diameter * GearOffset, 0f, 0f);
        _gear.Visible = false;
        AddChild(_cross);
        AddChild(_gear);

        OnButtonDown += args => _pressedTop = IsTop(args.Event.RelativePosition);
        OnButtonUp += _ =>
        {
            if (_split && !_pressedTop)
                OnSettings?.Invoke();
            else
                OnClose?.Invoke();
        };
    }

    public void SetSplit(bool split)
    {
        if (_split == split)
            return;

        _split = split;
        _gear.Visible = split;
        _cross.Margin = split ? new Thickness(0f, 0f, 0f, Diameter * CrossOffset) : default;
        SetHoverTop(true);
    }

    private static TextureButton Icon(Texture? texture)
    {
        var button = new TextureButton
        {
            TextureNormal = texture,
            Scale = new Vector2(IconScale, IconScale),
            HorizontalAlignment = HAlignment.Center,
            VerticalAlignment = VAlignment.Center,
            MouseFilter = MouseFilterMode.Ignore,
        };
        button.AddStyleClass(DefaultWindow.StyleClassWindowCloseButton);
        return button;
    }

    private bool IsTop(Vector2 point)
    {
        return point.Y < Size.Y / 2f;
    }

    private void SetHoverTop(bool top)
    {
        if (_hoverTop == top)
            return;

        _hoverTop = top;
        ToolTip = Loc.GetString(top ? "emote-menu-phrases-close" : "emote-menu-phrases-settings");
        HideTooltip();
    }

    protected override void MouseEntered()
    {
        base.MouseEntered();
        if (_split)
            SetHoverTop(IsTop(UserInterfaceManager.MousePositionScaled.Position - GlobalPosition));
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_split)
            SetHoverTop(IsTop(args.RelativePosition));
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        if (_shapeSize != PixelSize)
            BuildShape();

        var hover = DrawMode == DrawModeEnum.Hover;
        var top = hover && (!_split || _hoverTop);
        var bottom = hover && (!_split || !_hoverTop);

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, _top, top ? HoverBackground : Background);
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, _bottom, bottom ? HoverBackground : Background);

        if (_split)
            handle.DrawLine(_outline[0], _outline[Segments], Border);

        handle.DrawPrimitives(DrawPrimitiveTopology.LineLoop, _outline, Border);
    }

    private void BuildShape()
    {
        _shapeSize = PixelSize;
        var center = PixelSize / 2f;
        var radius = MathF.Min(PixelWidth, PixelHeight) / 2f - 1f;

        _top[0] = center;
        _bottom[0] = center;
        for (var i = 0; i <= Segments; i++)
        {
            var angle = MathF.PI * i / Segments;
            var offset = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            _bottom[i + 1] = center + offset;
            _top[i + 1] = center - offset;
        }

        for (var i = 0; i < Segments; i++)
        {
            _outline[i] = _bottom[i + 1];
            _outline[i + Segments] = _top[i + 1];
        }
    }

    protected override bool HasPoint(Vector2 point)
    {
        const float radius = Diameter / 2f;
        return (point - Size / 2f).LengthSquared() <= radius * radius;
    }
}
