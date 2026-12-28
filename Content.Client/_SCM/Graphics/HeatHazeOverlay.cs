using System.Numerics;
// SCM-start
using Content.Client._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Robust.Client.GameObjects;
// SCM-end
using Content.Client.Atmos.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Explosion.Components;
using Content.Shared.Shuttles.Components;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Graphics;

public sealed partial class HeatHazeOverlay : Overlay
{
    private const int MaxSources = 1024;
    private const float AmplitudeMeters = 0.09f;
    private const float HotGasMin = 340f;
    private const float HotGasMax = 900f;
    private static readonly ProtoId<ShaderPrototype> SourceShader = "SCMHeatHazeSource";
    private static readonly ProtoId<ShaderPrototype> HazeShader = "SCMHeatHaze";
    // SCM-start
    private static readonly Enum ThrusterStateKey = ThrusterVisualState.State;
    private static readonly Enum ThrustingKey = ThrusterVisualState.Thrusting;
    private static readonly Enum ReactorStatusKey = ReactorVisuals.Status;
    private static readonly Enum OnFireKey = FireVisuals.OnFire;
    private static readonly Enum FireStacksKey = FireVisuals.FireStacks;
    private static readonly Enum ExplosionProgressKey = ExplosionAppearanceData.Progress;
    // SCM-end

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly SharedMapSystem _maps;
    private readonly SharedAppearanceSystem _appearance;
    private readonly SpriteSystem _sprites; // SCM
    private readonly EffectSourcesSystem _effects;
    private readonly ShaderInstance _source;
    private readonly ShaderInstance _haze;
    private readonly List<HeatSource> _sources = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private IRenderTexture? _mask;
    private double _lastDraw;
    private Vector2 _flow;
    private Vector2 _detailFlow;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
    public override bool RequestScreenTexture => true;

    public HeatHazeOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _maps = _entities.System<SharedMapSystem>();
        _appearance = _entities.System<SharedAppearanceSystem>();
        _sprites = _entities.System<SpriteSystem>(); // SCM
        _effects = _entities.System<EffectSourcesSystem>();
        _source = _prototypes.Index(SourceShader).InstanceUnique();
        _haze = _prototypes.Index(HazeShader).InstanceUnique();
        ZIndex = 1000;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        _sources.Clear();
        if (args.Viewport.Eye == null || args.Viewport.Eye != _eye.CurrentEye)
            return false;

        var bounds = args.WorldAABB.Enlarged(2f);
        // Сначала редкие источники, чтобы большой горячий чанк не вытеснил их из маски.
        CollectExplosions(args.MapId, bounds);
        CollectReactors(args.MapId, bounds);
        CollectHoverJets(args.MapId, bounds); // SCM
        CollectBurning(args.MapId, bounds);
        if (_sources.Count < MaxSources)
            CollectThrusters(args.MapId, bounds);
        if (_sources.Count < MaxSources)
            CollectGas(args.MapId, args.WorldBounds, args.WorldAABB);
        return _sources.Count > 0;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var viewport = args.Viewport;
        var maskSize = Vector2i.ComponentMax(viewport.Size / 2, Vector2i.One);
        if (_mask == null || _mask.Size != maskSize)
        {
            _mask?.Dispose();
            _mask = _clyde.CreateRenderTarget(maskSize,
                new RenderTargetFormatParameters(RenderTargetColorFormat.R8),
                new TextureSampleParameters { Filter = true },
                "scm-heat-haze-mask");
        }

        var worldToLocal = viewport.GetWorldToLocalMatrix();
        var worldToMask = worldToLocal * Matrix3x2.CreateScale((Vector2) maskSize / (Vector2) viewport.Size);
        var world = args.WorldHandle;
        world.RenderInRenderTarget(_mask, () =>
        {
            world.SetTransform(worldToMask);
            world.UseShader(_source);
            foreach (var source in _sources)
            {
                // -- Цвет вершины движок переводит из sRGB в линейный, и слабая сила почти обнулялась бы (0.22 давало ~0.04).
                // -- Кладём уже переведённым обратно, чтобы в маску попала ровно заданная сила
                var strength = Math.Clamp(source.Strength, 0f, 1f);
                world.DrawTextureRect(Texture.White,
                    Box2.CenteredAround(source.Center, new Vector2(source.Radius * 2f)),
                    Color.ToSrgb(new Color(strength, strength, strength)));
            }
            world.UseShader(null);
            world.SetTransform(Matrix3x2.Identity);
        }, Color.Black);

        var mapping = ScreenWorldMapping.From(viewport);
        _haze.SetParameter("sceneTexture", ScreenTexture);
        _haze.SetParameter("maskTexture", _mask.Texture);
        mapping.Apply(_haze);
        _haze.SetParameter("amplitude", AmplitudeMeters * mapping.PixelsPerMeter);
        // Поворот камеры меняет только направление следующего шага, а не весь накопленный сдвиг.
        var now = _timing.RealTime.TotalSeconds;
        var step = Vector2.Normalize(mapping.AxisY) * (float) Math.Clamp(now - _lastDraw, 0.0, 0.25);
        _lastDraw = now;
        _flow = WrapFlow(_flow + step * 0.9f);
        _detailFlow = WrapFlow(_detailFlow + step * 1.7f);
        _haze.SetParameter("flow", _flow);
        _haze.SetParameter("detailFlow", _detailFlow);
        world.UseShader(_haze);
        world.DrawRect(args.WorldBounds, Color.White);
        world.UseShader(null);
    }

    private static Vector2 WrapFlow(Vector2 flow)
    {
        return new Vector2(flow.X % ScreenWorldMapping.Period, flow.Y % ScreenWorldMapping.Period);
    }

    private void Add(Vector2 center, float radius, float strength)
    {
        if (_sources.Count < MaxSources && strength > 0.02f)
            _sources.Add(new HeatSource(center, radius, strength));
    }

    private void CollectGas(MapId mapId, Box2Rotated worldBounds, Box2 bounds)
    {
        _grids.Clear();
        _maps.FindGridsIntersecting(mapId, bounds.Enlarged(2f), ref _grids);
        foreach (var grid in _grids)
        {
            if (!_entities.TryGetComponent(grid.Owner, out GasTileOverlayComponent? gas))
                continue;

            var matrix = _transforms.GetWorldMatrix(grid.Owner);
            var tileSize = grid.Comp.TileSize;
            var radius = tileSize * 1.2f;
            var local = _transforms.GetInvWorldMatrix(grid.Owner).TransformBox(worldBounds).Enlarged(radius);
            var view = bounds.Enlarged(radius);
            var chunkSpan = SharedGasTileOverlaySystem.ChunkSize * tileSize;
            foreach (var chunk in gas.Chunks.Values)
            {
                var chunkOrigin = (Vector2) chunk.Origin * tileSize;
                if (!local.Intersects(new Box2(chunkOrigin, chunkOrigin + new Vector2(chunkSpan))))
                    continue;

                var tiles = new GasChunkEnumerator(chunk);
                while (tiles.MoveNext(out var data))
                {
                    var heat = TileHeat(data);
                    if (heat <= 0f)
                        continue;

                    var center = chunkOrigin + (new Vector2(tiles.X, tiles.Y) + new Vector2(0.5f)) * tileSize;
                    if (!local.Contains(center))
                        continue;

                    var position = Vector2.Transform(center, matrix);
                    if (view.Contains(position))
                        Add(position, radius, heat);
                    if (_sources.Count >= MaxSources)
                        return;
                }
            }
        }
    }

    private static float TileHeat(in SharedGasTileOverlaySystem.GasOverlayData data)
    {
        var fire = data.FireState > 0 ? 0.7f + 0.1f * data.FireState : 0f;
        var temperature = data.ByteGasTemperature.Value;
        if (temperature > ThermalByte.TempResolution)
            return fire;

        var kelvin = temperature * ThermalByte.TempDegreeResolution;
        var hot = Math.Clamp((kelvin - HotGasMin) / (HotGasMax - HotGasMin), 0f, 1f) * 0.8f;
        return MathF.Max(fire, hot);
    }

    // SCM-start
    private void CollectHoverJets(MapId mapId, Box2 bounds)
    {
        var query = _entities.EntityQueryEnumerator<HoverVehicleComponent, TransformComponent, SpriteComponent>();
        while (_sources.Count < MaxSources && query.MoveNext(out var uid, out var hover, out var xform, out var hull))
        {
            if (hover.LiftProgress <= 0f || xform.MapID != mapId || !hull.AddToTree || hull.Color.A <= 0f)
                continue;

            var (position, rotation) = _transforms.GetWorldPositionRotation(xform);
            if (!bounds.Contains(position))
                continue;

            // VehicleVisualsSystem already sets each jet's center and visibility for the current lift and angle.
            foreach (var key in VehicleVisualsSystem.ExhaustLayers)
            {
                if (!_sprites.TryGetLayer((uid, hull), key, out var jet, false) || !jet.Visible || jet.Blank)
                    continue;

                var center = position + rotation.RotateVec(hull.Offset + jet.Offset);
                Add(center, 0.58f, hover.Lift * hull.Color.A * jet.Color.A);
            }
        }
    }
    // SCM-end

    private void CollectThrusters(MapId mapId, Box2 bounds)
    {
        foreach (var (uid, xform) in _effects.Thrusters(mapId))
        {
            if (_sources.Count >= MaxSources)
                break;

            // SCM-start
            if (!_entities.TryGetComponent(uid, out AppearanceComponent? appearance)
                || !_appearance.TryGetData<bool>(uid, ThrusterStateKey, out var on, appearance) || !on
                || !_appearance.TryGetData<bool>(uid, ThrustingKey, out var thrusting, appearance) || !thrusting)
                continue;

            if (!_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.AddToTree || sprite.Color.A <= 0f ||
                !_sprites.TryGetLayer((uid, sprite), EffectSourcesSystem.ThrusterPlumeKey, out var plume, false) ||
                !plume.Visible || plume.Blank)
                continue;

            // У крупных двигателей центр факела смещён относительно опорного тайла.
            var (position, rotation) = _transforms.GetWorldPositionRotation(xform);
            var center = position + rotation.RotateVec((sprite.Offset + plume.Offset) * sprite.Scale);
            if (bounds.Contains(center))
                Add(center, 1.3f, 0.8f * sprite.Color.A * plume.Color.A);
            // SCM-end
        }
    }

    // -- Работающий реактор чуть плавит воздух над корпусом: мягко, широким пятном, сильнее при перегреве
    private void CollectReactors(MapId mapId, Box2 bounds)
    {
        var query = _entities.EntityQueryEnumerator<NuclearReactorComponent, AppearanceComponent, TransformComponent>();
        while (_sources.Count < MaxSources && query.MoveNext(out var uid, out _, out var appearance, out var xform))
        {
            if (xform.MapID != mapId
                || !_appearance.TryGetData<ReactorStatusLights>(uid, ReactorStatusKey, out var status, appearance)) // SCM
                continue;

            var strength = status switch
            {
                ReactorStatusLights.Active => 0.35f,
                ReactorStatusLights.Overheat => 0.5f,
                ReactorStatusLights.Meltdown => 0.7f,
                _ => 0f,
            };
            if (strength <= 0f)
                continue;

            var position = _transforms.GetWorldPosition(xform);
            if (bounds.Enlarged(3.5f).Contains(position))
                Add(position, 3.5f, strength);
        }
    }

    private void CollectBurning(MapId mapId, Box2 bounds)
    {
        var query = _entities.EntityQueryEnumerator<FireVisualsComponent, AppearanceComponent, TransformComponent>();
        while (_sources.Count < MaxSources && query.MoveNext(out var uid, out _, out var appearance, out var xform))
        {
            if (xform.MapID != mapId
                || !_appearance.TryGetData<bool>(uid, OnFireKey, out var onFire, appearance) || !onFire) // SCM
                continue;

            var position = _transforms.GetWorldPosition(xform);
            if (!bounds.Contains(position))
                continue;

            _appearance.TryGetData<float>(uid, FireStacksKey, out var stacks, appearance); // SCM
            Add(position, 1f, 0.5f + 0.5f * Math.Clamp(stacks / 5f, 0f, 1f));
        }
    }

    private void CollectExplosions(MapId mapId, Box2 bounds)
    {
        var query = _entities.EntityQueryEnumerator<ExplosionVisualsComponent, AppearanceComponent>();
        while (_sources.Count < MaxSources && query.MoveNext(out var uid, out var visuals, out var appearance))
        {
            if (visuals.Epicenter.MapId != mapId
                || !_appearance.TryGetData<int>(uid, ExplosionProgressKey, out var progress, appearance)) // SCM
                continue;

            // -- По окончании взрыва сервер ставит прогресс в int.MaxValue: без ограничения пятно накрывало всю карту.
            // -- Отгоревший взрыв, пока его визуал ещё гаснет, дрожит слабее
            var iterations = Math.Max(visuals.Intensity.Count, 1);
            var finished = progress >= iterations;
            var radius = Math.Min(progress, iterations) + 2.5f;
            var center = visuals.Epicenter.Position;
            if (!bounds.Enlarged(radius).Contains(center))
                continue;

            Add(center, radius, finished ? 0.5f : 1f);
        }
    }

    protected override void DisposeBehavior()
    {
        _mask?.Dispose();
        _mask = null;
        _source.Dispose();
        _haze.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct HeatSource(Vector2 Center, float Radius, float Strength);
}
