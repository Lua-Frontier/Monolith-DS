using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._LuaM.Graphics;

// -- Лазеры: мягкое свечение вдоль луча и искры в точке попадания. Рисуется до свечения экрана, поэтому оно их подхватывает
public sealed partial class LaserEffectsOverlay : Overlay
{
    private const int MaxBeams = 32;
    private const int MaxSparks = 256;
    private const float BeamLife = 0.18f;
    private const float HaloWidth = 0.32f;
    private const float CoreWidth = 0.07f;
    private const float SparkDrag = 6f;
    private const int TextureHeight = 32;
    private static readonly ProtoId<ShaderPrototype> Unshaded = "unshaded";

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly OwnedTexture _line;
    private readonly ShaderInstance _shader;
    private readonly List<Beam> _beams = new();
    private readonly List<Spark> _sparks = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public LaserEffectsOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _shader = _prototypes.Index(Unshaded).Instance();
        _line = CreateLineTexture();
        ZIndex = 998;
    }

    private OwnedTexture CreateLineTexture()
    {
        using var image = new Image<Rgba32>(Configuration.Default, 4, TextureHeight);
        var pixels = image.GetPixelSpan();
        for (var y = 0; y < TextureHeight; y++)
        {
            var v = (y + 0.5f) / TextureHeight * 2f - 1f;
            var alpha = (byte) (MathF.Exp(-v * v * 4f) * MathF.Max(0f, 1f - v * v) * 255f);
            for (var x = 0; x < 4; x++)
                pixels[y * 4 + x] = new Rgba32(255, 255, 255, alpha);
        }

        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = true, WrapMode = TextureWrapMode.None },
            Srgb = false,
        };
        return _clyde.LoadTextureFromImage(image, "luam-laser-line", parameters);
    }

    // -- Луч хранится в координатах грида стрелка: корабль на скорости уносит его вместе с пушкой, а не оставляет в мире
    public void AddBeam(EntityUid relative, Vector2 from, Vector2 to, Color color)
    {
        if (_beams.Count >= MaxBeams)
            _beams.RemoveAt(0);

        _beams.Add(new Beam(relative, from, to, color, Now));
    }

    // -- Искры отскакивают назад, к стрелку, веером; живут доли секунды и тормозятся
    public void AddImpact(MapId map, Vector2 position, Vector2 shotDirection, Color color)
    {
        var count = _random.Next(6, 10);
        for (var i = 0; i < count && _sparks.Count < MaxSparks; i++)
        {
            var spread = Angle.FromDegrees(_random.NextFloat(-75f, 75f));
            var velocity = spread.RotateVec(-shotDirection) * _random.NextFloat(2.5f, 5.5f);
            _sparks.Add(new Spark(map, position, velocity, color, Now, _random.NextFloat(0.18f, 0.32f)));
        }
    }

    private float Now => (float) _timing.RealTime.TotalSeconds;

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _beams.Count > 0 || _sparks.Count > 0;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var now = Now;
        var bounds = args.WorldAABB.Enlarged(HaloWidth);
        var world = args.WorldHandle;
        world.UseShader(_shader);

        for (var i = _beams.Count - 1; i >= 0; i--)
        {
            var beam = _beams[i];
            var age = (now - beam.Start) / BeamLife;
            if (age >= 1f || !_entities.TryGetComponent(beam.Relative, out TransformComponent? relative))
            {
                _beams.RemoveAt(i);
                continue;
            }

            if (relative.MapID != args.MapId)
                continue;

            var matrix = _transforms.GetWorldMatrix(relative);
            var from = Vector2.Transform(beam.From, matrix);
            var to = Vector2.Transform(beam.To, matrix);
            if (!bounds.Intersects(new Box2(Vector2.Min(from, to), Vector2.Max(from, to))))
                continue;

            var fade = 1f - age;
            fade *= fade;
            DrawLine(world, from, to, HaloWidth, beam.Color.WithAlpha(0.35f * fade));
            DrawLine(world, from, to, CoreWidth, Color.InterpolateBetween(beam.Color, Color.White, 0.6f).WithAlpha(0.9f * fade));
        }

        // -- Положение считается от возраста, а не шагом по кадрам: не прыгает после простоя и не ускоряется от второго вьюпорта
        for (var i = _sparks.Count - 1; i >= 0; i--)
        {
            var spark = _sparks[i];
            var time = now - spark.Start;
            var age = time / spark.Life;
            if (age >= 1f)
            {
                _sparks.RemoveAt(i);
                continue;
            }

            if (spark.Map != args.MapId)
                continue;

            var decay = MathF.Exp(-SparkDrag * time);
            var position = spark.Origin + spark.Velocity * ((1f - decay) / SparkDrag);
            var tail = position - spark.Velocity * (decay * 0.035f);
            if (!bounds.Contains(position) && !bounds.Contains(tail))
                continue;

            var color = Color.InterpolateBetween(Color.White, spark.Color, age);
            DrawLine(world, tail, position, 0.05f, color.WithAlpha(1f - age));
        }

        world.UseShader(null);
    }

    private void DrawLine(DrawingHandleWorld world, Vector2 from, Vector2 to, float width, Color color)
    {
        var delta = to - from;
        var length = delta.Length();
        if (length < 0.001f)
            return;

        var center = (from + to) / 2f;
        var box = Box2.CenteredAround(center, new Vector2(length, width));
        world.DrawTextureRect(_line, new Box2Rotated(box, new Angle(MathF.Atan2(delta.Y, delta.X)), center), color);
    }

    protected override void DisposeBehavior()
    {
        _line.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct Beam(EntityUid Relative, Vector2 From, Vector2 To, Color Color, float Start);

    private readonly record struct Spark(MapId Map, Vector2 Origin, Vector2 Velocity, Color Color, float Start, float Life);
}
