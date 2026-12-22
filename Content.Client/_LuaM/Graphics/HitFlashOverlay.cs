using Content.Client.Graphics; // LuaM
using Content.Shared.Mobs.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// LuaM-start
public sealed partial class HitFlashOverlay : Overlay
{
    private const float Duration = 0.2f;
    private const int MaxFlashes = 16;
    private const float MaxRadius = 48f / EyeManager.PixelsPerMeter;
    private static readonly ProtoId<ShaderPrototype> Shader = "LuaMHitFlash";
    private static readonly Color MobTint = Color.FromHex("#ff3d2e");
    private static readonly string[] FlashBefore =
    [
        .. ContentPostShaderIds.AfterBaseEffects,
        .. ContentPostShaderIds.BeforeOutlines,
        ContentPostShaderIds.Blocking,
        ContentPostShaderIds.BerserkShadow,
    ];

    [Dependency] private Robust.Client.Player.IPlayerManager _viewer = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly SpriteSystem _sprites;
    private readonly List<ShaderInstance> _shaders = new();
    private readonly List<Flash> _flashes = new();
    private readonly List<SpriteComponent> _attached = new();

    // Scope the effect to this viewport's entity pass, including the sprite's normal draw order.
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities | OverlaySpace.WorldSpaceBelowFOV;

    public HitFlashOverlay()
    {
        IoCManager.InjectDependencies(this);
        _sprites = _entities.System<SpriteSystem>();
    }

    // Keep the original color animation for non-mobs and oversized sprites.
    public bool Add(EntityUid uid, Color color)
    {
        if (!_entities.HasComponent<MobStateComponent>(uid)
            || !_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !FitsFlash(uid, sprite))
        {
            return false;
        }

        var damage = color.R > 0.8f && color.G < 0.3f && color.B < 0.3f;
        var tint = damage ? MobTint : color;
        var now = _timing.RealTime.TotalSeconds;
        for (var i = 0; i < _flashes.Count; i++)
        {
            if (_flashes[i].Uid != uid)
                continue;

            _flashes.RemoveAt(i);
            break;
        }

        if (_flashes.Count >= MaxFlashes)
            _flashes.RemoveAt(0);

        _flashes.Add(new Flash(uid, tint, now));
        return true;
    }

    private bool FitsFlash(EntityUid uid, SpriteComponent sprite)
    {
        var bounds = _sprites.GetLocalBounds((uid, sprite)).Translated(sprite.Offset);
        var radius = MathF.Max(MathF.Max(-bounds.Left, bounds.Right), MathF.Max(-bounds.Bottom, bounds.Top));
        return radius <= MaxRadius;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _attached.Count > 0 || _flashes.Count > 0 && args.Space == OverlaySpace.WorldSpaceBelowEntities &&
               args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        Detach();
        if (args.Space != OverlaySpace.WorldSpaceBelowEntities)
            return;

        var now = _timing.RealTime.TotalSeconds;
        for (var i = _flashes.Count - 1; i >= 0; i--)
        {
            var flash = _flashes[i];
            var age = (float) (now - flash.Start) / Duration;
            if (age >= 1f || !_entities.TryGetComponent(flash.Uid, out SpriteComponent? sprite)
                || !_entities.TryGetComponent(flash.Uid, out TransformComponent? xform))
            {
                _flashes.RemoveAt(i);
                continue;
            }

            if (xform.MapID != args.MapId || !sprite.AddToTree || sprite.Color.A <= 0f || !FitsFlash(flash.Uid, sprite) ||
                Content.Shared.IdentityManagement.Identity.HiddenByFrenzy(flash.Uid, _entities, _viewer.LocalEntity))
                continue;

            // Clyde queues draws, so simultaneous hits need separate uniforms.
            if (_attached.Count == _shaders.Count)
                _shaders.Add(_prototypes.Index(Shader).InstanceUnique());

            var shader = _shaders[_attached.Count];
            var fade = 1f - age;
            shader.SetParameter("flashTint", flash.Tint.WithAlpha(0.3f * fade * fade));
            _sprites.SetPostShader(sprite, new SpriteComponent.PostShaderArgs(ContentPostShaderIds.HitFlash, shader)
            {
                Before = FlashBefore,
            });
            _attached.Add(sprite);
        }
    }

    private void Detach()
    {
        foreach (var sprite in _attached)
            _sprites.RemovePostShader(sprite, ContentPostShaderIds.HitFlash);

        _attached.Clear();
    }

    protected override void DisposeBehavior()
    {
        Detach();
        foreach (var shader in _shaders)
            shader.Dispose();

        base.DisposeBehavior();
    }

    private readonly record struct Flash(EntityUid Uid, Color Tint, double Start);
}
// LuaM-end
