using System.Numerics;
using Content.Server.Destructible;
using Content.Server.NPC.Systems;
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.Buckle.Components;
using Content.Shared.CCVar;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Content.Shared.Repairable;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Vehicles;

[RegisterComponent]
public sealed partial class AutonomousTankComponent : Component
{
    [DataField] public float SightRange = 20f;
    [DataField] public float PatrolRadius = 12f;
    [DataField] public float GuardRadius = 28f;

    public EntityUid? Grid;
    public Vector2 Home;
    public Vector2? Waypoint;
    public TimeSpan PatrolAt;
    public EntityUid? Target;
    public Vector2 LastSeen;
    public TimeSpan SearchUntil;
    public TimeSpan FireAfter;
    public TimeSpan ThinkAt;
    public TimeSpan CheckPlayersAt;
}

public sealed partial class AutonomousTankSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private RayCastSystem _rays = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private NPCSystem _npc = default!;
    [Dependency] private NPCCombatSystem _combat = default!;
    [Dependency] private GridVehicleMoverSystem _mover = default!;
    [Dependency] private VehicleNavigationSystem _navigation = default!;
    [Dependency] private VehicleEngineSystem _engine = default!;
    [Dependency] private VehicleShellSystem _shells = default!;
    [Dependency] private VehicleTurretSystem _turrets = default!;
    [Dependency] private SharedGunSystem _guns = default!;

    private const CollisionGroup ShellMask = CollisionGroup.Impassable | CollisionGroup.BulletImpassable;
    private const float MinRange = 6f;
    private const float BlastClearance = 4f;
    private const float CoverRange = 3f;
    private static readonly TimeSpan ThinkInterval = TimeSpan.FromSeconds(0.2);

    private readonly record struct FireTarget(EntityUid Entity, EntityUid Body, MapCoordinates Position, bool IsCover);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<AutonomousTankComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<AutonomousTankComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnMapInit(Entity<AutonomousTankComponent> ent, ref MapInitEvent args)
    {
        // VehicleSeats нужен контроллеру движения, но пристёгивать людей к корпусу нельзя.
        RemComp<StrapComponent>(ent.Owner);
        RemComp<RepairableComponent>(ent.Owner);
    }

    private void OnShutdown(Entity<AutonomousTankComponent> ent, ref ComponentShutdown args)
    {
        if (TerminatingOrDeleted(ent) || !TryComp<VehicleTurretComponent>(ent, out var turret))
            return;

        Park((ent.Owner, turret));
        RemCompDeferred<VehicleAutopilotComponent>(ent);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<AutonomousTankComponent, VehicleTurretComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var ai, out var turret, out var xf))
        {
            if (now < ai.ThinkAt)
            {
                // Между решениями башня продолжает сопровождение. Разрешение на выстрел даём только после проверки видимости.
                if (ai.Target is { } enemy && turret.Mode == VehicleTurretMode.Autonomous &&
                    turret.ActiveGun is { } weapon && TryComp<GunComponent>(weapon, out var gun) && !TerminatingOrDeleted(enemy))
                {
                    var hull = TargetBody(enemy);
                    if (TryComp(hull, out TransformComponent? target) && xf.MapID == target.MapID)
                        Track((uid, turret), (weapon, gun), enemy, _transform.GetMapCoordinates(hull, target), out _);
                }

                continue;
            }

            ai.ThinkAt = now + ThinkInterval;
            Think((uid, turret), ai, xf, now);
        }
    }

    private void Think(Entity<VehicleTurretComponent> tank, AutonomousTankComponent ai, TransformComponent xf, TimeSpan now)
    {
        if (!_npc.Enabled || xf.GridUid is not { } grid || _mover.IsFloating(tank, xf) ||
            Comp<VehicleIntegrityComponent>(tank).Wrecked || !PlayerNearby(tank, ai, now) ||
            !_turrets.TryGetSelectedWeapon(tank, tank.Comp, out var weapon, out var gun) ||
            !TryComp<VehicleShellMagazineComponent>(weapon, out var mag) ||
            mag.Shells.Count != 1 || mag.Shells[0].Proto.Id != "SCMCartridgeTankHE" ||
            mag.Counts.Count != 1)
        {
            ai.Target = null;
            ai.SearchUntil = default;
            ai.ThinkAt = now + TimeSpan.FromSeconds(1);
            Park(tank);
            return;
        }

        if (ai.Grid != grid)
        {
            ai.Grid = grid;
            ai.Home = xf.LocalPosition;
            ai.Waypoint = null;
            ai.Target = null;
            ai.SearchUntil = default;
            _navigation.Stop(tank);
        }

        var origin = _transform.GetMapCoordinates(tank.Owner);
        var pilot = EnsureComp<VehicleAutopilotComponent>(tank);
        var engine = Comp<VehicleEngineComponent>(tank);
        if (!engine.EngineOn)
            _engine.TryStart(tank);

        if (!_engine.CanDrive(engine))
        {
            Halt(tank, pilot);
            _turrets.SetMode(tank, VehicleTurretMode.Locked);
            return;
        }

        // Автоподача принадлежит корпусу. Снятая пушка сохраняет только заряженный снаряд.
        if (mag.Counts[0] == 0)
            _shells.AddShells((weapon.Value, mag), 0, 1);

        if (FindTarget(tank, ai, origin, grid) is { } target)
        {
            if (ai.Target != target.Entity)
                ai.FireAfter = now + TimeSpan.FromSeconds(1);

            ai.Target = target.Entity;
            ai.LastSeen = _transform.ToCoordinates(grid, target.Position).Position;
            ai.SearchUntil = now + TimeSpan.FromSeconds(8);
            ai.Waypoint = null;
            Engage(tank, ai, pilot, (weapon.Value, gun), target, origin, now);
            return;
        }

        ai.Target = null;
        if (now < ai.SearchUntil && Vector2.Distance(xf.LocalPosition, ai.LastSeen) > 2f)
        {
            // За укрытием известна только последняя видимая точка.
            _turrets.AimAt(tank, _transform.ToMapCoordinates(new EntityCoordinates(grid, ai.LastSeen)));
            (pilot.Throttle, pilot.Heading) = _navigation.Drive(tank, ai.LastSeen, 2f);
            return;
        }

        _turrets.SetMode(tank, VehicleTurretMode.Locked);
        if (ai.SearchUntil != default)
        {
            ai.SearchUntil = default;
            ai.Waypoint = ai.Home;
            ai.PatrolAt = now + TimeSpan.FromSeconds(16);
        }

        Patrol(tank, ai, pilot, xf.LocalPosition, grid, now);
    }

    private bool PlayerNearby(EntityUid tank, AutonomousTankComponent ai, TimeSpan now)
    {
        if (now < ai.CheckPlayersAt || !_config.GetCVar(CCVars.NPCPauseWhenNoPlayersInRange))
            return true;

        var range = _config.GetCVar(CCVars.NPCPlayerPauseDistance);
        if (range <= 0f || _lookup.GetEntitiesInRange<ActorComponent>(_transform.GetMapCoordinates(tank), range).Count == 0)
            return false;

        ai.CheckPlayersAt = now + TimeSpan.FromSeconds(2);
        return true;
    }

    private FireTarget? FindTarget(EntityUid tank, AutonomousTankComponent ai, MapCoordinates origin, EntityUid grid)
    {
        FireTarget? best = null;
        var bestScore = float.MaxValue;
        foreach (var enemy in _factions.GetNearbyHostiles(tank, ai.SightRange))
        {
            if (!_mobs.IsAlive(enemy) || _containers.IsEntityOrParentInContainer(enemy))
                continue;

            var hull = TargetBody(enemy);
            var point = _transform.GetMapCoordinates(hull);
            if (point.MapId != origin.MapId || hull == tank)
                continue;

            var distance = Vector2.Distance(origin.Position, point.Position);
            var score = distance - (ai.Target == enemy ? 4f : 0f);
            if (score >= bestScore || distance > ai.SightRange ||
                Vector2.Distance(_transform.ToCoordinates(grid, point).Position, ai.Home) > ai.GuardRadius)
                continue;

            var sight = _rays.CastRay(origin.MapId, origin.Position, point.Position - origin.Position, new QueryFilter
            {
                MaskBits = (int) (ShellMask | CollisionGroup.Opaque),
                IsIgnored = uid => uid == tank || uid == enemy || uid == hull,
            });
            if (!sight.Hit)
            {
                best = new FireTarget(enemy, hull, point, false);
                bestScore = score;
                continue;
            }

            // Если пехотинец прижался к одиночному укрытию, сопровождаем само укрытие.
            var hit = sight.Results[0];
            if (hull != enemy || sight.Results.Count != 1 ||
                Vector2.DistanceSquared(hit.Point, point.Position) > CoverRange * CoverRange ||
                !HasComp<DestructibleComponent>(hit.Entity) || HasComp<MobStateComponent>(hit.Entity) ||
                TryComp<OccluderComponent>(hit.Entity, out var occluder) && occluder.Enabled ||
                _factions.IsEntityFriendly(tank, hit.Entity))
                continue;

            score = distance + (ai.Target == hit.Entity ? 0f : 4f);
            if (score >= bestScore)
                continue;

            best = new FireTarget(hit.Entity, hit.Entity, _transform.GetMapCoordinates(hit.Entity), true);
            bestScore = score;
        }

        return best;
    }

    private EntityUid TargetBody(EntityUid enemy)
        => TryComp<VehicleOccupantComponent>(enemy, out var seat) ? seat.Vehicle : enemy;

    private MapCoordinates Track(Entity<VehicleTurretComponent> tank, Entity<GunComponent> gun, EntityUid enemy,
        MapCoordinates position, out MapCoordinates muzzle)
    {
        muzzle = _transform.ToMapCoordinates(_turrets.GetMuzzle(tank, gun.Owner));
        var lead = _combat.VehicleAimPoint(enemy, gun.Owner, gun.Comp.ProjectileSpeedModified, muzzle.Position, position.Position);
        var aim = new MapCoordinates(lead, position.MapId);
        _turrets.AimAt(tank, aim);
        return aim;
    }

    private void Engage(Entity<VehicleTurretComponent> tank, AutonomousTankComponent ai, VehicleAutopilotComponent pilot,
        Entity<GunComponent> gun, FireTarget target, MapCoordinates origin, TimeSpan now)
    {
        var (enemy, body, position, cover) = target;
        var xf = Transform(tank);
        var distance = Vector2.Distance(xf.LocalPosition, ai.LastSeen);
        if (distance < 8f)
        {
            var away = distance > 0.01f ? (xf.LocalPosition - ai.LastSeen) / distance : -xf.LocalRotation.ToWorldVec();
            (pilot.Throttle, pilot.Heading) = _navigation.Drive(tank, ai.LastSeen + away * 11f, 1f);
        }
        else if (distance > 15f)
            (pilot.Throttle, pilot.Heading) = _navigation.Drive(tank, ai.LastSeen, 11f);
        else
            Halt(tank, pilot);

        _turrets.SetMode(tank, VehicleTurretMode.Autonomous, gun.Owner);
        var aim = Track(tank, gun, enemy, position, out var muzzle);
        if (!_combat.Enabled || now < ai.FireAfter || !_guns.CanShoot(gun.Comp) ||
            MathF.Abs(Comp<GridVehicleMoverComponent>(tank).CurrentSpeed) > 1f ||
            distance < MinRange || Vector2.Distance(origin.Position, aim.Position) < MinRange || !_turrets.IsAligned(tank, aim))
            return;

        // Ствол выступает за корпус. Проверяем и участок до среза, и реальную ось выстрела после него.
        var travel = _turrets.GetWorldRotation(tank, tank.Comp).ToWorldVec() *
            Vector2.Distance(muzzle.Position, aim.Position);
        bool Ignore(EntityUid uid) => uid == tank.Owner || !cover && (uid == enemy || uid == body);
        if (!_interaction.InRangeUnobstructed(origin, muzzle, 0f, ShellMask, Ignore))
            return;

        var shot = _rays.CastRayClosest(origin.MapId, muzzle.Position, travel, new QueryFilter
        {
            MaskBits = (int) ShellMask,
            IsIgnored = Ignore,
        });
        var impact = aim;
        if (cover)
        {
            if (!shot.Hit || shot.Results[0].Entity != body)
                return;

            // Безопасную дистанцию считаем до поверхности, в которую попадёт фугас.
            impact = new MapCoordinates(shot.Results[0].Point, origin.MapId);
            if (Vector2.DistanceSquared(origin.Position, impact.Position) < MinRange * MinRange)
                return;

            if (TryComp<StrapComponent>(body, out var strap))
            {
                foreach (var rider in strap.BuckledEntities)
                {
                    if (_factions.IsEntityFriendly(tank.Owner, rider))
                        return;
                }
            }
        }
        else if (shot.Hit)
            return;

        foreach (var other in _lookup.GetEntitiesInRange<NpcFactionMemberComponent>(impact, BlastClearance))
        {
            if (other.Owner != tank.Owner && _factions.IsEntityFriendly(tank.Owner, other.Owner))
                return;
        }

        _guns.AttemptShoot(tank.Owner, gun.Owner, gun.Comp, _transform.ToCoordinates(aim), body);
    }

    private void Patrol(EntityUid tank, AutonomousTankComponent ai, VehicleAutopilotComponent pilot,
        Vector2 position, EntityUid grid, TimeSpan now)
    {
        if (ai.Waypoint is { } waypoint)
        {
            if (now < ai.PatrolAt && Vector2.Distance(position, waypoint) > 1.5f)
            {
                (pilot.Throttle, pilot.Heading) = _navigation.Drive(tank, waypoint, 1.5f);
                return;
            }

            ai.Waypoint = null;
            ai.PatrolAt = now + TimeSpan.FromSeconds(2);
            Halt(tank, pilot);
        }

        if (now < ai.PatrolAt)
            return;

        var map = Comp<MapGridComponent>(grid);
        ai.PatrolAt = now + TimeSpan.FromSeconds(2);
        for (var i = 0; i < 6; i++)
        {
            var point = ai.Home + _random.NextAngle().ToVec() * ai.PatrolRadius;
            if (Vector2.Distance(position, point) < 5f ||
                !_map.TryGetTile(map, (point / map.TileSize).Floored(), out var tile) || tile.IsEmpty ||
                !_mover.CanOccupy(tank, point, null))
                continue;

            ai.Waypoint = point;
            ai.PatrolAt = now + TimeSpan.FromSeconds(14);
            break;
        }
    }

    private void Halt(EntityUid tank, VehicleAutopilotComponent pilot)
    {
        pilot.Throttle = 0f;
        pilot.Heading = null;
        _navigation.Stop(tank);
    }

    private void Park(Entity<VehicleTurretComponent> tank)
    {
        if (!TryComp<VehicleAutopilotComponent>(tank, out var pilot))
            return;

        Halt(tank, pilot);
        _turrets.SetMode(tank, VehicleTurretMode.Locked);
        _engine.Stall(tank);
    }
}
