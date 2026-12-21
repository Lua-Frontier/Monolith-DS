using System.Numerics;
using Content.Client.Parallax;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.Utility;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._LuaM.Graphics;

// -- Ощущение скорости в космосе: резкие полосы-пылинки на разной глубине, вытянутые вдоль движения.
// -- Размытие всего фона на пиксель-арте выглядит грязно, поэтому вместо него — отдельные штрихи, как в Endless Sky.
// -- One short motion history drives every depth layer.
public sealed partial class SpeedStreaksOverlay : Overlay
{
    private const int Count = 64;
    private const float Cell = 40f;
    private const float MinSpeed = 8f;
    private const float FullSpeed = 30f;
    private const float StreakTime = 0.07f;
    private const float Period = Cell * 8f;
    private const float MaxLength = 5f;
    private const int CurveSteps = 4;
    private const float FadeRate = 2.5f;
    private const int TextureHeight = 16;
    private static readonly ProtoId<ShaderPrototype> Unshaded = "unshaded";
    private static readonly Color StreakColor = Color.FromSrgb(Color.FromHex("#cfe3ff"));

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;

    private readonly SharedPhysicsSystem _physics;
    private readonly ShaderInstance _shader;
    private readonly OwnedTexture _line;
    private readonly Mote[] _motes = new Mote[Count];
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[6 * 128];
    private readonly Vector2[] _path = new Vector2[CurveSteps + 1];
    private readonly Vector2[] _normals = new Vector2[CurveSteps + 1];
    private readonly Motion[] _history = new Motion[64];
    private int _next;
    private int _samples;
    private Vector2 _offset;
    private Vector2 _middle;
    private Vector2 _tail;
    private MapId _map;
    private EntityUid? _viewer;
    private float _strength;
    private double _lastDraw;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld;

    public SpeedStreaksOverlay()
    {
        IoCManager.InjectDependencies(this);
        _physics = _entities.System<SharedPhysicsSystem>();
        _shader = _prototypes.Index(Unshaded).Instance();
        _line = CreateLineTexture();
        ZIndex = ParallaxSystem.ParallaxZIndex + 10;
        for (var i = 0; i < Count; i++)
        {
            // Every layer repeats after Period metres, keeping offsets small on long flights.
            var depth = (2 + i % 6) / 8f;
            _motes[i] = new Mote(
                new Vector2(_random.NextFloat(0f, Cell), _random.NextFloat(0f, Cell)),
                depth,
                _random.NextFloat(0.35f, 1f) * (0.4f + depth * 0.6f),
                0.015f * (1f + depth));
        }
    }

    private OwnedTexture CreateLineTexture()
    {
        using var image = new Image<Rgba32>(Configuration.Default, 16, TextureHeight);
        var pixels = image.GetPixelSpan();
        for (var y = 0; y < TextureHeight; y++)
        {
            var v = (y + 0.5f) / TextureHeight * 2f - 1f;
            for (var x = 0; x < 16; x++)
            {
                // -- Голова штриха яркая, хвост гаснет: читается направление движения
                var u = (x + 0.5f) / 16f;
                var alpha = MathF.Max(0f, 1f - v * v) * MathF.Pow(u, 1.5f);
                pixels[y * 16 + x] = new Rgba32(255, 255, 255, (byte) (alpha * 255f));
            }
        }

        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = true, WrapMode = TextureWrapMode.None },
            Srgb = false,
        };
        return _clyde.LoadTextureFromImage(image, "luam-speed-streak", parameters);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye == null || args.Viewport.Eye != _eye.CurrentEye)
            return false;

        var now = _timing.RealTime.TotalSeconds;
        var dt = (float) (now - _lastDraw);
        _lastDraw = now;
        var viewer = _player.LocalEntity;
        if (_map != args.MapId || _viewer != viewer || dt > 0.25f || dt < 0f)
        {
            _map = args.MapId;
            _viewer = viewer;
            _strength = 0f;
            dt = 0f;
        }

        var velocity = viewer is { } local ? _physics.GetMapLinearVelocity(local) : Vector2.Zero;
        var speed = velocity.Length();
        var target = Math.Clamp((speed - MinSpeed) / (FullSpeed - MinSpeed), 0f, 1f);
        if (_strength <= 0.01f)
            _samples = 0;

        _strength += Math.Clamp(target - _strength, -FadeRate * dt, FadeRate * dt);
        if (_strength <= 0.01f || dt <= 0f)
            return false;

        _offset += velocity * dt;
        _offset.X %= Period;
        _offset.Y %= Period;
        _history[_next] = new Motion(velocity, dt);
        _next = (_next + 1) % _history.Length;
        _samples = Math.Min(_samples + 1, _history.Length);

        // Integrate in seconds so the two halves cover the same distance at any frame rate.
        _middle = _tail = Vector2.Zero;
        var age = 0f;
        for (var i = 1; i <= _samples && age < StreakTime; i++)
        {
            var step = _history[(_next - i + _history.Length) % _history.Length];
            _middle += step.Velocity * Math.Clamp(StreakTime * 0.5f - age, 0f, step.Duration);
            _tail += step.Velocity * MathF.Min(StreakTime - age, step.Duration);
            age += step.Duration;
        }

        // Fold a tight U-turn into a single retracting stroke instead of drawing over itself.
        var back = _tail - _middle;
        var length = _middle.Length() + back.Length();
        var dot = Vector2.Dot(_middle, back);
        if (dot < 0f)
        {
            var cosine = dot / (_middle.Length() * back.Length());
            _middle = Vector2.Lerp(_middle, _tail * 0.5f, MathF.Min(1f, -cosine * 1.3f));
        }

        if (length > MaxLength)
        {
            _middle *= MaxLength / length;
            _tail *= MaxLength / length;
        }

        return _tail.LengthSquared() > 0.0025f;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var eye = args.Viewport.Eye!.Position.Position;
        var world = args.WorldHandle;
        var bounds = args.WorldAABB;
        var segments = BuildPath();
        var count = 0;
        world.UseShader(_shader);
        foreach (var mote in _motes)
        {
            var tail = _tail * mote.Depth;
            var middle = _middle * mote.Depth;
            var anchor = eye + mote.Seed - _offset * mote.Depth;
            var left = bounds.Left - MathF.Max(0f, MathF.Max(tail.X, middle.X)) - mote.Width;
            var bottom = bounds.Bottom - MathF.Max(0f, MathF.Max(tail.Y, middle.Y)) - mote.Width;
            var right = bounds.Right - MathF.Min(0f, MathF.Min(tail.X, middle.X)) + mote.Width;
            var top = bounds.Top - MathF.Min(0f, MathF.Min(tail.Y, middle.Y)) + mote.Width;
            var startX = anchor.X + MathF.Ceiling((left - anchor.X) / Cell) * Cell;
            var startY = anchor.Y + MathF.Ceiling((bottom - anchor.Y) / Cell) * Cell;
            var color = StreakColor.WithAlpha(_strength * mote.Brightness * 0.36f);
            for (var x = startX; x <= right; x += Cell)
            for (var y = startY; y <= top; y += Cell)
            {
                if (count + segments * 6 > _vertices.Length)
                {
                    world.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _line, _vertices.AsSpan(0, count));
                    count = 0;
                }

                var head = new Vector2(x, y);
                var from = head;
                var side = _normals[0] * mote.Width;
                for (var i = 1; i <= segments; i++)
                {
                    var to = head + _path[i] * mote.Depth;
                    var next = _normals[i] * mote.Width;
                    Segment(ref count, from, to, side, next, 1f - (i - 1f) / segments, 1f - (float) i / segments, color);
                    from = to;
                    side = next;
                }
            }
        }

        if (count > 0)
            world.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _line, _vertices.AsSpan(0, count));

        world.UseShader(null);
    }

    // Straight flight takes one quad. Only a visible turn needs a shared quadratic curve.
    private int BuildPath()
    {
        var normal = Perpendicular(_tail);
        if (MathF.Abs(Vector2.Dot(normal, _middle)) <= 0.025f)
        {
            _path[1] = _tail;
            _normals[0] = _normals[1] = normal;
            return 1;
        }

        for (var i = 0; i <= CurveSteps; i++)
        {
            var t = (float) i / CurveSteps;
            _path[i] = 2f * (1f - t) * t * _middle + t * t * _tail;
            _normals[i] = Perpendicular(Vector2.Lerp(_middle, _tail - _middle, t));
        }

        return CurveSteps;
    }

    private static Vector2 Perpendicular(Vector2 v) => new Vector2(-v.Y, v.X) / v.Length();

    private void Segment(ref int count, Vector2 from, Vector2 to, Vector2 a, Vector2 b, float u, float v, Color color)
    {
        var p = new DrawVertexUV2DColor(from - a, new Vector2(u, 0), color);
        var q = new DrawVertexUV2DColor(to + b, new Vector2(v, 1), color);
        _vertices[count++] = p;
        _vertices[count++] = new DrawVertexUV2DColor(to - b, new Vector2(v, 0), color);
        _vertices[count++] = q;
        _vertices[count++] = p;
        _vertices[count++] = q;
        _vertices[count++] = new DrawVertexUV2DColor(from + a, new Vector2(u, 1), color);
    }

    protected override void DisposeBehavior()
    {
        _line.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct Motion(Vector2 Velocity, float Duration);
    private readonly record struct Mote(Vector2 Seed, float Depth, float Brightness, float Width);
}
