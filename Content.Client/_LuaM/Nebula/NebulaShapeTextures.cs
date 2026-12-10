/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared._Lua.AmbientSpaceEffects;
using Content.Shared._LuaM.Nebula;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Graphics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Client._LuaM.Nebula;

// -- Плотность туманности запекается в текстуру один раз: её читают шейдеры карты, радара и мира
public static class NebulaShapeTextures
{
    public const int Size = 256;
    private const int MaxCached = 48;

    private static readonly Dictionary<NebulaForm, OwnedTexture> Textures = new();
    private static readonly float[] Scratch = new float[Size * Size];

    public static NebulaForm Form(AmbientSpaceFieldComponent field)
    {
        return NebulaForm.Get(field.Seed, MathF.Max(field.Radius, 1f), field.Shape);
    }

    // -- Запекание стоит 3-5 мс, поэтому на радаре и карте за кадр печётся не больше двух туманностей
    private const int BakesPerFrame = 2;
    private static int _bakeBudget = BakesPerFrame;

    public static bool TryGet(NebulaForm form, out Texture texture)
    {
        if (Textures.TryGetValue(form, out var owned))
        {
            texture = owned;
            return true;
        }

        texture = Texture.White;
        if (_bakeBudget <= 0)
            return false;

        _bakeBudget--;
        texture = Get(form);
        return true;
    }

    public static Texture Get(NebulaForm form)
    {
        if (Textures.TryGetValue(form, out var texture))
            return texture;

        form.Rasterize(Size, Scratch);
        Scratch.AsSpan().CopyTo(Halo);
        for (var pass = 0; pass < 3; pass++)
        {
            Blur(Halo, Temp, 1, Size);
            Blur(Temp, Halo, Size, 1);
        }

        using var image = new Image<Rgba32>(Configuration.Default, Size, Size);
        var pixels = image.GetPixelSpan();
        for (var i = 0; i < pixels.Length; i++)
        {
            var density = ToByte(Scratch[i]);
            var x = i % Size;
            var y = i / Size;
            var border = Math.Min(Math.Min(x, Size - 1 - x), Math.Min(y, Size - 1 - y));
            var halo = ToByte(Halo[i] * Math.Clamp(border / BorderFade, 0f, 1f));
            pixels[i] = new Rgba32(density, halo, density, Math.Max(density, (byte) (halo * 0.7f)));
        }

        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = true, WrapMode = TextureWrapMode.None },
            Srgb = false,
        };

        texture = IoCManager.Resolve<IClyde>().LoadTextureFromImage(image, "nebula-shape", parameters);
        Textures[form] = texture;
        return texture;
    }

    private const int BlurRadius = 14;
    private const float BorderFade = 24f;
    private static readonly float[] Halo = new float[Size * Size];
    private static readonly float[] Temp = new float[Size * Size];

    private static byte ToByte(float value) => (byte) Math.Clamp((int) MathF.Round(value * 255f), 0, 255);

    // -- Скользящее среднее вдоль строк (step 1) или столбцов (step Size): мягкий ореол вокруг зоны
    private static void Blur(float[] source, float[] target, int step, int lineStep)
    {
        const float norm = 1f / (BlurRadius * 2 + 1);
        for (var line = 0; line < Size; line++)
        {
            var start = line * lineStep;
            var sum = 0f;
            for (var k = -BlurRadius; k <= BlurRadius; k++)
            {
                sum += source[start + Math.Clamp(k, 0, Size - 1) * step];
            }

            for (var i = 0; i < Size; i++)
            {
                target[start + i * step] = sum * norm;
                sum += source[start + Math.Min(i + BlurRadius + 1, Size - 1) * step];
                sum -= source[start + Math.Max(i - BlurRadius, 0) * step];
            }
        }
    }

    // -- Лишние текстуры освобождаются только на следующем вызове, когда кадр с ними уже нарисован
    public static void Trim()
    {
        _bakeBudget = BakesPerFrame;
        foreach (var texture in Doomed)
        {
            texture.Dispose();
        }

        Doomed.Clear();
        if (Textures.Count <= MaxCached)
            return;

        Doomed.AddRange(Textures.Values);
        Textures.Clear();
    }

    private static readonly List<OwnedTexture> Doomed = new();
}
