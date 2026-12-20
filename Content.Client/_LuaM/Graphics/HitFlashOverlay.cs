using System.Numerics;
using Content.Shared.Mobs.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// -- Вспышка попадания вместо красного умножения спрайта: силуэт поражённого существа на миг светлеет и плавно гаснет.
// -- Умножением цвета спрайт можно только затемнить, поэтому силуэт рендерится в атлас и кладётся поверх аддитивно
public sealed partial class HitFlashOverlay : Overlay
{
    private const float Duration = 0.2f;
    private const int AtlasCells = 4;
    private const int CellPixels = 96;
    private const float CellHalfMeters = CellPixels / 2f / EyeManager.PixelsPerMeter;
    private static readonly ProtoId<ShaderPrototype> Shader = "LuaMHitFlash";
    private static readonly Color MobTint = Color.FromHex("#ff3d2e");

    [Dependency] private Robust.Client.Player.IPlayerManager _viewer = default!; // LuaM
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly SpriteSystem _sprites;
    private readonly ShaderInstance _shader;
    private readonly IRenderTexture _atlas;
    private readonly List<Flash> _flashes = new();
    private readonly List<Drawn> _drawn = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public HitFlashOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _shader = _prototypes.Index(Shader).Instance();
        _atlas = _clyde.CreateRenderTarget(new Vector2i(AtlasCells * CellPixels, AtlasCells * CellPixels),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
            new TextureSampleParameters { Filter = false },
            "luam-hit-flash-atlas");
    }

    // -- Только существа: силуэт стены — целый тайл, и светлый квадрат ложился поверх всего, что на ней висит.
    // -- Стенам, постройкам, предметам и существам крупнее ячейки атласа остаётся старое красное умножение
    public bool Add(EntityUid uid, Color color)
    {
        if (!_entities.HasComponent<MobStateComponent>(uid)
            || !_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !FitsCell(uid, sprite))
        {
            return false;
        }

        var damage = color.R > 0.8f && color.G < 0.3f && color.B < 0.3f;
        var tint = damage ? MobTint : color;
        var now = (float) _timing.RealTime.TotalSeconds;
        for (var i = 0; i < _flashes.Count; i++)
        {
            if (_flashes[i].Uid != uid)
                continue;

            _flashes.RemoveAt(i);
            break;
        }

        if (_flashes.Count >= AtlasCells * AtlasCells)
            _flashes.RemoveAt(0);

        _flashes.Add(new Flash(uid, tint, now));
        return true;
    }

    private bool FitsCell(EntityUid uid, SpriteComponent sprite)
    {
        var bounds = _sprites.GetLocalBounds((uid, sprite)).Translated(sprite.Offset);
        var radius = MathF.Max(MathF.Max(-bounds.Left, bounds.Right), MathF.Max(-bounds.Bottom, bounds.Top));
        return radius <= CellHalfMeters;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _flashes.Count > 0 && args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var now = (float) _timing.RealTime.TotalSeconds;
        _drawn.Clear();
        for (var i = _flashes.Count - 1; i >= 0; i--)
        {
            var flash = _flashes[i];
            var age = (now - flash.Start) / Duration;
            if (age >= 1f || !_entities.TryGetComponent(flash.Uid, out SpriteComponent? sprite)
                || !_entities.TryGetComponent(flash.Uid, out TransformComponent? xform))
            {
                _flashes.RemoveAt(i);
                continue;
            }

            // LuaM-start: this atlas contains the original sprite, including clothing.
            if (Content.Shared.IdentityManagement.Identity.HiddenByFrenzy(flash.Uid, _entities, _viewer.LocalEntity))
                continue;
            // LuaM-end
            if (xform.MapID != args.MapId || !sprite.Visible || sprite.ContainerOccluded || !FitsCell(flash.Uid, sprite))
                continue;

            // -- Резкое начало и мягкий хвост
            var fade = 1f - age;
            _drawn.Add(new Drawn(flash.Uid, sprite, xform, _drawn.Count, flash.Tint.WithAlpha(0.3f * fade * fade)));
        }

        if (_drawn.Count == 0)
            return;

        var viewport = args.Viewport;
        var eyeRotation = viewport.Eye?.Rotation ?? Angle.Zero;
        var handle = args.RenderHandle;
        var screen = handle.DrawingHandleScreen;
        var drawn = _drawn;
        var transforms = _transforms;
        screen.RenderInRenderTarget(_atlas, () =>
        {
            screen.SetTransform(Matrix3x2.Identity);
            try
            {
                foreach (var item in drawn)
                {
                    var center = CellCenter(item.Cell);
                    var halfCell = CellPixels / 2;
                    handle.SetScissor(new UIBox2i((int) center.X - halfCell, (int) center.Y - halfCell,
                        (int) center.X + halfCell, (int) center.Y + halfCell));
                    screen.DrawEntity(item.Uid, center, Vector2.One,
                        transforms.GetWorldRotation(item.Xform) + eyeRotation, Angle.Zero,
                        item.Sprite.EnableDirectionOverride ? item.Sprite.DirectionOverride : null, item.Sprite, item.Xform, transforms);
                }
            }
            finally
            {
                handle.SetScissor(null);
            }
        }, Color.Transparent);

        // -- Силуэт в атласе стоит относительно экрана, поэтому квад кладётся по экранным осям
        var screenCenter = viewport.Size / 2f;
        var origin = viewport.LocalToWorld(screenCenter).Position;
        var screenUp = origin - viewport.LocalToWorld(screenCenter + new Vector2(0f, 32f)).Position;
        screenUp = screenUp.LengthSquared() > 0f ? Vector2.Normalize(screenUp) : Vector2.UnitY;
        var screenRight = new Vector2(screenUp.Y, -screenUp.X);
        var half = CellPixels / 2f;
        var halfMeters = half / EyeManager.PixelsPerMeter;

        var world = args.WorldHandle;
        world.UseShader(_shader);
        foreach (var item in _drawn)
        {
            var position = _transforms.GetWorldPosition(item.Xform);
            var center = CellCenter(item.Cell);
            world.SetTransform(new Matrix3x2(screenRight.X, screenRight.Y, screenUp.X, screenUp.Y, position.X, position.Y));
            world.DrawTextureRectRegion(_atlas.Texture, new Box2(-halfMeters, -halfMeters, halfMeters, halfMeters),
                item.Color, new UIBox2(center.X - half, center.Y - half, center.X + half, center.Y + half));
        }

        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    private static Vector2 CellCenter(int index)
    {
        return new Vector2(index % AtlasCells * CellPixels + CellPixels / 2f, index / AtlasCells * CellPixels + CellPixels / 2f);
    }

    protected override void DisposeBehavior()
    {
        _atlas.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct Flash(EntityUid Uid, Color Tint, float Start);

    private readonly record struct Drawn(EntityUid Uid, SpriteComponent Sprite, TransformComponent Xform, int Cell, Color Color);
}
