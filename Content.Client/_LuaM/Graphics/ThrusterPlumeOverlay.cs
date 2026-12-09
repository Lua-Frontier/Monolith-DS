using System.Numerics;
using Content.Client.Shuttles;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.ContentPack;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._LuaM.Graphics;

// -- Живой факел двигателя поверх спрайта выхлопа: яркое ядро у сопла, мягкий ореол и дрожание.
// -- Размер, место и цвет берутся из слоя выхлопа самого спрайта: большие двигатели получают большой факел,
// -- синие — синий, красные — красный, без ручной настройки цвета у каждого прототипа
public sealed partial class ThrusterPlumeOverlay : Overlay
{
    private const int TextureSize = 32;
    private const float IgniteRate = 9f;
    private const float FadeRate = 4.5f;
    private static readonly ProtoId<ShaderPrototype> Additive = "LuaMAdditive";
    private static readonly Color Fallback = Color.FromHex("#ff8a3a");

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceManager _resources = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly SpriteSystem _sprites;
    private readonly LuaMGyroscopeSystem _gyroscopes;
    private readonly ShaderInstance _shader;
    private readonly OwnedTexture _blob;
    private readonly Dictionary<(ResPath Rsi, string State), Color> _colors = new();
    private Dictionary<EntityUid, float> _levels = new();
    private Dictionary<EntityUid, float> _nextLevels = new();
    private float _lastDraw;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public ThrusterPlumeOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _gyroscopes = _entities.System<LuaMGyroscopeSystem>();
        _shader = _prototypes.Index(Additive).Instance();
        _blob = CreateBlob();
    }

    private OwnedTexture CreateBlob()
    {
        using var image = new Image<Rgba32>(Configuration.Default, TextureSize, TextureSize);
        var pixels = image.GetPixelSpan();
        for (var y = 0; y < TextureSize; y++)
        {
            for (var x = 0; x < TextureSize; x++)
            {
                var u = (x + 0.5f) / TextureSize * 2f - 1f;
                var v = (y + 0.5f) / TextureSize * 2f - 1f;
                var alpha = MathF.Exp(-(u * u + v * v) * 3.5f) * MathF.Max(0f, 1f - (u * u + v * v));
                pixels[y * TextureSize + x] = new Rgba32(255, 255, 255, (byte) (alpha * 255f));
            }
        }

        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = true, WrapMode = TextureWrapMode.None },
            Srgb = false,
        };
        return _clyde.LoadTextureFromImage(image, "luam-thruster-plume", parameters);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var time = (float) _timing.RealTime.TotalSeconds;
        var frameTime = Math.Clamp(time - _lastDraw, 0f, 0.1f);
        _lastDraw = time;
        var view = args.WorldAABB;
        var world = args.WorldHandle;
        world.UseShader(_shader);
        _nextLevels.Clear();

        var query = _entities.EntityQueryEnumerator<ThrusterComponent, SpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var sprite, out var xform))
        {
            if (xform.MapID != args.MapId || !sprite.Visible || _gyroscopes.Is(uid)
                || !_sprites.LayerMapTryGet((uid, sprite), ThrusterVisualLayers.ThrustingUnshaded, out var plumeIndex, false)
                || sprite[plumeIndex] is not SpriteComponent.Layer plume)
            {
                continue;
            }

            // -- Факел разгорается и гаснет за доли секунды, а не мигает вместе со слоем выхлопа
            var level = _levels.GetValueOrDefault(uid);
            level = plume.Visible
                ? MathF.Min(1f, level + IgniteRate * frameTime)
                : MathF.Max(0f, level - FadeRate * frameTime);
            if (level <= 0f)
                continue;

            _nextLevels[uid] = level;
            var ease = level * level * (3f - 2f * level);

            // -- Слой выхлопа стоит над соплом (offset 0,1): его нижний край и есть срез сопла
            var size = (Vector2) plume.PixelSize / EyeManager.PixelsPerMeter * plume.Scale * sprite.Scale;
            var width = MathF.Abs(size.X) * 0.8f;
            var length = MathF.Abs(size.Y);
            var (position, rotation) = _transforms.GetWorldPositionRotation(xform);
            if (!view.Enlarged(length * 1.5f + 1f).Contains(position))
                continue;

            var forward = rotation.RotateVec(Vector2.UnitY);
            var nozzle = position + rotation.RotateVec((sprite.Offset + plume.Offset) * sprite.Scale - new Vector2(0f, length / 2f));

            var outer = PlumeColor(plume);
            var core = Color.InterpolateBetween(outer, Color.White, 0.7f);
            var nozzleColor = Color.InterpolateBetween(outer, Color.White, 0.35f);
            var phase = uid.Id * 1.7f;
            var flicker = 0.88f + 0.08f * MathF.Sin(time * 31f + phase) + 0.04f * MathF.Sin(time * 57f + phase * 2.3f);
            var reach = length * flicker * (0.45f + 0.55f * ease);
            Blob(world, nozzle + forward * (reach * 0.5f), width * 1.1f, reach * 1.25f, rotation, outer.WithAlpha(0.32f * flicker * ease));
            Blob(world, nozzle + forward * (reach * 0.22f), width * 0.5f, reach * 0.55f, rotation, core.WithAlpha(0.5f * flicker * ease));
            Blob(world, nozzle + forward * 0.04f, width * 1.15f, width * 0.55f, rotation, nozzleColor.WithAlpha(0.4f * ease));
        }

        (_levels, _nextLevels) = (_nextLevels, _levels);
        world.UseShader(null);
    }

    // -- Средний цвет ярких пикселей кадров выхлопа, доведённый до полной насыщенности; считается один раз на состояние
    private Color PlumeColor(SpriteComponent.Layer plume)
    {
        if (plume.ActualRsi is not { } rsi)
            return Fallback;

        var key = (rsi.Path, plume.State.Name ?? string.Empty);
        if (_colors.TryGetValue(key, out var color))
            return color;

        color = Fallback;
        try
        {
            using var stream = _resources.ContentFileRead(rsi.Path / $"{key.Item2}.png");
            using var image = Image.Load<Rgba32>(stream);
            float r = 0f, g = 0f, b = 0f, total = 0f;
            foreach (var pixel in image.GetPixelSpan())
            {
                if (pixel.A < 80)
                    continue;

                var weight = pixel.A / 255f * (pixel.R + pixel.G + pixel.B) / 765f;
                r += pixel.R * weight;
                g += pixel.G * weight;
                b += pixel.B * weight;
                total += weight;
            }

            var max = MathF.Max(r, MathF.Max(g, b));
            if (total > 0f && max > 0f)
                color = new Color(r / max, g / max, b / max);
        }
        catch (Exception)
        {
            color = Fallback;
        }

        _colors[key] = color;
        return color;
    }

    private void Blob(DrawingHandleWorld world, Vector2 center, float across, float along, Angle rotation, Color color)
    {
        var box = Box2.CenteredAround(center, new Vector2(across, along));
        world.DrawTextureRect(_blob, new Box2Rotated(box, rotation, center), color);
    }

    protected override void DisposeBehavior()
    {
        _blob.Dispose();
        base.DisposeBehavior();
    }
}
