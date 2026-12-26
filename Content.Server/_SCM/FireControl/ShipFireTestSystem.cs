using System.Numerics;
using Content.Server._Mono.FireControl;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Power.Components;
using Content.Shared.Projectiles;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._SCM.FireControl;

/// <summary>
/// Load test: makes every ship gun on one map fire without a gunner, a gunnery server, power or ammo limits.
/// Started and stopped only by <see cref="ShipFireTestCommand"/>.
/// </summary>
public sealed partial class ShipFireTestSystem : EntitySystem
{
    [Dependency] private BatterySystem _battery = default!;
    [Dependency] private FireControlSystem _fireControl = default!;
    [Dependency] private GunSystem _gun = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const float SpaceAimDistance = 400f;
    private static readonly TimeSpan RefreshSpacing = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReportSpacing = TimeSpan.FromSeconds(5);

    private readonly Dictionary<EntityUid, List<EntityUid>> _ships = new();
    private readonly Dictionary<EntityUid, EntityCoordinates> _targets = new();
    // Guns that needed power before the test, to give it back afterwards.
    private readonly HashSet<EntityUid> _unpowered = new();

    private MapId? _map;
    private bool _intoSpace;
    private TimeSpan _nextRefresh;
    private TimeSpan _nextReport;
    private TimeSpan _reportStart;
    private int _ticks;
    private int _shots;

    public bool Running => _map != null;

    public (int Ships, int Guns) Start(MapId map, bool intoSpace)
    {
        Stop();
        _map = map;
        _intoSpace = intoSpace;
        Refresh(map);
        _nextRefresh = _timing.CurTime + RefreshSpacing;
        ResetReport();

        var guns = 0;
        foreach (var list in _ships.Values)
            guns += list.Count;
        return (_ships.Count, guns);
    }

    public void Stop()
    {
        foreach (var uid in _unpowered)
        {
            if (TryComp<ApcPowerReceiverComponent>(uid, out var receiver))
                receiver.NeedsPower = true;
        }

        _unpowered.Clear();
        _ships.Clear();
        _targets.Clear();
        _map = null;
    }

    public override void Update(float frameTime)
    {
        if (_map is not { } map)
            return;

        _ticks++;
        if (_timing.CurTime >= _nextRefresh)
        {
            _nextRefresh = _timing.CurTime + RefreshSpacing;
            Refresh(map);
        }

        foreach (var (ship, guns) in _ships)
        {
            if (!_targets.TryGetValue(ship, out var target) || TerminatingOrDeleted(ship) || !_fireControl.CanFireWeapons(ship))
                continue;

            foreach (var gun in guns)
            {
                if (!TerminatingOrDeleted(gun) && _fireControl.AttemptFire(gun, gun, target, noServer: true))
                    _shots++;
            }
        }

        if (_timing.RealTime < _nextReport)
            return;

        Log.Info(Report());
        ResetReport();
    }

    public string Report()
    {
        var total = 0;
        var fast = 0;
        var query = AllEntityQuery<ProjectileComponent, PhysicsComponent, TransformComponent>();
        while (query.MoveNext(out _, out var projectile, out var body, out var xform))
        {
            if (projectile.ProjectileSpent || _map != null && xform.MapID != _map)
                continue;

            total++;
            if (body.LinearVelocity.LengthSquared() > 75f * 75f)
                fast++;
        }

        if (!Running)
            return $"Тест стрельбы выключен. Снарядов: {total}, быстрее 75 м/с: {fast}.";

        var guns = 0;
        foreach (var list in _ships.Values)
            guns += list.Count;

        var seconds = Math.Max(0.001, (_timing.RealTime - _reportStart).TotalSeconds);
        return $"Кораблей {_ships.Count}, орудий {guns}, команд на выстрел {_shots / seconds:0}/с, "
            + $"снарядов {total}, быстрее 75 м/с {fast}, тиков в секунду {_ticks / seconds:0.0} из {_timing.TickRate}.";
    }

    private void ResetReport()
    {
        _reportStart = _timing.RealTime;
        _nextReport = _reportStart + ReportSpacing;
        _ticks = 0;
        _shots = 0;
    }

    /// <summary>Finds the guns again, tops them up and picks targets. Ships die during the test, so it runs every second.</summary>
    private void Refresh(MapId map)
    {
        _ships.Clear();
        _targets.Clear();

        var query = EntityQueryEnumerator<FireControllableComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.MapID != map || xform.GridUid is not { } grid || !xform.Anchored)
                continue;

            _ships.GetOrNew(grid).Add(uid);
            Supply(uid);
        }

        foreach (var ship in _ships.Keys)
        {
            var from = Center(ship);
            Vector2? nearest = null;
            foreach (var other in _ships.Keys)
            {
                if (other == ship)
                    continue;

                var position = Center(other);
                if (nearest == null || (position - from).LengthSquared() < (nearest.Value - from).LengthSquared())
                    nearest = position;
            }

            var aim = nearest ?? from + new Vector2(0f, SpaceAimDistance);
            if (_intoSpace)
            {
                var away = from - aim;
                aim = from + (away.LengthSquared() > 0f ? Vector2.Normalize(away) : Vector2.UnitY) * SpaceAimDistance;
            }

            _targets[ship] = _transform.ToCoordinates(new MapCoordinates(aim, map));
        }
    }

    private Vector2 Center(EntityUid grid)
    {
        return Vector2.Transform(Comp<MapGridComponent>(grid).LocalAABB.Center, _transform.GetWorldMatrix(grid));
    }

    private void Supply(EntityUid gun)
    {
        if (TryComp<ApcPowerReceiverComponent>(gun, out var receiver) && receiver.NeedsPower)
        {
            receiver.NeedsPower = false;
            _unpowered.Add(gun);
        }

        if (TryComp<BatteryComponent>(gun, out var battery))
            _battery.SetCharge(gun, battery.MaxCharge, battery);

        _gun.SCMRefillBallistic(gun);
        if (_containers.TryGetContainer(gun, "gun_magazine", out var slot))
        {
            foreach (var magazine in slot.ContainedEntities)
                _gun.SCMRefillBallistic(magazine);
        }
    }
}
