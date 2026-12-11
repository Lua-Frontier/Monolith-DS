// LuaM
using System.Numerics;
using Content.Client._Lua.UserInterface;
using Content.Client._LuaM.UserInterface.Hud;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleMapControl
{
    private const float FtlDash = 6f;
    private const float FtlGap = 5f;

    private void DrawFtlPreview(DrawingHandleScreen handle, Vector2 from, Vector2 target, float buffer, bool free, float time)
    {
        var color = free ? HudPalette.Good : HudPalette.Bad;

        LunaDraw.DashedLine(handle, from, target, color.WithAlpha(0.7f), dashLength: 6f, gapLength: 4f, offset: time * 20f);

        if (buffer > 4f)
        {
            handle.DrawCircle(target, buffer, color.WithAlpha(0.03f));
            DrawFtlDashedCircle(handle, target, buffer, color.WithAlpha(0.45f));
        }

        var half = MathF.Max(GetMapObjectRadius(MinimapScale) * 2f, 9f) * UIScale;
        var arm = half * 0.45f;
        var corners = new[]
        {
            new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(1f, 1f), new Vector2(-1f, 1f),
        };

        foreach (var c in corners)
        {
            var p = target + c * half;
            LunaDraw.Line(handle, p, p - new Vector2(c.X * arm, 0f), color);
            LunaDraw.Line(handle, p, p - new Vector2(0f, c.Y * arm), color);
        }

        var tick = half * 0.35f;
        LunaDraw.Line(handle, target - new Vector2(tick, 0f), target + new Vector2(tick, 0f), color.WithAlpha(0.6f));
        LunaDraw.Line(handle, target - new Vector2(0f, tick), target + new Vector2(0f, tick), color.WithAlpha(0.6f));

        var heading = (-_ftlAngle).RotateVec(new Vector2(0f, -1f));
        var side = new Vector2(-heading.Y, heading.X);
        var tip = target + heading * (half + 9f * UIScale);
        var baseCentre = target + heading * (half + 3f * UIScale);
        var wing = 3.5f * UIScale;
        var arrow = new[] { tip, baseCentre + side * wing, baseCentre - side * wing };
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, arrow, color);
    }

    private void DrawFtlDashedCircle(DrawingHandleScreen handle, Vector2 centre, float radius, Color color)
    {
        var circumference = MathF.Tau * radius;
        var count = Math.Clamp((int) (circumference / (FtlDash + FtlGap)), 12, 256);
        var step = MathF.Tau / count;
        var dash = step * FtlDash / (FtlDash + FtlGap);
        var verts = new Vector2[count * 2];

        for (var i = 0; i < count; i++)
        {
            var a = i * step;
            verts[i * 2] = centre + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius;
            verts[i * 2 + 1] = centre + new Vector2(MathF.Cos(a + dash), MathF.Sin(a + dash)) * radius;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.LineList, verts, color);
    }
}
