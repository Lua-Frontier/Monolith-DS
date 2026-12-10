/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;

namespace Content.Shared._LuaM.Nebula;

public readonly record struct NebulaShape(float Facing, float Stretch, float Bend, int Form = 0)
{
    public static readonly NebulaShape Round = new(0f, 1f, 0f);

    public bool IsRound => Form == 0 && Stretch <= 1f && Bend == 0f;

    public bool IsFormed => Form > 0;

    public Vector2 ToLocal(Vector2 p)
    {
        if (IsRound || IsFormed)
            return p;

        var (sin, cos) = MathF.SinCos(Facing);
        var along = p.X * cos + p.Y * sin;
        var across = -p.X * sin + p.Y * cos;
        return new Vector2(along, (across - Bend * along * along) * Stretch);
    }

    public Vector4 ShaderParameter()
    {
        if (IsRound || IsFormed)
            return new Vector4(1f, 0f, 1f, 0f);

        var (sin, cos) = MathF.SinCos(Facing);
        return new Vector4(cos, sin, Stretch, Bend);
    }

    public static NebulaShape AlongRing(Vector2 position, Vector2 ringCenter, float radius, float stretch)
    {
        if (stretch <= 1f)
            return Round;

        var outward = position - ringCenter;
        var distance = outward.Length();
        if (distance < 1f)
            return new NebulaShape(0f, stretch, 0f);

        var facing = MathF.Atan2(outward.Y, outward.X) + MathF.PI / 2f;
        var bend = Math.Clamp(radius / (2f * distance), 0f, 0.35f);
        return new NebulaShape(facing, stretch, bend);
    }
}
