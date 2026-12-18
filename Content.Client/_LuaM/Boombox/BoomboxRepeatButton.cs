/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Boombox;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;

namespace Content.Client._LuaM.Boombox;

public sealed class BoomboxRepeatButton : Button
{
    public BoomboxMode PlaybackMode;

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        var center = new Vector2(PixelWidth / 2f, PixelHeight / 2f);
        var color = PlaybackMode == BoomboxMode.Single || Disabled ? Color.Gray : Color.FromHex("#64D2CE");
        for (var side = -1; side <= 1; side += 2)
        {
            Vector2 Point(int x, int y) => center + new Vector2(x, y) * (side * UIScale);
            for (var i = 0; i < 2; i++)
            {
                handle.DrawLine(Point(-12 + i, 1), Point(-12 + i, -5), color);
                handle.DrawLine(Point(-12 + i, -5), Point(-9, -8 + i), color);
                handle.DrawLine(Point(-9, -8 + i), Point(8, -8 + i), color);
                handle.DrawLine(Point(4, -12 + i), Point(8, -8 + i), color);
                handle.DrawLine(Point(4, -4 + i), Point(8, -8 + i), color);
            }
        }
    }
}
