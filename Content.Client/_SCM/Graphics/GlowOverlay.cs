using System.Numerics;
using Content.Shared.Projectiles;
using Robust.Client.ComponentTrees; // SCM
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._SCM.Graphics;

public sealed partial class GlowOverlay : Overlay
{
    private const int MaxLevels = 6;
    private const int MinLevelSize = 4;
    private const int StreakLevel = 2;
    private const int MaxMaskSources = 512;
    private const float MaskSourceSize = 1f;
    private const float BaseIntensity = 0.09f;
    private const float StreakIntensity = 0.06f;
    private static readonly Vector3 StreakTint = new(0.55f, 0.75f, 1f);
    private static readonly float[] StreakSteps = [1f, 4f, 16f];
    private static readonly ProtoId<ShaderPrototype> PrefilterShader = "SCMGlowPrefilter";
    private static readonly ProtoId<ShaderPrototype> DownsampleShader = "SCMGlowDownsample";
    private static readonly ProtoId<ShaderPrototype> UpsampleShader = "SCMGlowUpsample";
    private static readonly ProtoId<ShaderPrototype> StreakShader = "SCMGlowStreak";
    private static readonly ProtoId<ShaderPrototype> CompositeShader = "SCMGlowComposite";
    private static readonly ProtoId<ShaderPrototype> MaskShader = "SCMHeatHazeSource";

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private ILightManager _light = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly SpriteSystem _sprites;
    // SCM-start
    private readonly LightTreeSystem _lightTree;
    private readonly HashSet<Entity<SharedPointLightComponent, TransformComponent>> _lights = new();
    // SCM-end
    private readonly EffectSourcesSystem _effects;
    private readonly ShaderInstance _prefilter;
    private readonly ShaderInstance _downsample;
    private readonly ShaderInstance _upsample;
    private readonly ShaderInstance _streak;
    private readonly ShaderInstance _composite;
    private readonly ShaderInstance _maskSource;
    private readonly List<IRenderTexture> _levels = new();
    private readonly IRenderTexture?[] _streakTargets = new IRenderTexture?[2];
    private IRenderTexture? _mask;
    private Vector2i _levelsFor;

    private readonly Action _drawPass;
    private DrawingHandleScreen? _passScreen;
    private ShaderInstance? _passShader;
    private Vector2i _passSize;
    private bool _streaks = true;

    public float Intensity = 1f;
    // SCM-start
    public bool ColorBleed;
    public bool SoftHighlights;
    // SCM-end
    public bool Streaks
    {
        get => _streaks;
        set
        {
            _streaks = value;
            if (!value)
                DisposeStreakTargets();
        }
    }

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    public GlowOverlay()
    {
        IoCManager.InjectDependencies(this);
        _drawPass = DrawPass;
        _transforms = _entities.System<SharedTransformSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _lightTree = _entities.System<LightTreeSystem>(); // SCM
        _effects = _entities.System<EffectSourcesSystem>();
        _prefilter = _prototypes.Index(PrefilterShader).InstanceUnique();
        _downsample = _prototypes.Index(DownsampleShader).InstanceUnique();
        _upsample = _prototypes.Index(UpsampleShader).InstanceUnique();
        _streak = _prototypes.Index(StreakShader).InstanceUnique();
        _composite = _prototypes.Index(CompositeShader).InstanceUnique();
        _maskSource = _prototypes.Index(MaskShader).InstanceUnique();
        // -- Раньше остальных мировых оверлеев: полоски здоровья и иконки поверх не светятся
        ZIndex = -100;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return Intensity > 0f && args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var viewport = args.Viewport;
        EnsureTargets(viewport.Size);
        if (_levels.Count == 0 || _mask == null)
            return;

        DrawMask(args.WorldHandle, viewport.GetWorldToLocalMatrix(), viewport.Size, args.MapId, args.WorldAABB.Enlarged(1f));

        var screen = args.RenderHandle.DrawingHandleScreen;
        _prefilter.SetParameter("sceneTexture", ScreenTexture);
        _prefilter.SetParameter("lightTexture", viewport.LightRenderTarget.Texture);
        _prefilter.SetParameter("maskTexture", _mask.Texture);
        _prefilter.SetParameter("sceneTexel", Vector2.One / (Vector2) viewport.Size);
        _prefilter.SetParameter("useLight", LightingDrawn(args) ? 1f : 0f);
        Pass(screen, _levels[0], _prefilter, true);

        for (var i = 1; i < _levels.Count; i++)
        {
            _downsample.SetParameter("source", _levels[i - 1].Texture);
            _downsample.SetParameter("sourceTexel", Vector2.One / (Vector2) _levels[i - 1].Size);
            Pass(screen, _levels[i], _downsample, true);
        }

        // -- Блики берутся до апсемпла: он складывает уровни прямо в них
        var streak = Streaks ? DrawStreaks(screen) : null;

        for (var i = _levels.Count - 2; i >= 0; i--)
        {
            _upsample.SetParameter("source", _levels[i + 1].Texture);
            _upsample.SetParameter("sourceTexel", Vector2.One / (Vector2) _levels[i + 1].Size);
            Pass(screen, _levels[i], _upsample, false);
        }

        var world = args.WorldHandle;
        _composite.SetParameter("sceneTexture", ScreenTexture);
        _composite.SetParameter("glowTexture", _levels[0].Texture);
        _composite.SetParameter("streakTexture", streak ?? _levels[0].Texture);
        _composite.SetParameter("intensity", Intensity * BaseIntensity);
        // SCM-start
        _composite.SetParameter("colorBleed", ColorBleed ? 1f : 0f);
        _composite.SetParameter("softHighlights", SoftHighlights ? 1f : 0f);
        // SCM-end
        _composite.SetParameter("streakIntensity", streak == null ? 0f : Intensity * StreakIntensity);
        _composite.SetParameter("streakTint", StreakTint);
        world.UseShader(_composite);
        world.DrawRect(args.WorldBounds, Color.White);
        world.UseShader(null);
    }

    // -- Пиксели вокруг включённых источников света светятся и на освещённом фоне, где их не отличить по яркости
    private void DrawMask(DrawingHandleWorld world, Matrix3x2 worldToLocal, Vector2i viewportSize, MapId mapId, Box2 bounds)
    {
        var mask = _mask!;
        var worldToMask = worldToLocal * Matrix3x2.CreateScale(
            mask.Size.X / (float) viewportSize.X,
            mask.Size.Y / (float) viewportSize.Y);
        var entities = _entities;
        var transforms = _transforms;
        var shader = _maskSource;
        var sprites = _sprites;
        _lightTree.QueryAabb(_lights, mapId, bounds); // SCM
        world.RenderInRenderTarget(mask, () =>
        {
            world.SetTransform(worldToMask);
            world.UseShader(shader);
            var drawn = 0;
            // SCM-start
            foreach (var (uid, light, xform) in _lights)
            {
                if (drawn >= MaxMaskSources)
                    break;

                if (!light.Enabled || light.ContainerOccluded || light.Energy <= 0f ||
                    !entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.AddToTree || sprite.Color.A <= 0f ||
                    entities.HasComponent<ProjectileComponent>(uid))
                    continue;

                var (origin, angle) = transforms.GetWorldPositionRotation(xform);
                var position = origin + angle.RotateVec(light.Offset);
                if (!bounds.Contains(position))
                    continue;

                var strength = Math.Clamp(light.Energy, 0.35f, 1f);
                world.DrawTextureRect(Texture.White,
                    Box2.CenteredAround(position, new Vector2(MaskSourceSize)),
                    new Color(strength, strength, strength));
                drawn++;
            }
            // SCM-end

            // -- Факелы двигателей: у них нет своего источника света, а без маски на светлом фоне они не светятся
            foreach (var (uid, xform) in _effects.Thrusters(mapId))
            {
                if (drawn >= MaxMaskSources)
                    break;

                if (!entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.Visible || sprite.ContainerOccluded
                    || !sprites.LayerMapTryGet((uid, sprite), EffectSourcesSystem.ThrusterPlumeKey, out var plumeIndex, false) // SCM
                    || sprite[plumeIndex] is not SpriteComponent.Layer { Visible: true } plume)
                {
                    continue;
                }

                var (position, rotation) = transforms.GetWorldPositionRotation(xform);
                if (!bounds.Contains(position))
                    continue;

                var center = position + rotation.RotateVec((sprite.Offset + plume.Offset) * sprite.Scale);
                world.DrawTextureRect(Texture.White, Box2.CenteredAround(center, new Vector2(MaskSourceSize)), Color.White);
                drawn++;
            }

            world.UseShader(null);
            world.SetTransform(Matrix3x2.Identity);
        }, Color.Black);
        _lights.Clear(); // SCM
    }

    private Texture? DrawStreaks(DrawingHandleScreen screen)
    {
        if (_levels.Count <= StreakLevel)
            return null;

        var source = _levels[StreakLevel];
        var first = _streakTargets[0] ??= CreateStreakTarget(source.Size, 0);
        var second = _streakTargets[1] ??= CreateStreakTarget(source.Size, 1);
        IRenderTexture read = source;
        IRenderTexture write = first;
        for (var i = 0; i < StreakSteps.Length; i++)
        {
            _streak.SetParameter("source", read.Texture);
            _streak.SetParameter("sourceTexel", Vector2.One / (Vector2) read.Size);
            _streak.SetParameter("stride", StreakSteps[i]);
            _streak.SetParameter("extract", i == 0 ? 1f : 0f);
            Pass(screen, write, _streak, true);
            read = write;
            write = write == first ? second : first;
        }

        return read.Texture;
    }

    private bool LightingDrawn(in OverlayDrawArgs args)
    {
        // SCM-start
        return _light.Enabled && _light.DrawLighting && args.Viewport.Eye is { DrawLight: true } &&
               _entities.TryGetComponent(args.MapUid, out MapComponent? map) && map.LightingEnabled;
        // SCM-end
    }

    // RenderInRenderTarget вызывает делегат синхронно. Один делегат на все проходы пирамиды.
    private void Pass(DrawingHandleScreen screen, IRenderTexture target, ShaderInstance shader, bool clear)
    {
        _passScreen = screen;
        _passShader = shader;
        _passSize = target.Size;
        // SCM-start
        try
        {
            screen.RenderInRenderTarget(target, _drawPass, clear ? Color.Black : (Color?) null);
        }
        finally
        {
            _passScreen = null;
            _passShader = null;
        }
        // SCM-end
    }

    private void DrawPass()
    {
        var screen = _passScreen!;
        screen.SetTransform(Matrix3x2.Identity);
        screen.UseShader(_passShader);
        screen.DrawRect(UIBox2.FromDimensions(Vector2.Zero, _passSize), Color.White);
        screen.UseShader(null);
    }

    private void EnsureTargets(Vector2i viewportSize)
    {
        if (_levelsFor == viewportSize)
            return;

        DisposeTargets();
        _levelsFor = viewportSize;
        var size = viewportSize / 2;
        var sampling = new TextureSampleParameters { Filter = true };
        var format = new RenderTargetFormatParameters(RenderTargetColorFormat.R11FG11FB10F);
        while (_levels.Count < MaxLevels && size.X >= MinLevelSize && size.Y >= MinLevelSize)
        {
            _levels.Add(_clyde.CreateRenderTarget(size, format, sampling, $"scm-glow-{_levels.Count}"));
            size /= 2;
        }

        if (_levels.Count == 0)
            return;

        _mask = _clyde.CreateRenderTarget(_levels[0].Size,
            new RenderTargetFormatParameters(RenderTargetColorFormat.R8), sampling, "scm-glow-mask");
    }

    private IRenderTexture CreateStreakTarget(Vector2i size, int index)
    {
        return _clyde.CreateRenderTarget(size,
            new RenderTargetFormatParameters(RenderTargetColorFormat.R11FG11FB10F),
            new TextureSampleParameters { Filter = true }, $"scm-glow-streak-{index}");
    }

    private void DisposeStreakTargets()
    {
        for (var i = 0; i < _streakTargets.Length; i++)
        {
            _streakTargets[i]?.Dispose();
            _streakTargets[i] = null;
        }
    }

    private void DisposeTargets()
    {
        foreach (var level in _levels)
            level.Dispose();
        _levels.Clear();
        DisposeStreakTargets();
        _mask?.Dispose();
        _mask = null;
        _levelsFor = default;
    }

    protected override void DisposeBehavior()
    {
        DisposeTargets();
        _prefilter.Dispose();
        _downsample.Dispose();
        _upsample.Dispose();
        _streak.Dispose();
        _composite.Dispose();
        _maskSource.Dispose();
        base.DisposeBehavior();
    }
}
