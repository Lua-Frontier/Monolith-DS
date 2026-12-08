using System.Numerics;
using Content.Shared.Explosion.Components;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

public sealed partial class ShockwaveOverlay : Overlay
{
    private const int MaxWaves = 8;
    private const float Duration = 0.65f;
    private const float MinRadius = 4f;
    private const float MaxRadius = 20f;
    private const float StrengthMeters = 0.35f;
    private const float ThicknessMeters = 0.9f;
    private static readonly ProtoId<ShaderPrototype> Shader = "LuaMShockwave";

    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly ShaderInstance _shader;
    private readonly Vector2[] _centers = new Vector2[MaxWaves];
    private readonly float[] _radii = new float[MaxWaves];
    private readonly float[] _thickness = new float[MaxWaves];
    private readonly float[] _strength = new float[MaxWaves];
    private readonly List<Wave> _waves = new();
    private readonly HashSet<EntityUid> _seen = new();
    private readonly HashSet<EntityUid> _alive = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
    public override bool RequestScreenTexture => true;

    public ShockwaveOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypes.Index(Shader).InstanceUnique();
        ZIndex = 1001;

        // -- Взрывы, шедшие до включения эффекта, не проигрываются задним числом
        var query = _entities.EntityQueryEnumerator<ExplosionVisualsComponent>();
        while (query.MoveNext(out var uid, out _))
            _seen.Add(uid);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        var now = (float) _timing.RealTime.TotalSeconds;
        TrackExplosions(now);
        for (var i = _waves.Count - 1; i >= 0; i--)
        {
            if (now - _waves[i].Start >= Duration)
                _waves.RemoveAt(i);
        }

        if (args.Viewport.Eye == null || args.Viewport.Eye != _eye.CurrentEye)
            return false;

        foreach (var wave in _waves)
        {
            if (wave.Map == args.MapId && args.WorldAABB.Enlarged(wave.Radius).Contains(wave.Center))
                return true;
        }

        return false;
    }

    private void TrackExplosions(float now)
    {
        _alive.Clear();
        var query = _entities.EntityQueryEnumerator<ExplosionVisualsComponent>();
        while (query.MoveNext(out var uid, out var visuals))
        {
            if (visuals.Epicenter.MapId == MapId.Nullspace)
                continue;

            _alive.Add(uid);
            if (_seen.Contains(uid) || _waves.Count >= MaxWaves)
                continue;

            _seen.Add(uid);

            var radius = Math.Clamp(visuals.Intensity.Count * 0.9f + 3f, MinRadius, MaxRadius);
            _waves.Add(new Wave(visuals.Epicenter.MapId, visuals.Epicenter.Position, radius, now));
        }

        _seen.IntersectWith(_alive);
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var viewport = args.Viewport;
        var pixelsPerMeter = ScreenWorldMapping.From(viewport).PixelsPerMeter;
        var now = (float) _timing.RealTime.TotalSeconds;
        Array.Clear(_strength);
        var index = 0;
        foreach (var wave in _waves)
        {
            if (wave.Map != args.MapId)
                continue;

            var t = Math.Clamp((now - wave.Start) / Duration, 0f, 1f);
            var grow = 1f - MathF.Pow(1f - t, 3f);
            var fade = MathF.Pow(1f - t, 1.5f);
            var radius = wave.Radius * grow;
            var thickness = ThicknessMeters * (0.6f + 0.4f * t);
            var extent = radius + thickness * 3f;
            if (!args.WorldAABB.Intersects(Box2.CenteredAround(wave.Center, new Vector2(extent * 2f))))
                continue;

            var center = viewport.WorldToLocal(wave.Center);
            center.Y = viewport.Size.Y - center.Y;
            _centers[index] = center;
            _radii[index] = radius * pixelsPerMeter;
            _thickness[index] = thickness * pixelsPerMeter;
            _strength[index] = StrengthMeters * pixelsPerMeter * fade * MathF.Min(1f, wave.Radius / 8f);
            index++;
        }

        if (index == 0)
            return;

        // -- Все волны в одном полноэкранном проходе: смещения складываются, перекрытия без швов
        _shader.SetParameter("sceneTexture", ScreenTexture);
        _shader.SetParameter("center", _centers);
        _shader.SetParameter("radius", _radii);
        _shader.SetParameter("thickness", _thickness);
        _shader.SetParameter("strength", _strength);
        var world = args.WorldHandle;
        world.UseShader(_shader);
        world.DrawRect(args.WorldBounds, Color.White);
        world.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct Wave(MapId Map, Vector2 Center, float Radius, float Start);
}
