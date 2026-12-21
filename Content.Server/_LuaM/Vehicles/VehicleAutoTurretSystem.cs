/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq; // LuaM
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components; // LuaM
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Vehicles;

public sealed partial class VehicleAutoTurretSystem : EntitySystem
{
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private VehicleTurretSystem _turret = default!;

    // LuaM-start
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GunComponent, AttemptShootEvent>(OnAttemptShoot, after: new[] { typeof(VehicleTurretSystem) });
    }

    // Остальные выстрелы очереди делает GunSystem между проверками цели.
    private void OnAttemptShoot(Entity<GunComponent> ent, ref AttemptShootEvent args)
    {
        if (args.Cancelled || !TryComp<VehicleAutoTurretComponent>(args.User, out var auto))
            return;

        if (auto.Target is not { } target || ent.Comp.Target != target ||
            !IsHostile(args.User, target) || !IsValidTarget(args.User, auto, target))
            args.Cancelled = true;
    }

    // Те же отношения, что у GetNearbyHostiles, без нового поиска по карте.
    private bool IsHostile(EntityUid vehicle, EntityUid target)
    {
        if (!TryComp<NpcFactionMemberComponent>(vehicle, out var faction) || _faction.IsIgnored(vehicle, target))
            return false;

        return _faction.GetHostiles(vehicle).Contains(target) ||
               _faction.IsMemberOfAny(target, faction.HostileFactions) && !_faction.IsEntityFriendly(vehicle, target);
    }
    // LuaM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<VehicleAutoTurretComponent, VehicleTurretComponent, VehicleDeployableComponent, VehicleSeatsComponent>();
        while (query.MoveNext(out var uid, out var auto, out var turret, out var deploy, out var seats))
        {
            // LuaM-start
            if (!deploy.Deployed || seats.Gunner != null)
            {
                auto.Target = null;
                if (turret.Mode == VehicleTurretMode.Automatic)
                    _turret.SetMode((uid, turret), VehicleTurretMode.Locked);
                continue;
            }

            if (now < auto.NextTarget)
                continue;
            // LuaM-end

            auto.NextTarget = now + auto.Cooldown;

            if (auto.Target is not { } previous || !IsHostile(uid, previous) || !IsValidTarget(uid, auto, previous)) // LuaM
                auto.Target = FindTarget(uid, auto);

            // LuaM-start
            if (auto.Target is not { } target || !_turret.TryGetSelectedWeapon(uid, turret, out var weapon, out var gun))
            {
                _turret.SetMode((uid, turret), VehicleTurretMode.Locked);
                continue;
            }

            _turret.SetMode((uid, turret), VehicleTurretMode.Automatic, weapon);
            _turret.AimAt((uid, turret), _transform.GetMapCoordinates(target));

            if (gun.BurstActivated)
                continue;
            // LuaM-end

            _gun.AttemptShoot(uid, weapon.Value, gun, Transform(target).Coordinates, target);
        }
    }

    private bool IsValidTarget(EntityUid vehicle, VehicleAutoTurretComponent auto, EntityUid? target)
    {
        if (target is not { } t || TerminatingOrDeleted(t) || !_mobState.IsAlive(t))
            return false;

        return _interaction.InRangeUnobstructed(vehicle, t, auto.Range, CollisionGroup.Impassable,
            e => e == vehicle || e == t || Transform(e).ParentUid == vehicle);
    }

    private EntityUid? FindTarget(EntityUid vehicle, VehicleAutoTurretComponent auto)
    {
        if (!TryComp<NpcFactionMemberComponent>(vehicle, out var faction))
            return null;

        var pos = _transform.GetWorldPosition(vehicle);
        EntityUid? best = null;
        var bestDistance = float.MaxValue;

        foreach (var hostile in _faction.GetNearbyHostiles((vehicle, faction, null), auto.Range))
        {
            if (!IsValidTarget(vehicle, auto, hostile))
                continue;

            var distance = (_transform.GetWorldPosition(hostile) - pos).LengthSquared();
            if (distance >= bestDistance)
                continue;

            best = hostile;
            bestDistance = distance;
        }

        return best;
    }
}
