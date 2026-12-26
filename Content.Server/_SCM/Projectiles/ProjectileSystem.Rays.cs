using System.Numerics;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._SCM.Performance;
using Content.Shared.Projectiles;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Threading;

namespace Content.Server.Projectiles;

/// <summary>
/// Looks for what fast projectiles will run into this tick. The engine's ray has no end while it walks the collision trees,
/// so every projectile pays for everything on its line across the whole map. Here only the stretch covered this tick is searched.
/// The search changes nothing in the world, which lets it run on several threads. Hits are handled afterwards, one by one.
/// </summary>
public sealed partial class ProjectileSystem
{
    [Dependency] private IParallelManager _parallelManager = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private EntityQuery<BroadphaseComponent> _broadphaseQuery;
    [Dependency] private EntityQuery<ShipShieldComponent> _shieldQuery;

    private readonly List<FlightRay> _rays = new();
    private int _rayCount;
    private bool _shortRays;
    private bool _parallelRays;

    /// <summary>One projectile's search, reused between ticks.</summary>
    private sealed class FlightRay
    {
        public EntityUid Uid;
        public ProjectileComponent Projectile = default!;
        public PhysicsComponent Body = default!;
        public TransformComponent Xform = default!;
        public Fixture Fixture = default!;
        public EntityUid MapUid;
        public MapCoordinates Start;
        public Vector2 Velocity;
        public Vector2 ParentVelocity;
        public Vector2 Direction;
        public float Length;

        /// <summary>How far the projectile's body reaches from the ray.</summary>
        public float Reach;

        /// <summary>
        /// Something it can touch is within reach of its path, even if the ray itself misses. The solver checks the whole body
        /// at every substep, so such a tick is left to it: otherwise the shot would slip past things it used to catch with its side.
        /// </summary>
        public bool Near;

        public readonly List<(EntityUid Entity, float Distance)> Hits = new();
    }

    private void InitializeRays()
    {
        Subs.CVar(_config, PerformanceCVars.ProjectileShortRays, value => _shortRays = value, true);
        Subs.CVar(_config, PerformanceCVars.ProjectileParallelRays, value => _parallelRays = value, true);
    }

    private FlightRay NextRay()
    {
        if (_rayCount == _rays.Count)
            _rays.Add(new FlightRay());

        var ray = _rays[_rayCount++];
        ray.Hits.Clear();
        ray.Near = false;
        return ray;
    }

    /// <summary>What the given stretches would hit for this projectile, nearest first. For tests, call it between ticks.</summary>
    public List<(EntityUid Entity, float Distance)>[] FindHits(EntityUid uid, List<(MapCoordinates Start, Vector2 Direction, float Length)> stretches)
    {
        _rayCount = 0;
        foreach (var (start, direction, length) in stretches)
        {
            var ray = NextRay();
            ray.Uid = uid;
            ray.Fixture = _fixQuery.GetComponent(uid).Fixtures[ProjectileFixture];
            ray.MapUid = _mapSystem.GetMap(start.MapId);
            ray.Start = start;
            ray.Direction = direction;
            ray.Length = length;
            ray.Reach = GetReach(ray.Fixture);
        }

        CastRays();
        var hits = new List<(EntityUid, float)>[_rayCount];
        for (var i = 0; i < _rayCount; i++)
            hits[i] = new(_rays[i].Hits);

        return hits;
    }

    /// <summary>Distance from the projectile's origin to the farthest point of its body, with a little to spare.</summary>
    private static float GetReach(Fixture fixture)
    {
        var body = fixture.Shape.ComputeAABB(Robust.Shared.Physics.Transform.Empty, 0);
        return Vector2.Max(Vector2.Abs(body.BottomLeft), Vector2.Abs(body.TopRight)).Length() + 0.05f;
    }

    private void CastRays()
    {
        if (!_shortRays)
        {
            for (var i = 0; i < _rayCount; i++)
            {
                var ray = _rays[i];
                foreach (var hit in _physics.IntersectRay(ray.Start.MapId,
                             new CollisionRay(ray.Start.Position, ray.Direction, ray.Fixture.CollisionMask),
                             ray.Length,
                             ray.Uid,
                             false))
                    ray.Hits.Add((hit.HitEntity, hit.Distance));

                ray.Near = true; // The engine's ray has no width, so it cannot tell.
            }

            return;
        }

        if (_parallelRays)
        {
            _parallelManager.ProcessNow(new RayJob(this), _rayCount);
            return;
        }

        for (var i = 0; i < _rayCount; i++)
            CastRay(_rays[i]);
    }

    /// <summary>Runs on worker threads: must not raise events or change anything but the ray itself.</summary>
    private void CastRay(FlightRay ray)
    {
        if (_broadphaseQuery.TryComp(ray.MapUid, out var broadphase))
            SearchTrees(ray, ray.MapUid, broadphase);

        var end = ray.Start.Position + ray.Direction * ray.Length;
        var box = new Box2(Vector2.Min(ray.Start.Position, end), Vector2.Max(ray.Start.Position, end)).Enlarged(ray.Reach);
        var state = (System: this, Ray: ray);
        _mapSystem.FindGridsIntersecting(ray.MapUid, box, ref state,
            static (EntityUid uid, MapGridComponent _, ref (ProjectileSystem System, FlightRay Ray) state) =>
            {
                if (state.System._broadphaseQuery.TryComp(uid, out var broadphase))
                    state.System.SearchTrees(state.Ray, uid, broadphase);

                return true;
            },
            approx: true,
            includeMap: false);

        // Nearest first: hit events are raised in this order.
        ray.Hits.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
    }

    private void SearchTrees(FlightRay ray, EntityUid tree, BroadphaseComponent broadphase)
    {
        var (_, rotation, invMatrix) = _transformSystem.GetWorldPositionRotationInvMatrix(tree);
        var start = Vector2.Transform(ray.Start.Position, invMatrix);
        var direction = (-rotation).RotateVec(ray.Direction);
        var end = start + direction * ray.Length;
        var box = new Box2(Vector2.Min(start, end), Vector2.Max(start, end)).Enlarged(ray.Reach + 0.01f);
        var state = (System: this, Ray: ray, Local: new Ray(start, direction));

        broadphase.StaticTree.QueryAabb(ref state, RayCallback, box, true);
        broadphase.DynamicTree.QueryAabb(ref state, RayCallback, box, true);
    }

    private static bool RayCallback(ref (ProjectileSystem System, FlightRay Ray, Ray Local) state, in FixtureProxy proxy)
    {
        var ray = state.Ray;
        if ((proxy.Fixture.CollisionLayer & ray.Fixture.CollisionMask) == 0
            || proxy.Entity == ray.Uid)
            return true;

        if (!proxy.Fixture.Hard)
        {
            // The outer edge of a ship's shield stops shots without being hard.
            if (!ray.Near && state.System._shieldQuery.HasComp(proxy.Entity))
                ray.Near = true;

            return true;
        }

        if (state.Local.Intersects(proxy.AABB, out var distance, out _) && distance <= ray.Length)
        {
            ray.Hits.Add((proxy.Entity, distance));
            ray.Near = true;
        }
        else if (!ray.Near && state.Local.Intersects(proxy.AABB.Enlarged(ray.Reach), out distance, out _) && distance <= ray.Length)
        {
            ray.Near = true;
        }

        return true;
    }

    private readonly record struct RayJob(ProjectileSystem System) : IParallelRobustJob
    {
        public int BatchSize => 32;

        public void Execute(int index) => System.CastRay(System._rays[index]);
    }
}
