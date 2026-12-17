using System.Numerics;
using Robust.Client.Graphics;

namespace Content.Client._LuaM.Graphics;

// -- Переводит FRAGCOORD основного вьюпорта в метры мира, чтобы шум шейдеров стоял на месте при движении камеры
public readonly record struct ScreenWorldMapping(Vector2 Origin, Vector2 AxisX, Vector2 AxisY, float PixelsPerMeter)
{
    // -- Начало координат заворачивается с этим периодом: большие координаты сектора ломают точность шума в шейдере
    internal const float Period = 64f;

    public static ScreenWorldMapping From(IClydeViewport viewport)
    {
        var worldToLocal = viewport.GetWorldToLocalMatrix();
        Matrix3x2.Invert(worldToLocal, out var localToWorld);
        var origin = Vector2.Transform(new Vector2(0f, viewport.Size.Y), localToWorld);
        origin -= new Vector2(MathF.Floor(origin.X / Period), MathF.Floor(origin.Y / Period)) * Period;
        return new ScreenWorldMapping(
            origin,
            Vector2.TransformNormal(Vector2.UnitX, localToWorld),
            -Vector2.TransformNormal(Vector2.UnitY, localToWorld),
            Vector2.TransformNormal(Vector2.UnitX, worldToLocal).Length());
    }

    public void Apply(ShaderInstance shader)
    {
        shader.SetParameter("worldOrigin", Origin);
        shader.SetParameter("worldAxisX", AxisX);
        shader.SetParameter("worldAxisY", AxisY);
    }
}
