using System.Numerics;
using Content.Server.NPC.Pathfinding;
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Vehicles;

public sealed partial class VehicleNavigationSystem : EntitySystem
{
    [Dependency] private GridVehicleMoverSystem _mover = default!;
    [Dependency] private PathfindingSystem _paths = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const float LookAhead = 8f;
    private const float ControlInterval = 0.2f;
    private readonly Dictionary<EntityUid, Route> _routes = new();
    private readonly Dictionary<Vector2i, float> _costs = new();

    private sealed class Route
    {
        public EntityUid Grid;
        public Vector2 Destination;
        public List<Vector2i>? Path;
        public int Index;
        public TimeSpan NextSearch;
        public Vector2 LastPosition;
        public TimeSpan StuckAt;
        public TimeSpan BackOutUntil;
        public float BackOutThrottle;
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GridVehicleMoverComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnShutdown(Entity<GridVehicleMoverComponent> ent, ref ComponentShutdown args) => Stop(ent);

    public void Stop(EntityUid uid) => _routes.Remove(uid);

    /// <summary>Точка в координатах грида, курс носа в мировых координатах.</summary>
    public (float Throttle, Angle? Heading) Drive(EntityUid uid, Vector2 destination, float stopRange)
    {
        var xf = Transform(uid);
        var position = xf.LocalPosition;
        var remaining = Vector2.Distance(position, destination) - stopRange;
        if (remaining <= 0f || xf.GridUid is not { } grid || xf.ParentUid != grid ||
            !TryComp<MapGridComponent>(grid, out var map) ||
            !TryComp<GridVehicleMoverComponent>(uid, out var mover) || mover.Floating)
        {
            Stop(uid);
            return default;
        }

        var now = _timing.CurTime;
        if (!_routes.TryGetValue(uid, out var route) || route.Grid != grid)
        {
            route = new Route { Grid = grid, LastPosition = position, StuckAt = now + TimeSpan.FromSeconds(3) };
            _routes[uid] = route;
        }

        var gridAngle = _transform.GetWorldRotation(grid);
        if (Vector2.DistanceSquared(route.LastPosition, position) > 0.25f)
        {
            route.LastPosition = position;
            route.StuckAt = now + TimeSpan.FromSeconds(3);
        }

        // Если упёрлись в угол или в новую преграду, освободить место для поворота.
        if (now >= route.StuckAt)
        {
            route.Path = null;
            route.StuckAt = now + TimeSpan.FromSeconds(3);
            var forward = xf.LocalRotation.ToWorldVec();
            if (Clear(uid, map, xf, -forward, xf.LocalRotation, 2f))
                route.BackOutThrottle = -1f;
            else if (Clear(uid, map, xf, forward, xf.LocalRotation, 2f))
                route.BackOutThrottle = 1f;
            else
                route.BackOutThrottle = 0f;
            route.BackOutUntil = now + TimeSpan.FromSeconds(1);
        }

        if (now < route.BackOutUntil)
            return (route.BackOutThrottle, gridAngle + xf.LocalRotation);

        if (Vector2.DistanceSquared(route.Destination, destination) > 9f)
            route.Path = null;

        if ((route.Path == null || remaining <= LookAhead) &&
            TryCourse(uid, map, xf, destination, remaining, out var heading, out var throttle))
        {
            route.Path = null;
            return Steer(mover, xf.LocalRotation, gridAngle, heading, throttle, remaining);
        }

        if (route.Path == null && now >= route.NextSearch)
        {
            route.Destination = destination;
            route.NextSearch = now + TimeSpan.FromSeconds(1.5);
            route.Path = FindRoute(uid, (grid, map), position, destination, stopRange);
            route.Index = 0;
        }

        if (route.Path is not { } path)
            return default;

        // Пропускаем промежуточные клетки только после проверки всего среза корпусом.
        var furthest = route.Index;
        if (route.Index == 0 ||
            Vector2.DistanceSquared(position, _map.TileCenterToVector(grid, map, path[route.Index])) < 0.36f)
        {
            route.Index++;
            furthest = Math.Min(route.Index + 5, path.Count - 1);
        }
        for (var i = furthest; i >= route.Index; i--)
        {
            var point = _map.TileCenterToVector(grid, map, path[i]);
            var distance = Vector2.Distance(position, point);
            if (distance > LookAhead || distance < 0.6f ||
                !TryCourse(uid, map, xf, point, distance, out heading, out throttle))
                continue;

            route.Index = i;
            return Steer(mover, xf.LocalRotation, gridAngle, heading, throttle, distance);
        }

        route.Path = null;
        return default;
    }

    private List<Vector2i>? FindRoute(EntityUid uid, Entity<MapGridComponent> grid, Vector2 start,
        Vector2 destination, float stopRange)
    {
        _costs.Clear();
        float Cost(Vector2i cell)
        {
            if (_costs.TryGetValue(cell, out var cost))
                return cost;

            var open = _map.TryGetTile(grid.Comp, cell, out var tile) && !tile.IsEmpty &&
                       _mover.CanOccupy(uid, _map.TileCenterToVector(grid, cell), null);
            return _costs[cell] = open ? 1f : 0f;
        }

        // Цель может быть другой машиной. Ищем доступную точку на подходе к ней.
        var direction = Vector2.Normalize(start - destination);
        var size = grid.Comp.TileSize;
        for (var offset = stopRange; offset >= 0f; offset -= size)
        {
            var goal = ((destination + direction * offset) / size).Floored();
            if (Cost(goal) == 0f)
                continue;

            return _paths.GetPath(new PathfindingSystem.SimplePathArgs
            {
                Start = (start / size).Floored(),
                End = goal,
                TileCost = Cost,
                Limit = 256,
            }).Path;
        }

        return null;
    }

    private bool TryCourse(EntityUid uid, MapGridComponent map, TransformComponent xf, Vector2 destination,
        float distance, out Angle heading, out float throttle)
    {
        var direction = Vector2.Normalize(destination - xf.LocalPosition);
        heading = direction.ToWorldAngle();
        var reverse = Math.Abs(Angle.ShortestDistance(xf.LocalRotation, heading).Degrees) > 100;
        if (reverse)
            heading = heading.Opposite();
        throttle = reverse ? -1f : 1f;
        return Clear(uid, map, xf, direction, heading, MathF.Min(distance, LookAhead));
    }

    private bool Clear(EntityUid uid, MapGridComponent map, TransformComponent xf, Vector2 direction,
        Angle heading, float distance)
    {
        var turn = Math.Abs(Angle.ShortestDistance(xf.LocalRotation, heading).Degrees);
        var steps = (int) Math.Ceiling(turn / 12d);
        for (var i = 1; i <= steps; i++)
        {
            if (!_mover.CanOccupy(uid, xf.LocalPosition, Angle.Lerp(xf.LocalRotation, heading, i / (float) steps)))
                return false;
        }

        steps = Math.Max(1, (int) MathF.Ceiling(distance / 0.65f));
        for (var i = 1; i <= steps; i++)
        {
            var point = xf.LocalPosition + direction * (distance * i / steps);
            if (!_map.TryGetTile(map, (point / map.TileSize).Floored(), out var tile) || tile.IsEmpty ||
                !_mover.CanOccupy(uid, point, heading))
                return false;
        }

        return true;
    }

    private static (float Throttle, Angle? Heading) Steer(GridVehicleMoverComponent mover, Angle current,
        Angle grid, Angle heading, float throttle, float remaining)
    {
        var speed = MathF.Abs(mover.CurrentSpeed);
        var brake = speed * ControlInterval + speed * speed / (2f * MathF.Max(0.1f, mover.Deceleration));
        if (remaining <= brake || Math.Abs(Angle.ShortestDistance(current, heading).Degrees) > 9)
            throttle = 0f;

        return (throttle, grid + heading);
    }
}
