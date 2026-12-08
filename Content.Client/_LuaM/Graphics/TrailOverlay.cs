using System.Numerics;
using Content.Shared.Projectiles;
using Content.Shared.Throwing;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// -- Затухающий след за пулями, болтами и брошенными предметами
public sealed partial class TrailOverlay : Overlay
{
    private const int MaxPoints = 8;
    private const int MaxTrails = 256;
    private const float Lifetime = 0.09f;
    private const float SampleInterval = 1f / 90f;
    private const float MaxJump = 3f;
    private const float ProjectileWidth = 0.035f;
    private const float ThrownWidth = 0.05f;
    private static readonly Color ProjectileColor = new(1f, 0.85f, 0.6f, 0.8f);
    private static readonly Color ThrownColor = new(1f, 1f, 1f, 0.3f);
    private static readonly ProtoId<ShaderPrototype> Shader = "LuaMTrail";

    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly ShaderInstance _shader;
    private readonly Dictionary<EntityUid, Trail> _trails = new();
    private readonly Stack<Trail> _pool = new();
    private readonly List<EntityUid> _expired = new();
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[MaxPoints * 2];
    private float _now;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public TrailOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _shader = _prototypes.Index(Shader).InstanceUnique();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye == null || args.Viewport.Eye != _eye.CurrentEye)
            return false;

        var now = (float) _timing.RealTime.TotalSeconds;
        if (now != _now)
        {
            _now = now;
            Sample();
        }

        foreach (var trail in _trails.Values)
        {
            if (trail.Map == args.MapId && trail.Count >= 2)
                return true;
        }

        return false;
    }

    private void Sample()
    {
        foreach (var trail in _trails.Values)
            trail.Seen = false;

        var projectiles = _entities.EntityQueryEnumerator<ProjectileComponent, TransformComponent>();
        while (projectiles.MoveNext(out var uid, out var projectile, out var xform))
        {
            if (projectile.ProjectileSpent)
                continue;

            Record(uid, xform, ProjectileWidth, LightColor(uid) ?? ProjectileColor);
        }

        var thrown = _entities.EntityQueryEnumerator<ThrownItemComponent, TransformComponent>();
        while (thrown.MoveNext(out var uid, out _, out var xform))
        {
            Record(uid, xform, ThrownWidth, ThrownColor);
        }

        _expired.Clear();
        foreach (var (uid, trail) in _trails)
        {
            trail.DropOlderThan(_now - Lifetime);
            if (!trail.Seen && trail.Count == 0)
                _expired.Add(uid);
        }

        foreach (var uid in _expired)
        {
            _pool.Push(_trails[uid]);
            _trails.Remove(uid);
        }
    }

    private Color? LightColor(EntityUid uid)
    {
        if (!_entities.TryGetComponent(uid, out PointLightComponent? light) || !light.Enabled)
            return null;

        Color color = light.Color;
        return color.WithAlpha(0.85f);
    }

    private void Record(EntityUid uid, TransformComponent xform, float width, Color color)
    {
        if (xform.MapID == MapId.Nullspace)
            return;

        if (!_trails.TryGetValue(uid, out var trail))
        {
            if (_trails.Count >= MaxTrails)
                return;

            trail = _pool.Count > 0 ? _pool.Pop() : new Trail();
            trail.Reset(xform.MapID);
            _trails[uid] = trail;
        }

        trail.Seen = true;
        trail.Width = width;
        trail.Color = color;
        var position = _transforms.GetWorldPosition(xform);
        if (trail.Map != xform.MapID || trail.Count > 0 && Vector2.Distance(trail.Last, position) > MaxJump)
            trail.Reset(xform.MapID);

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

    protected override void Draw(in OverlayDrawArgs args)
    {
        var world = args.WorldHandle;
        var bounds = args.WorldAABB.Enlarged(MaxJump);
        world.UseShader(_shader);
        foreach (var trail in _trails.Values)
        {
            if (trail.Map != args.MapId || trail.Count < 2 || !bounds.Contains(trail.Last))
                continue;

            var count = BuildStrip(trail);
            world.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, Texture.White, _vertices.AsSpan(0, count));
        }
        world.UseShader(null);
    }

    // -- Лента сужается и гаснет к хвосту; самая свежая точка — голова у снаряда
    private int BuildStrip(Trail trail)
    {
        var count = 0;
        for (var i = 0; i < trail.Count; i++)
        {
            var point = trail.Points[i];
            var direction = i + 1 < trail.Count ? trail.Points[i + 1] - point : point - trail.Points[i - 1];
            if (direction.LengthSquared() < 0.000001f)
                direction = Vector2.UnitX;
            var normal = Vector2.Normalize(new Vector2(-direction.Y, direction.X));
            var life = Math.Clamp(1f - (_now - trail.Times[i]) / Lifetime, 0f, 1f);
            var half = normal * trail.Width * life;
            var color = Color.FromSrgb(trail.Color.WithAlpha(trail.Color.A * life));
            _vertices[count++] = new DrawVertexUV2DColor(point + half, Vector2.Zero, color);
            _vertices[count++] = new DrawVertexUV2DColor(point - half, Vector2.Zero, color);
        }

        return count;
    }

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
        public float Width;
        public Color Color;
        public bool Seen;
        public float CommitTime;

        public Vector2 Last => Points[Count - 1];

        public void Reset(MapId map)
        {
            Count = 0;
            Map = map;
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

            // -- Голову оставляем, пока снаряд жив: иначе у медленно летящего предмета след мигает
            if (Seen && drop == Count)
                drop--;

            Array.Copy(Points, drop, Points, 0, Count - drop);
            Array.Copy(Times, drop, Times, 0, Count - drop);
            Count -= drop;
        }
    }
}
