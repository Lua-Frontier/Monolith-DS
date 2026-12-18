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
// -- Each streak keeps its launch velocity in camera-relative, world-aligned coordinates.
public sealed partial class SpeedStreaksOverlay : Overlay
{
    private const int Count = 80;
    private const float Cell = 40f;
    private const float MinSpeed = 8f;
    private const float FullSpeed = 30f;
    private const float StreakTime = 0.09f;
    private const float MaxLength = 6f;
    private const float FadeRate = 2.5f;
    private const int TextureHeight = 16;
    private static readonly ProtoId<ShaderPrototype> Unshaded = "unshaded";
    private static readonly Color StreakColor = Color.FromHex("#cfe3ff");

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
            var depth = _random.NextFloat(0.15f, 0.85f);
            _motes[i] = new Mote(
                new Vector2(_random.NextFloat(0f, Cell), _random.NextFloat(0f, Cell)),
                depth,
                _random.NextFloat(0.35f, 1f) * (0.4f + depth * 0.6f),
                _random.NextFloat(0.25f, 0.38f));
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
        var starting = _strength <= 0.01f;
        _strength += Math.Clamp(target - _strength, -FadeRate * dt, FadeRate * dt);
        if (_strength <= 0.01f)
            return false;

        var eye = args.Viewport.Eye.Position.Position;
        for (var i = 0; i < _motes.Length; i++)
        {
            ref var mote = ref _motes[i];
            mote.Age += dt;
            if (!starting && mote.Age < mote.Lifetime)
                continue;

            // Stagger births. Only a new streak picks up a turn, even during a reversal.
            mote.Age = starting ? mote.Lifetime * i / Count : mote.Age - mote.Lifetime;
            mote.Length = speed > MinSpeed ? MathF.Min(speed * mote.Depth * StreakTime, MaxLength) : 0f;
            if (mote.Length <= 0f)
                continue;

            mote.Velocity = -velocity * mote.Depth;
            mote.Angle = new Angle(MathF.Atan2(mote.Velocity.Y, mote.Velocity.X));
            // The periodic field sets the initial position only. The bright tip then leads the tail.
            mote.Origin = mote.Seed - eye * mote.Depth - mote.Velocity * mote.Age;
        }
        return true;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var eye = args.Viewport.Eye!.Position.Position;
        var bounds = args.WorldAABB;
        var world = args.WorldHandle;
        world.UseShader(_shader);

        foreach (ref readonly var mote in _motes.AsSpan())
        {
            var length = mote.Length;
            if (length < 0.05f)
                continue;

            var age = mote.Age / mote.Lifetime;
            var fade = MathF.Min(1f, MathF.Min(age / 0.16f, (1f - age) / 0.28f));
            var anchor = eye + mote.Origin + mote.Velocity * mote.Age;
            var startX = anchor.X + MathF.Ceiling((bounds.Left - length - anchor.X) / Cell) * Cell;
            var startY = anchor.Y + MathF.Ceiling((bounds.Bottom - length - anchor.Y) / Cell) * Cell;
            var color = StreakColor.WithAlpha(_strength * mote.Brightness * fade * 0.36f);
            var width = 0.03f + mote.Depth * 0.03f;
            var half = Vector2.Normalize(mote.Velocity) * (length / 2f);

            for (var x = startX; x <= bounds.Right + length; x += Cell)
            {
                for (var y = startY; y <= bounds.Top + length; y += Cell)
                {
                    var head = new Vector2(x, y);
                    var center = head - half;
                    var box = Box2.CenteredAround(center, new Vector2(length, width));
                    world.DrawTextureRect(_line, new Box2Rotated(box, mote.Angle, center), color);
                }
            }
        }

        world.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        _line.Dispose();
        base.DisposeBehavior();
    }

    private struct Mote(Vector2 seed, float depth, float brightness, float lifetime)
    {
        public readonly Vector2 Seed = seed;
        public readonly float Depth = depth;
        public readonly float Brightness = brightness;
        public readonly float Lifetime = lifetime;
        public float Age;
        public Vector2 Origin;
        public Vector2 Velocity;
        public Angle Angle;
        public float Length;
    }
}
