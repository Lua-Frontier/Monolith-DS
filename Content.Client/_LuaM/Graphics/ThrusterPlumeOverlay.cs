using System.Numerics;
// LuaM-start
using Content.Client._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
// LuaM-end
using Content.Client.Shuttles;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// -- Живой факел двигателя поверх спрайта выхлопа: яркое ядро у сопла, мягкий ореол и дрожание.
// -- Размер, место и цвет берутся из слоя выхлопа самого спрайта: большие двигатели получают большой факел,
// -- синие — синий, красные — красный, без ручной настройки цвета у каждого прототипа
public sealed partial class ThrusterPlumeOverlay : Overlay
{
    private const float IgniteRate = 9f;
    private const float FadeRate = 4.5f;
    private static readonly ProtoId<ShaderPrototype> Additive = "LuaMAdditive";

    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ThrusterPlumeColors _colors = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly SpriteSystem _sprites;
    private readonly EffectSourcesSystem _effects;
    private readonly ShaderInstance _shader;
    private Dictionary<EntityUid, float> _levels = new();
    private Dictionary<EntityUid, float> _nextLevels = new();
    private float _lastDraw;
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[6 * 128]; // LuaM

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public ThrusterPlumeOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _effects = _entities.System<EffectSourcesSystem>();
        _shader = _prototypes.Index(Additive).Instance();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye;
    }

    // LuaM-start
    protected override void Draw(in OverlayDrawArgs args)
    {
        var world = args.WorldHandle;
        world.UseShader(_shader);
        var count = 0;
        DrawThrusters(args, world, ref count);
        DrawHoverJets(args, world, ref count);
        Flush(world, ref count);
        world.UseShader(null);
    }

    private void DrawThrusters(in OverlayDrawArgs args, DrawingHandleWorld world, ref int count)
    {
        var time = (float) _timing.RealTime.TotalSeconds;
        var frameTime = Math.Clamp(time - _lastDraw, 0f, 0.1f);
        _lastDraw = time;
        var view = args.WorldAABB;
        _nextLevels.Clear();

        foreach (var (uid, xform) in _effects.Thrusters(args.MapId))
        {
            if (!_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.AddToTree || sprite.Color.A <= 0f ||
                !_sprites.TryGetLayer((uid, sprite), ThrusterVisualLayers.ThrustingUnshaded, out var plume, false) ||
                plume.Blank || plume.Color.A <= 0f)
                continue;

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

            var nozzle = position + rotation.RotateVec((sprite.Offset + plume.Offset) * sprite.Scale - new Vector2(0f, length / 2f));
            AddPlume(world, ref count, plume, nozzle, rotation, width, length, uid.Id, ease * sprite.Color.A, 0.85f);
        }

        (_levels, _nextLevels) = (_nextLevels, _levels);
    }

    private void DrawHoverJets(in OverlayDrawArgs args, DrawingHandleWorld world, ref int count)
    {
        // Для танка длину задаёт подъём корпуса. Цвет читается из того же RSI, что у корабельных сопел.
        // Свечение рисуется вне спрайта корпуса и не участвует в контуре выделения.
        var tanks = _entities.EntityQueryEnumerator<HoverVehicleComponent, SpriteComponent, TransformComponent>();
        var bounds = args.WorldAABB.Enlarged(3f);
        while (tanks.MoveNext(out var uid, out var hover, out var hull, out var xform))
        {
            if (hover.LiftProgress <= 0f || xform.MapID != args.MapId || !hull.AddToTree || hull.Color.A <= 0f)
                continue;

            var (position, rotation) = _transforms.GetWorldPositionRotation(xform);
            if (!bounds.Contains(position))
                continue;

            var phase = uid.Id;
            foreach (var key in VehicleVisualsSystem.ExhaustLayers)
            {
                if (!_sprites.TryGetLayer((uid, hull), key, out var jet, false) || !jet.Visible || jet.Blank || jet.Color.A <= 0f)
                    continue;

                var angle = rotation + jet.Rotation;
                var center = position + rotation.RotateVec(hull.Offset + jet.Offset);
                var nozzle = center - angle.RotateVec(Vector2.UnitY * (jet.Scale.Y / 2f));
                AddPlume(world, ref count, jet, nozzle, angle, jet.Scale.X, jet.Scale.Y, phase++, hover.Lift * hull.Color.A, 1.78f);
            }
        }
    }

    private void AddPlume(DrawingHandleWorld world, ref int count, SpriteComponent.Layer plume, Vector2 nozzle,
        Angle rotation, float width, float length, int phase, float ease, float spread)
    {
        if (width <= 0f || length <= 0f)
            return;

        if (count == _vertices.Length)
            Flush(world, ref count);

        // Один прямоугольник на сопло. UV задаёт расстояние от среза, UV2 — фазу и радиус ореола.
        var tint = _colors.Get(plume.ActualRsi, plume.State, plume.Color);
        var color = Color.FromSrgb(tint).WithAlpha(ease * plume.Color.A);
        var parameters = new Vector2((phase & 255) * 1.7f, spread);
        var back = -0.45f * spread;
        var tip = MathF.Max(1.15f, spread);
        var forward = rotation.RotateVec(Vector2.UnitY);
        var side = new Vector2(forward.Y, -forward.X) * (width * spread);
        var bottom = nozzle + forward * (length * back);
        var top = nozzle + forward * (length * tip);

        var a = new DrawVertexUV2DColor(bottom - side, new Vector2(-spread, back), color) { UV2 = parameters };
        var b = new DrawVertexUV2DColor(bottom + side, new Vector2(spread, back), color) { UV2 = parameters };
        var c = new DrawVertexUV2DColor(top + side, new Vector2(spread, tip), color) { UV2 = parameters };
        var d = new DrawVertexUV2DColor(top - side, new Vector2(-spread, tip), color) { UV2 = parameters };
        _vertices[count++] = a;
        _vertices[count++] = b;
        _vertices[count++] = c;
        _vertices[count++] = a;
        _vertices[count++] = c;
        _vertices[count++] = d;
    }

    private void Flush(DrawingHandleWorld world, ref int count)
    {
        if (count == 0)
            return;

        world.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, _vertices.AsSpan(0, count));
        count = 0;
    }
    // LuaM-end
}
