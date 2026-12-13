using System.Numerics;
using Content.Shared._Lua.AmbientSpaceEffects;
using Content.Shared._Lua.CCVar;
using Content.Shared._Lua.SpaceHazards;
using Content.Shared._LuaM.Nebula; // LuaM
using Content.Client._LuaM.Nebula; // LuaM
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using Robust.Client.Utility; // LuaM
using Robust.Shared.Graphics; // LuaM
using SixLabors.ImageSharp.PixelFormats; // LuaM

namespace Content.Client._Lua.Shuttles;

public static class NebulaRadarDraw
{
    private static readonly ProtoId<ShaderPrototype> NebulaCloudShader = "NebulaCloud"; // LuaM

    private const float OutlineAlpha = 0.85f;
    private const int MaxCachedFills = 512;
    private const int FillVertexCount = AmbientSpaceNebulaNoise.NavContourSegments * 9;

    // -- Заливка от центра к краю (как у областей DeepLagoon) строится один раз на туманность, каждый кадр только переводится в пиксели
    private static readonly Dictionary<(Vector2[] Contour, bool Weather), DrawVertexUV2DColor[]> Fills = new();
    private static readonly DrawVertexUV2DColor[] FillScratch = new DrawVertexUV2DColor[FillVertexCount];
    private static Vector2[] _outline = new Vector2[AmbientSpaceNebulaNoise.NavContourSegments + 1];
    private static readonly List<Texture> Icons = new();

    public static void Draw(
        DrawingHandleScreen handle,
        IEntityManager entManager,
        MapId mapId,
        Matrix3x2 worldToScreen,
        Box2 worldView,
        float iconSize,
        Vector2? hover = null) // LuaM
    {
        if (mapId == MapId.Nullspace)
            return;

//        var drawHarmless = IoCManager.Resolve<IConfigurationManager>().GetCVar(LuaCVars.AmbientSpaceEffectsQuality) > 0; // Commented by LuaM
// LuaM-start
        var quality = IoCManager.Resolve<IConfigurationManager>().GetCVar(LuaCVars.AmbientSpaceEffectsQuality);
        var drawHarmless = quality > 0;
        var shader = quality >= 2 ? GetCloudShader() : null;
        VisibleFields.Clear();
        NebulaShapeTextures.Trim();
// LuaM-end
        var transform = entManager.System<SharedTransformSystem>();
        var modulate = Color.FromSrgb(handle.Modulate);

        var query = entManager.AllEntityQueryEnumerator<AmbientSpaceFieldComponent, TransformComponent>();
        while (query.MoveNext(out _, out var field, out var xform))
        {
            if (xform.MapID != mapId || field.Seed == 0 || !field.HasWeather && !drawHarmless)
                continue;

            var center = transform.GetWorldPosition(xform);
            var radius = MathF.Max(field.Radius, 1f);
//            if (!worldView.Intersects(Box2.CenteredAround(center, new Vector2(radius * 2f, radius * 2f)))) // Commented by LuaM: wisps reach past the radius
            if (!worldView.Intersects(Box2.CenteredAround(center, new Vector2(radius * 2f * CloudOuterReach, radius * 2f * CloudOuterReach)))) // LuaM
                continue;

            var color = AmbientSpacePalette.ResolveFieldColor(field);
//            var contour = NebulaVeilHelpers.GetMidContour(field.Seed, radius, field.Density); // Commented by LuaM
            var contour = NebulaVeilHelpers.GetMidContour(field.Seed, radius, field.Density, field.Shape); // LuaM
// LuaM-commented-start
//            DrawFill(handle, GetFill(contour, field.Seed, color, field.HasWeather), center, worldToScreen, modulate);
//            DrawOutline(handle, contour, center, worldToScreen, color);
//
//            if (field.HasWeather && worldView.Contains(center))
//                DrawWeatherIcons(handle, field, Vector2.Transform(center, worldToScreen), iconSize);
// LuaM-commented-end
// LuaM-start
            VisibleFields.Add((field, center, radius, color, contour));
        }

        if (shader != null)
        {
            foreach (var (field, center, radius, color, contour) in VisibleFields)
            {
                if (field.Form > 0)
                {
                    var form = NebulaShapeTextures.Form(field);
                    DrawForm(handle, shader, field, form, center, radius, color, worldToScreen, modulate, false);
                    continue;
                }

                handle.UseShader(GetTintedShader(shader, color, WeatherKind(field)));
                DrawCloud(handle, GetCloud(contour, field.Seed, radius, field.Shape, color, field.HasWeather), center, worldToScreen, modulate);
            }

            handle.UseShader(null);
        }

        foreach (var (field, center, radius, color, contour) in VisibleFields)
        {
            var iconAt = center;
            if (field.Form > 0)
            {
                var form = NebulaShapeTextures.Form(field);
                iconAt = center + form.Center;
                if (shader == null)
                    DrawForm(handle, null, field, form, center, radius, color, worldToScreen, modulate, false);
            }
            else if (shader == null)
            {
                DrawFill(handle, GetFill(contour, field.Seed, color, field.HasWeather), center, worldToScreen, modulate);
                DrawOutline(handle, contour, center, worldToScreen, color);
            }

            if (field.HasWeather && worldView.Contains(iconAt))
                DrawWeatherIcons(handle, field, Vector2.Transform(iconAt, worldToScreen), iconSize);
// LuaM-end
        }
    }

// LuaM-start
    private const float CloudOuterReach = 1.28f;
    private const int CloudSubdivision = 3;
    private const int CloudSegments = AmbientSpaceNebulaNoise.NavContourSegments * CloudSubdivision;
    private static readonly float[] CloudRings = { 0f, 0.4f, 0.7f, 0.9f, 1.02f, 1.15f, CloudOuterReach };
    private static readonly float[] CloudMasks = { 1f, 0.95f, 0.86f, 0.7f, 0.5f, 0.24f, 0f };
    private const int CloudVertexCount = CloudSegments * (3 + 6 * 5);
    private const int NoiseSize = 256;

    private static readonly List<(AmbientSpaceFieldComponent Field, Vector2 Center, float Radius, Color Color, Vector2[] Contour)> VisibleFields = new();
    private static readonly Dictionary<(Vector2[] Contour, bool Weather), DrawVertexUV2DColor[]> Clouds = new();
    private static readonly DrawVertexUV2DColor[] CloudScratch = new DrawVertexUV2DColor[CloudVertexCount];
    private static readonly Vector2[] Smooth = new Vector2[CloudSegments];
    private static readonly List<Vector2> Dashes = new();
    private static ShaderInstance? _cloudShader;
    private static readonly Dictionary<(Color, int), ShaderInstance> TintedShaders = new();
    private static Texture? _noise;

    private static ShaderInstance? GetCloudShader()
    {
        if (_cloudShader != null)
            return _cloudShader;

        if (!IoCManager.Resolve<IPrototypeManager>().TryIndex<ShaderPrototype>(NebulaCloudShader, out var proto))
            return null;

        _cloudShader = proto.Instance();
        return _cloudShader;
    }

    private static ShaderInstance GetTintedShader(ShaderInstance shader, Color color, int kind)
    {
        if (TintedShaders.TryGetValue((color, kind), out var tinted))
            return tinted;

        tinted = shader.Duplicate();
        tinted.SetParameter("nebula_color", Color.FromSrgb(color));
        tinted.SetParameter("nebula_kind", (float) kind);
        tinted.SetParameter("nebula_kind2", 0f);
        tinted.SetParameter("noise_tex", GetNoise());
        tinted.SetParameter("nebula_formed", 0f);
        tinted.SetParameter("nebula_frame", new Vector4(0f, 0f, 0f, 1f));
        tinted.SetParameter("pixel_scale", 1000f);
        TintedShaders[(color, kind)] = tinted;
        return tinted;
    }

    private const float NoiseTile = 3000f;
    private const int MaxFormShaders = 64;
    private static readonly Dictionary<NebulaForm, ShaderInstance> FormShaders = new();
    private static readonly DrawVertexUV2DColor[] Quad = new DrawVertexUV2DColor[6];

    private static void DrawForm(
        DrawingHandleScreen handle,
        ShaderInstance? shader,
        AmbientSpaceFieldComponent field,
        NebulaForm form,
        Vector2 center,
        float radius,
        Color color,
        Matrix3x2 worldToScreen,
        Color modulate,
        bool hovered)
    {
        if (!NebulaShapeTextures.TryGet(form, out var shapeTexture)) // LuaM
            return;

        var topLeft = Vector2.Transform(center + new Vector2(-radius, radius), worldToScreen);
        var topRight = Vector2.Transform(center + new Vector2(radius, radius), worldToScreen);
        var bottomRight = Vector2.Transform(center + new Vector2(radius, -radius), worldToScreen);
        var bottomLeft = Vector2.Transform(center + new Vector2(-radius, -radius), worldToScreen);
        var tint = shader == null ? Color.FromSrgb(color.WithAlpha(field.HasWeather ? 0.4f : 0.3f)) * modulate : modulate;
        // -- DrawPrimitives берёт V снизу вверх: строка 0 текстуры (+Y формы) должна попасть на верхний край
        Quad[0] = new DrawVertexUV2DColor(topLeft, new Vector2(0f, 1f), tint);
        Quad[1] = new DrawVertexUV2DColor(topRight, new Vector2(1f, 1f), tint);
        Quad[2] = new DrawVertexUV2DColor(bottomRight, new Vector2(1f, 0f), tint);
        Quad[3] = Quad[0];
        Quad[4] = Quad[2];
        Quad[5] = new DrawVertexUV2DColor(bottomLeft, new Vector2(0f, 0f), tint);

        if (shader != null)
        {
            var span = radius * 2f / NoiseTile;
            var instance = GetFormShader(shader, form);
            instance.SetParameter("nebula_color", Color.FromSrgb(color));
            instance.SetParameter("nebula_kind", (float) WeatherKind(field));
            instance.SetParameter("nebula_kind2", (float) WeatherKind(field, 1));
            instance.SetParameter("nebula_frame", new Vector4(span, (field.Seed & 0xFF) * 0.37f, (field.Seed >> 8 & 0xFF) * 0.29f, field.HasWeather ? 1f : 0.85f));
            instance.SetParameter("pixel_scale", Vector2.Distance(topLeft, topRight) / span);
            handle.UseShader(instance);
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, shapeTexture, Quad);
    }

    private static ShaderInstance GetFormShader(ShaderInstance shader, NebulaForm form)
    {
        if (FormShaders.TryGetValue(form, out var instance))
            return instance;

        if (FormShaders.Count >= MaxFormShaders)
            FormShaders.Clear();

        instance = shader.Duplicate();
        instance.SetParameter("noise_tex", GetNoise());
        instance.SetParameter("nebula_formed", 1f);
        FormShaders[form] = instance;
        return instance;
    }

    public static int WeatherKind(AmbientSpaceFieldComponent field, int index = 0)
    {
        if (field.Weathers.Count <= index)
            return 0;

        return field.Weathers[index].Id switch
        {
            "NebulaLightning" => 1,
            "NebulaRadiationFog" => 2,
            "NebulaCorrosion" => 3,
            "NebulaHeatWash" => 4,
            "NebulaVeil" => 5,
            "NebulaEmpStorm" => 6,
            _ => 0,
        };
    }

    public static Texture GetNoise()
    {
        if (_noise != null)
            return _noise;

        using var image = new SixLabors.ImageSharp.Image<Rgba32>(SixLabors.ImageSharp.Configuration.Default, NoiseSize, NoiseSize, new Rgba32(0, 0, 0, 255));
        var pixels = image.GetPixelSpan();
        for (var y = 0; y < NoiseSize; y++)
        {
            for (var x = 0; x < NoiseSize; x++)
            {
                var u = x / (float) NoiseSize;
                var v = y / (float) NoiseSize;
                var masses = PeriodicFbm(u, v, 3, 4, 11);
                var dust = PeriodicFbm(u, v, 5, 3, 23);
                var ridge = 1f - MathF.Abs(PeriodicFbm(u, v, 4, 4, 37) * 2f - 1f);
                var detail = PeriodicFbm(u, v, 8, 2, 51);
                pixels[y * NoiseSize + x] = new Rgba32(ToByte(masses), ToByte(dust), ToByte(ridge * ridge), ToByte(detail));
            }
        }

        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = true, WrapMode = TextureWrapMode.Repeat },
            Srgb = false,
        };

        _noise = IoCManager.Resolve<IClyde>().LoadTextureFromImage(image, "nebula-cloud-noise", parameters);
        return _noise;
    }

    private static byte ToByte(float value)
    {
        return (byte) Math.Clamp((int) MathF.Round(value * 255f), 0, 255);
    }

    private static float PeriodicFbm(float u, float v, int cells, int octaves, int seed)
    {
        var sum = 0f;
        var amplitude = 0.5f;
        var total = 0f;
        for (var octave = 0; octave < octaves; octave++)
        {
            sum += PeriodicValue(u, v, cells, seed + octave * 101) * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
            cells *= 2;
        }

        return sum / total;
    }

    private static float PeriodicValue(float u, float v, int cells, int seed)
    {
        var x = u * cells;
        var y = v * cells;
        var ix = (int) MathF.Floor(x);
        var iy = (int) MathF.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        var x0 = ix % cells;
        var y0 = iy % cells;
        var x1 = (ix + 1) % cells;
        var y1 = (iy + 1) % cells;
        var a = Lattice(x0, y0, seed);
        var b = Lattice(x1, y0, seed);
        var c = Lattice(x0, y1, seed);
        var d = Lattice(x1, y1, seed);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    private static float Lattice(int x, int y, int seed)
    {
        unchecked
        {
            var h = (uint) (x * 374761393 + y * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }

    private static DrawVertexUV2DColor[] GetCloud(Vector2[] contour, int seed, float radius, NebulaShape shape, Color color, bool hasWeather)
    {
        if (Clouds.TryGetValue((contour, hasWeather), out var cloud))
            return cloud;

        if (Clouds.Count >= MaxCachedFills)
            Clouds.Clear();

        cloud = BuildCloud(contour, seed, radius, shape, color, hasWeather ? 1f : 0.85f);
        Clouds[(contour, hasWeather)] = cloud;
        return cloud;
    }

    private static DrawVertexUV2DColor[] BuildCloud(Vector2[] contour, int seed, float radius, NebulaShape shape, Color color, float strength)
    {
        var count = contour.Length;
        var segments = Math.Min(count * CloudSubdivision, Smooth.Length);
        for (var i = 0; i < count && i * CloudSubdivision < segments; i++)
        {
            var p0 = contour[(i - 1 + count) % count];
            var p1 = contour[i];
            var p2 = contour[(i + 1) % count];
            var p3 = contour[(i + 2) % count];
            for (var s = 0; s < CloudSubdivision; s++)
            {
                var t = s / (float) CloudSubdivision;
                var t2 = t * t;
                var t3 = t2 * t;
                Smooth[i * CloudSubdivision + s] = 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                                                          + (3f * p1 - p0 - 3f * p2 + p3) * t3);
            }
        }

        var random = new System.Random(seed);
        var offset = new Vector2((float) random.NextDouble() * 64f, (float) random.NextDouble() * 64f);
        var across = 1f / MathF.Max(shape.Stretch, 1f);
        var baseColor = Color.White;

        DrawVertexUV2DColor Vertex(Vector2 position, float mask)
        {
            var local = shape.ToLocal(position / radius);
            return new DrawVertexUV2DColor(position, new Vector2(local.X, local.Y * across) * 0.5f + offset, baseColor.WithAlpha(mask * strength));
        }

        var rings = new DrawVertexUV2DColor[CloudRings.Length, segments];
        for (var ring = 0; ring < CloudRings.Length; ring++)
        {
            for (var i = 0; i < segments; i++)
            {
                rings[ring, i] = Vertex(Smooth[i] * CloudRings[ring], CloudMasks[ring]);
            }
        }

        var vertices = new DrawVertexUV2DColor[segments * (3 + 6 * (CloudRings.Length - 2))];
        var index = 0;
        for (var i = 0; i < segments; i++)
        {
            var next = (i + 1) % segments;
            vertices[index++] = rings[0, 0];
            vertices[index++] = rings[1, i];
            vertices[index++] = rings[1, next];

            for (var ring = 1; ring < CloudRings.Length - 1; ring++)
            {
                vertices[index++] = rings[ring, i];
                vertices[index++] = rings[ring + 1, i];
                vertices[index++] = rings[ring + 1, next];
                vertices[index++] = rings[ring, i];
                vertices[index++] = rings[ring + 1, next];
                vertices[index++] = rings[ring, next];
            }
        }

        return vertices;
    }

    private static void DrawCloud(DrawingHandleScreen handle, DrawVertexUV2DColor[] cloud, Vector2 center, Matrix3x2 worldToScreen, Color modulate)
    {
        var count = Math.Min(cloud.Length, CloudScratch.Length);
        for (var i = 0; i < count; i++)
        {
            var vertex = cloud[i];
            vertex.Position = Vector2.Transform(center + vertex.Position, worldToScreen);
            vertex.Color *= modulate;
            CloudScratch[i] = vertex;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, GetNoise(), CloudScratch.AsSpan(0, count));
    }

// LuaM-end

    private static DrawVertexUV2DColor[] GetFill(Vector2[] contour, int seed, Color color, bool hasWeather)
    {
        if (Fills.TryGetValue((contour, hasWeather), out var fill))
            return fill;

        if (Fills.Count >= MaxCachedFills)
            Fills.Clear();

        fill = BuildFill(contour, seed, color, hasWeather ? 1f : 0.75f);
        Fills[(contour, hasWeather)] = fill;
        return fill;
    }

    private static DrawVertexUV2DColor[] BuildFill(Vector2[] contour, int seed, Color color, float density)
    {
        var segments = contour.Length;
        var vertices = new DrawVertexUV2DColor[segments * 9];
        var random = new System.Random(seed);
        var middle = new DrawVertexUV2DColor[segments];
        for (var i = 0; i < segments; i++)
        {
            var position = contour[i] * (0.48f + (float) random.NextDouble() * 0.2f);
            var alpha = (0.07f + (float) random.NextDouble() * 0.07f) * density;
            middle[i] = new DrawVertexUV2DColor(position, Color.FromSrgb(color.WithAlpha(alpha)));
        }

        var core = new DrawVertexUV2DColor(Vector2.Zero, Color.FromSrgb(color.WithAlpha(0.16f * density)));
        var edgeColor = Color.FromSrgb(color.WithAlpha(0.018f * density));
        var index = 0;
        for (var i = 0; i < segments; i++)
        {
            var next = (i + 1) % segments;
            var outer = new DrawVertexUV2DColor(contour[i], edgeColor);
            var outerNext = new DrawVertexUV2DColor(contour[next], edgeColor);
            vertices[index++] = core;
            vertices[index++] = middle[i];
            vertices[index++] = middle[next];
            vertices[index++] = middle[i];
            vertices[index++] = outer;
            vertices[index++] = outerNext;
            vertices[index++] = middle[i];
            vertices[index++] = outerNext;
            vertices[index++] = middle[next];
        }

        return vertices;
    }

    private static void DrawFill(
        DrawingHandleScreen handle,
        DrawVertexUV2DColor[] fill,
        Vector2 center,
        Matrix3x2 worldToScreen,
        Color modulate)
    {
        var count = Math.Min(fill.Length, FillScratch.Length);
        for (var i = 0; i < count; i++)
        {
            var vertex = fill[i];
            vertex.Position = Vector2.Transform(center + vertex.Position, worldToScreen);
            vertex.Color *= modulate;
            FillScratch[i] = vertex;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, FillScratch.AsSpan(0, count));
    }

    private static void DrawOutline(DrawingHandleScreen handle, Vector2[] contour, Vector2 center, Matrix3x2 worldToScreen, Color color)
    {
        if (contour.Length < 3)
            return;

        var count = contour.Length + 1;
        if (_outline.Length < count)
            _outline = new Vector2[count];

        for (var i = 0; i < contour.Length; i++)
        {
            _outline[i] = Vector2.Transform(center + contour[i], worldToScreen);
        }

        _outline[count - 1] = _outline[0];
        handle.DrawPrimitives(DrawPrimitiveTopology.LineStrip, _outline.AsSpan(0, count), color.WithAlpha(OutlineAlpha));
    }

    private static void DrawWeatherIcons(
        DrawingHandleScreen handle,
        AmbientSpaceFieldComponent field,
        Vector2 screenPos,
        float iconSize)
    {
        var prototypes = IoCManager.Resolve<IPrototypeManager>();
        var cache = IoCManager.Resolve<IResourceCache>();

        Icons.Clear();
        foreach (var weatherId in field.Weathers)
        {
            if (prototypes.TryIndex(weatherId, out var weather) &&
                weather.RadarIcon is { } path &&
                cache.TryGetResource<TextureResource>(path, out var resource) &&
                !Icons.Contains(resource.Texture))
            {
                Icons.Add(resource.Texture);
            }
        }

        var half = new Vector2(iconSize, iconSize) * 0.5f;
        var step = iconSize * 1.12f;
        var x = screenPos.X - step * (Icons.Count - 1) * 0.5f;
        foreach (var icon in Icons)
        {
            var iconCenter = new Vector2(x, screenPos.Y);
            handle.DrawTextureRect(icon, new UIBox2(iconCenter - half, iconCenter + half));
            x += step;
        }
    }
}
