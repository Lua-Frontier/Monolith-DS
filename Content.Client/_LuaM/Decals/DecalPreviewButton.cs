/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Maths;

namespace Content.Client._LuaM.Decals;

public sealed class DecalPreviewButton(float size) : TextureButton
{
    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        return new Vector2(size);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        if (TextureNormal is not { Width: > 0, Height: > 0 } texture)
            return;

        var bounds = (Vector2) PixelSize;
        var edge = size * UIScale;
        var scale = MathF.Min(MathF.Min(bounds.X, edge) / texture.Width, MathF.Min(bounds.Y, edge) / texture.Height);
        var dimensions = texture.Size * scale;
        handle.DrawTextureRect(texture, UIBox2.FromDimensions((bounds - dimensions) / 2f, dimensions));
    }
}
