using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;

namespace Content.Client._LuaM.SprayPainter;

/// <summary>Angle selects hue, radius selects saturation. Brightness is independent.</summary>
public sealed class VehicleColorWheel : TextureRect
{
    public event Action? Changed;
    public float Hue { get; private set; }
    public float Saturation { get; private set; }
    private bool _dragging;

    public VehicleColorWheel()
    {
        MouseFilter = MouseFilterMode.Stop;
        TexturePath = "/Textures/_LuaM/Interface/vehicle_color_wheel.png";
        CanShrink = true;
        Stretch = StretchMode.Scale;
    }

    public void SetColor(Vector4 hsv)
    {
        Hue = hsv.X;
        Saturation = hsv.Y;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        var center = PixelSize / 2f;
        var angle = Hue * MathF.Tau;
        var cursor = center + new Vector2(MathF.Cos(angle), -MathF.Sin(angle)) * Saturation * center;
        handle.DrawCircle(cursor, 6 * UIScale, Color.Black);
        handle.DrawCircle(cursor, 5 * UIScale, Color.White);
        handle.DrawCircle(cursor, 3 * UIScale, Color.FromHsv(new Vector4(Hue, Saturation, 1, 1)));
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick || (args.RelativePosition * 2 / Size - Vector2.One).LengthSquared() > 1)
            return;

        _dragging = true;
        Pick(args.RelativePosition);
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function == EngineKeyFunctions.UIClick)
            _dragging = false;
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_dragging)
            Pick(args.RelativePosition);
    }

    private void Pick(Vector2 position)
    {
        var offset = position * 2 / Size - Vector2.One;
        Hue = (MathF.Atan2(-offset.Y, offset.X) / MathF.Tau + 1) % 1;
        Saturation = Math.Min(1, offset.Length());
        Changed?.Invoke();
    }
}
