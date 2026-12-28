using System.Numerics;
using Content.Shared.Projectiles;
using Content.Shared.Throwing;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Graphics;

// -- Затухающий след за пулями, болтами и брошенными предметами.
// -- Точки хранятся в системе грида под камерой: с летящего шаттла след идёт вдоль видимого пути пули, а не мирового
public sealed partial class TrailOverlay : Overlay
{
    private const int MaxPoints = 8;
    private const int MaxTrails = 256;
    private const int BatchSize = 64; // SCM
    private const float Lifetime = 0.09f;
    private const float SampleInterval = 1f / 90f;
    private const float MaxJump = 3f;
    private const float ProjectileWidth = 0.035f;
    private const float ThrownWidth = 0.05f;
    private static readonly Color ProjectileColor = new(1f, 0.85f, 0.6f, 0.8f);
    private static readonly Color ThrownColor = new(1f, 1f, 1f, 0.3f);
    private static readonly ProtoId<ShaderPrototype> Shader = "SCMTrail";

    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly Vehicles.VehicleVisualsSystem _vehicles; // SCM
    private readonly SharedTransformSystem _transforms;
    private readonly SharedMapSystem _maps;
    private readonly ShaderInstance _shader;
    private readonly Dictionary<EntityUid, Trail> _trails = new();
    private readonly Stack<Trail> _pool = new();
    private readonly List<EntityUid> _expired = new();
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[BatchSize * (MaxPoints * 2 + 2) - 2]; // SCM
    private float _now;
    private EntityUid _frame;
    private MapId _frameMap;

    // -- Среди сущностей, сразу под предметами: след тянется из-под пули или брошенной вещи,
    // -- но остаётся поверх пола, мостков, решёток и луж
    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public TrailOverlay()
    {
        IoCManager.InjectDependencies(this);
        _vehicles = _entities.System<Vehicles.VehicleVisualsSystem>(); // SCM
        _transforms = _entities.System<SharedTransformSystem>();
        _maps = _entities.System<SharedMapSystem>();
        _shader = _prototypes.Index(Shader).InstanceUnique();
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.Items;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye == null || args.Viewport.Eye != _eye.CurrentEye)
            return false;

        var now = (float) _timing.RealTime.TotalSeconds;
        if (now != _now || args.MapId != _frameMap)
        {
            _now = now;
            UpdateFrame(args.Viewport.Eye.Position);
            Sample();
        }

        foreach (var trail in _trails.Values)
        {
            if (trail.Map == args.MapId && trail.Count >= 2)
                return true;
        }

        return false;
    }

    private void UpdateFrame(MapCoordinates eye)
    {
        _frameMap = eye.MapId;
        _frame = _maps.TryFindGridAt(eye, out var grid, out _) ? grid : _maps.GetMapOrInvalid(eye.MapId);
    }

    private void Sample()
    {
        // Освобождаем места до записи новых следов, в том числе при смене карты.
        _expired.Clear();
        foreach (var (uid, trail) in _trails)
        {
            trail.DropOlderThan(_now - Lifetime);
            if (trail.Map != _frameMap || trail.Count == 0)
                _expired.Add(uid);
        }

        foreach (var uid in _expired)
        {
            _pool.Push(_trails[uid]);
            _trails.Remove(uid);
        }

        var projectiles = _entities.EntityQueryEnumerator<ProjectileComponent, TransformComponent>();
        while (projectiles.MoveNext(out var uid, out var projectile, out var xform))
        {
            if (projectile.ProjectileSpent || xform.MapID != _frameMap)
                continue;

            // SCM-start
            var shift = _vehicles.GetTracerShift(uid, out var muzzle);
            Record(uid, xform, ProjectileWidth, LightColor(uid) ?? ProjectileColor, shift, muzzle);
            // SCM-end
        }

        var thrown = _entities.EntityQueryEnumerator<ThrownItemComponent, TransformComponent>();
        while (thrown.MoveNext(out var uid, out _, out var xform))
        {
            Record(uid, xform, ThrownWidth, ThrownColor);
        }
    }

    private Color? LightColor(EntityUid uid)
    {
        if (!_entities.TryGetComponent(uid, out PointLightComponent? light) || !light.Enabled)
            return null;

        Color color = light.Color;
        return color.WithAlpha(0.85f);
    }

    private void Record(EntityUid uid, TransformComponent xform, float width, Color color,
        Vector2 shift = default, Vector2? muzzle = null) // SCM
    {
        if (xform.MapID != _frameMap || xform.MapID == MapId.Nullspace || xform.MapUid == null)
            return;

        if (!_trails.TryGetValue(uid, out var trail))
        {
            if (_trails.Count >= MaxTrails)
                return;

            trail = _pool.Count > 0 ? _pool.Pop() : new Trail();
            trail.Reset(xform.MapID, FrameFor(xform));
            _trails[uid] = trail;
        }

        trail.Width = width;
        trail.Color = color;
        var frame = FrameFor(xform);
        if (trail.Map != xform.MapID)
            trail.Reset(xform.MapID, frame);
        else if (trail.Frame != frame)
            Reframe(trail, frame);

        // SCM-start
        // История хранит траекторию без поправок прошлых кадров. При отрисовке смещаем ленту целиком.
        trail.Shift = shift;
        var inverse = _transforms.GetInvWorldMatrix(frame);
        var position = Vector2.Transform(_transforms.GetWorldPosition(xform), inverse);
        if (trail.Count == 0 && muzzle is { } origin)
        {
            trail.Push(Vector2.Transform(origin - shift, inverse), _now);
            trail.Push(position, _now);
            trail.CommitTime = _now;
            return;
        }
        // SCM-end
        if (trail.Count > 0 && Vector2.Distance(trail.Last, position) > MaxJump)
            trail.Reset(xform.MapID, frame);

        // -- Голова каждый кадр подтягивается к снаряду, новая точка фиксируется не чаще SampleInterval
        if (trail.Count == 0 || _now - trail.CommitTime >= SampleInterval)
        {
            trail.Push(position, _now);
            trail.CommitTime = _now;
            return;
        }

        trail.Points[trail.Count - 1] = position;
        trail.Times[trail.Count - 1] = _now;
    }

    private EntityUid FrameFor(TransformComponent xform)
    {
        return xform.MapID == _frameMap && _entities.EntityExists(_frame) ? _frame : xform.MapUid ?? EntityUid.Invalid;
    }

    // -- Камера перешла на другой грид: переносим уже записанные точки в его систему, иначе след прыгнет
    private void Reframe(Trail trail, EntityUid frame)
    {
        if (!_entities.EntityExists(trail.Frame))
        {
            trail.Reset(trail.Map, frame);
            return;
        }

        var toNew = _transforms.GetWorldMatrix(trail.Frame) * _transforms.GetInvWorldMatrix(frame);
        for (var i = 0; i < trail.Count; i++)
            trail.Points[i] = Vector2.Transform(trail.Points[i], toNew);
        trail.Frame = frame;
    }

    // SCM-start
    protected override void Draw(in OverlayDrawArgs args)
    {
        var world = args.WorldHandle;
        var bounds = args.WorldAABB.Enlarged(MaxJump);
        var transform = Matrix3x2.Identity;
        var strips = 0;
        var count = 0;
        world.UseShader(_shader);
        foreach (var trail in _trails.Values)
        {
            if (trail.Map != args.MapId || trail.Count < 2 || !_entities.EntityExists(trail.Frame))
                continue;

            var toWorld = _transforms.GetWorldMatrix(trail.Frame);
            toWorld.Translation += trail.Shift;
            if (!bounds.Contains(Vector2.Transform(trail.Last, toWorld)))
                continue;

            if (strips > 0 && (strips == BatchSize || transform != toWorld))
            {
                Flush(world, transform, count);
                strips = 0;
                count = 0;
            }

            transform = toWorld;
            count = AppendStrip(trail, count);
            strips++;
        }
        if (count > 0)
            Flush(world, transform, count);

        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    private void Flush(DrawingHandleWorld world, Matrix3x2 transform, int count)
    {
        world.SetTransform(transform);
        world.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, Texture.White, _vertices.AsSpan(0, count));
    }

    // -- Лента сужается и гаснет к хвосту; самая свежая точка — голова у снаряда
    private int AppendStrip(Trail trail, int offset)
    {
        var count = offset == 0 ? 0 : offset + 2;
        var tint = Color.FromSrgb(trail.Color);
        for (var i = 0; i < trail.Count; i++)
        {
            var point = trail.Points[i];
            var direction = i + 1 < trail.Count ? trail.Points[i + 1] - point : point - trail.Points[i - 1];
            if (direction.LengthSquared() < 0.000001f)
                direction = Vector2.UnitX;
            var normal = Vector2.Normalize(new Vector2(-direction.Y, direction.X));
            var life = Math.Clamp(1f - (_now - trail.Times[i]) / Lifetime, 0f, 1f);
            var half = normal * trail.Width * life;
            var color = tint.WithAlpha(tint.A * life);
            _vertices[count++] = new DrawVertexUV2DColor(point + half, Vector2.Zero, color);
            _vertices[count++] = new DrawVertexUV2DColor(point - half, Vector2.Zero, color);
        }

        // Повторяем крайние вершины, чтобы на стыке лент остались только вырожденные треугольники.
        if (offset > 0)
        {
            _vertices[offset] = _vertices[offset - 1];
            _vertices[offset + 1] = _vertices[offset + 2];
        }

        return count;
    }
    // SCM-end

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        base.DisposeBehavior();
    }

    private sealed class Trail
    {
        public readonly Vector2[] Points = new Vector2[MaxPoints];
        public readonly float[] Times = new float[MaxPoints];
        public int Count;
        public MapId Map;
        public EntityUid Frame;
        public float Width;
        public Color Color;
        public float CommitTime;
        public Vector2 Shift; // SCM

        public Vector2 Last => Points[Count - 1];

        public void Reset(MapId map, EntityUid frame)
        {
            Count = 0;
            Map = map;
            Frame = frame;
        }

        public void Push(Vector2 point, float time)
        {
            if (Count == MaxPoints)
            {
                Array.Copy(Points, 1, Points, 0, MaxPoints - 1);
                Array.Copy(Times, 1, Times, 0, MaxPoints - 1);
                Count--;
            }

            Points[Count] = point;
            Times[Count] = time;
            Count++;
        }

        public void DropOlderThan(float time)
        {
            var drop = 0;
            while (drop < Count && Times[drop] < time)
                drop++;

            if (drop == 0)
                return;

            Array.Copy(Points, drop, Points, 0, Count - drop);
            Array.Copy(Times, drop, Times, 0, Count - drop);
            Count -= drop;
        }
    }
}
