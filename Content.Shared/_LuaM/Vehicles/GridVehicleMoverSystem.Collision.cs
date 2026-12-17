/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Damage;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Interaction;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Content.Shared.Stunnable;
using Content.Shared.Tag;
using Content.Shared.Throwing;
using Content.Shared.Tiles;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Vehicles;

public sealed partial class GridVehicleMoverSystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedDoorSystem _door = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private TagSystem _tag = default!;
    [Dependency] private ThrowingSystem _throwing = default!;

    [Dependency] private VehicleSmashRuleSystem _smashRules = default!;

    private static readonly ProtoId<TagPrototype> SmashIgnoreTag = "VehicleSmashIgnore";
    private static readonly TimeSpan HitCooldown = TimeSpan.FromSeconds(0.75);
    private const int HitCooldownPruneCount = 16;
    private const float ImpactRestitution = 0.15f;
    private const float MaxImpactSpinDegrees = 90f;
    private const float ImpactVelocityDamping = 2f;
    private const float ImpactSpinDamping = 3f;
    private const float MinImpactVelocity = 0.05f;
    private const float MinImpactSpinDegrees = 0.5f;
    private const float MobPushDistance = 0.6f;
    private const float MobPushClearance = 0.35f;

    private readonly List<EntityUid> _expiredHits = new();
    private readonly List<(EntityUid Target, VehicleSmashRulePrototype Rule)> _smashes = new();
    private readonly List<EntityUid> _mobs = new();
    private readonly List<Entity<VehicleCrushableComponent>> _crushables = new();

    // -- То, что не меняется между пробами одного тика: считается один раз, а не на каждую пробу
    private readonly record struct Hull(
        FixturesComponent? Fixtures,
        Box2 Bounds,
        EntityUid Grid,
        Vector2 GridPos,
        Angle GridRot,
        MapId Map);

    private Hull GetHull(EntityUid uid, EntityUid grid, TransformComponent xform)
    {
        if (xform.MapID == MapId.Nullspace ||
            !_physicsQuery.TryComp(uid, out var body) || !body.CanCollide ||
            !_fixturesQuery.TryComp(uid, out var fixtures) ||
            !TryGetLocalBounds(fixtures, out var localBounds))
        {
            return new Hull(null, default, grid, default, default, xform.MapID); // LuaM: отсутствие коллизий не меняет родителя
        }

        var (gridPos, gridRot) = _transform.GetWorldPositionRotation(grid);
        return new Hull(fixtures, localBounds.Enlarged(-Clearance), grid, gridPos, gridRot, xform.MapID);
    }

    private bool CanOccupy(
        EntityUid uid,
        GridVehicleMoverComponent mover,
        VehicleSeatsComponent seats,
        in Hull hullData,
        Vector2 localPos,
        Angle localRot,
        bool applyEffects,
        Vector2 pushDelta = default,
        EntityUid? ignore = null)
    {
        if (hullData.Fixtures is not { } fixtures)
            return true;

        var grid = hullData.Grid;
        var worldRot = hullData.GridRot + localRot;
        var worldPos = hullData.GridPos + hullData.GridRot.RotateVec(localPos);
        var hull = new Box2Rotated(hullData.Bounds.Translated(worldPos), worldRot, worldPos);

        _intersecting.Clear();
        _lookup.GetEntitiesIntersecting(hullData.Map, hull, _intersecting, LookupFlags.Dynamic | LookupFlags.Static);

        // LuaM-start
        // Сначала собираем контакты. Проверка выхода из стены и инерционный ход
        // требуют уже свободного места и не могут снести препятствие.
        EntityUid? blocker = null;
        var multiple = false;
        _smashes.Clear();
        _mobs.Clear();
        _crushables.Clear();
        foreach (var (other, otherBody) in _intersecting)
        {
            if (other == uid || other == grid || other == ignore || !otherBody.CanCollide ||
                TerminatingOrDeleted(other) || EntityManager.IsQueuedForDeletion(other))
                continue;

            var otherXform = Transform(other);
            if (otherXform.ParentUid == uid || !otherXform.Anchored && HasComp<ItemComponent>(other) ||
                !_fixturesQuery.TryComp(other, out var otherFixtures) || !IsHardAgainst(fixtures, otherFixtures))
                continue;

            if (TryComp<MobStateComponent>(other, out var mobState))
            {
                if (applyEffects && !HasComp<VehicleOccupantComponent>(other) &&
                    !_mobState.IsDead(other, mobState) && !_standing.IsDown(other))
                    _mobs.Add(other);

                continue;
            }

            if (IsMobPassable(otherFixtures))
                continue;

            if (!otherXform.Anchored && otherBody.BodyType != BodyType.Static && !HasComp<GridVehicleMoverComponent>(other))
            {
                if (applyEffects && TryGetSmash(mover, other, out var looseRule))
                    _smashes.Add((other, looseRule));

                continue;
            }

            if (!applyEffects)
                return false;

            if (TryComp<VehicleCrushableComponent>(other, out var crushable))
            {
                if (MathF.Abs(mover.CurrentSpeed) >= crushable.MinSpeed * mover.CrushMinSpeedScale)
                {
                    _crushables.Add((other, crushable));
                    continue;
                }
            }
            else if (TryGetSmash(mover, other, out var rule))
            {
                _smashes.Add((other, rule));
                continue;
            }

            // При одновременном контакте с машиной и стеной приоритет у стены.
            multiple |= blocker != null;
            if (blocker == null || HasComp<GridVehicleMoverComponent>(blocker) && !HasComp<GridVehicleMoverComponent>(other))
                blocker = other;
        }

        if (!applyEffects)
            return true;

        if (blocker is { } obstacle)
        {
            if (!_net.IsClient && seats.Driver is { } driver &&
                TryComp<DoorComponent>(obstacle, out var door) && door.State == DoorState.Closed && door.BumpOpen)
                _door.TryOpen(obstacle, door, driver);

            // Вложенная проверка толкаемой машины переиспользует пустые списки.
            if (!multiple && pushDelta != Vector2.Zero && _smashes.Count == 0 &&
                _crushables.Count == 0 && _mobs.Count == 0 && TryPush(uid, mover, obstacle, pushDelta))
                return true;

            Ram(uid, mover, obstacle);
            return false;
        }

        var canContinue = true;
        foreach (var (target, rule) in _smashes)
        {
            Smash(uid, mover, target, rule);
            canContinue &= mover.WeightClass >= rule.MinContinueWeightClass;
        }

        if (!canContinue)
            return false;

        foreach (var target in _crushables)
            Crush(uid, mover, target);

        foreach (var mob in _mobs)
            HitMob(uid, mover, mob, worldPos, worldRot);

        return true;
        // LuaM-end
    }

    private bool TryGetSmash(GridVehicleMoverComponent mover, EntityUid target, [NotNullWhen(true)] out VehicleSmashRulePrototype? rule)
    {
        if (!_smashRules.TryGetRule(target, out rule) || mover.WeightClass < rule.MinDestroyWeightClass)
            return false;

        // -- На станциях, защищённых от взрывов, машина ничего не сносит, а упирается как раньше
        if (Transform(target).GridUid is { } grid &&
            TryComp<ProtectedGridComponent>(grid, out var protectedGrid) && protectedGrid.PreventExplosions)
        {
            return false;
        }

        return !rule.RequiresDoorUnpowered ||
               !(TryComp<AirlockComponent>(target, out var airlock) && airlock.Powered ||
                 TryComp<FirelockComponent>(target, out var firelock) && firelock.Powered);
    }

    private void Smash(EntityUid uid, GridVehicleMoverComponent mover, EntityUid target, VehicleSmashRulePrototype rule)
    {
        if (mover.WeightClass < rule.SlowdownBelowWeightClass)
        {
            mover.SmashSlowMultiplier = rule.SlowdownMultiplier;
            mover.SmashSlowUntil = _timing.CurTime + TimeSpan.FromSeconds(rule.SlowdownDuration);
        }

        if (_net.IsClient)
            return;

        var coords = Transform(target).Coordinates;
        var damage = new DamageSpecifier();
        damage.DamageDict["Structural"] = rule.Damage;
        damage.DamageDict["Blunt"] = rule.Damage;
        var dealt = _damageable.TryChangeDamage(target, damage, true, origin: uid);

        // -- Что устояло после удара, всё равно убираем: правило обещает проезд
        // -- Содержимое (человек в шкафу) высыпается, а не удаляется вместе со снесённым
        if (dealt != null && dealt.GetTotal() > 0 && !TerminatingOrDeleted(target) && !EntityManager.IsQueuedForDeletion(target))
        {
            foreach (var container in _container.GetAllContainers(target))
            {
                _container.EmptyContainer(container, true);
            }

            QueueDel(target);
        }

        if (rule.SmashSound != null)
            _audio.PlayPvs(rule.SmashSound, coords);

        PlayCollisionSound(uid, target, coords); // LuaM
    }

    private bool CanPush(GridVehicleMoverComponent mover, GridVehicleMoverComponent pushed)
    {
        return mover.CanPushVehicles && !pushed.Floating &&
               MathF.Abs(mover.CurrentSpeed) <= mover.PushMaxSpeed &&
               pushed.WeightClass <= mover.WeightClass;
    }

    private bool TryPush(EntityUid uid, GridVehicleMoverComponent mover, EntityUid target, Vector2 delta)
    {
        if (!TryComp<GridVehicleMoverComponent>(target, out var pushed) || !CanPush(mover, pushed) ||
            !TryComp<VehicleSeatsComponent>(target, out var pushedSeats))
        {
            return false;
        }

        var xform = Transform(uid);
        var targetXform = Transform(target);
        if (targetXform.ParentUid != xform.ParentUid || targetXform.GridUid is not { } grid)
            return false;

        var hull = GetHull(target, grid, targetXform);
        var position = targetXform.LocalPosition + delta;
        if (!CanOccupy(target, pushed, pushedSeats, hull, position, targetXform.LocalRotation, false, ignore: uid))
            return false;

        if (_net.IsClient)
            return true;

        _transform.SetLocalPositionNoLerp(target, position, targetXform);
        _physics.WakeBody(target);
        return true;
    }

    // -- Удар машины о машину: импульс по массам, лёгкую отбрасывает и закручивает, таранящая теряет ход
    private void RamVehicle(EntityUid uid, GridVehicleMoverComponent mover, Entity<GridVehicleMoverComponent> struck)
    {
        if (_net.IsClient || struck.Comp.Floating || CanPush(mover, struck.Comp))
            return;

        var xform = Transform(uid);
        var otherXform = Transform(struck);
        if (otherXform.ParentUid != xform.ParentUid)
            return;

        var delta = otherXform.LocalPosition - xform.LocalPosition;
        if (delta.LengthSquared() < 0.001f)
            return;

        var normal = Vector2.Normalize(delta);
        // LuaM-start
        var parentRot = _transform.GetWorldRotation(xform) - xform.LocalRotation;
        var velocity = GetLocalVelocity(mover, xform, parentRot);
        var closing = Vector2.Dot(velocity - GetLocalVelocity(struck.Comp, otherXform, parentRot), normal);
        // LuaM-end
        if (closing <= 0.05f || !TryStartHit(mover, struck))
            return;

        var (mass, inertia, reach) = GetBodyMetrics(uid);
        var (otherMass, otherInertia, _) = GetBodyMetrics(struck);
        var impulse = normal * ((1f + ImpactRestitution) * closing / (1f / mass + 1f / otherMass));

        // -- Нос и направление удара берём до остановки: с нулевой скоростью плечо и направление краша обнулялись
        var sign = MathF.Sign(mover.CurrentSpeed);
        var heading = xform.LocalRotation - Angle.FromDegrees(mover.DriftDegrees);
        var contact = xform.LocalPosition + heading.ToWorldVec() * sign * reach;
        var crashDirection = _transform.GetWorldRotation(uid).ToWorldVec() * sign;

        struck.Comp.ImpactVelocity += parentRot.RotateVec(impulse / otherMass); // LuaM
        mover.ImpactVelocity = parentRot.RotateVec(velocity - impulse / mass); // LuaM
        mover.CurrentSpeed = 0f;
        mover.DriftDegrees = 0f;

        struck.Comp.ImpactSpinDegrees += GetSpin(contact - otherXform.LocalPosition, impulse, otherInertia);
        mover.ImpactSpinDegrees += GetSpin(contact - xform.LocalPosition, -impulse, inertia);

        Dirty(struck);
        Dirty(uid, mover);

        if (closing < mover.RamMinSpeed)
            return;

        var heavier = Math.Clamp(1f + 0.25f * ((int) mover.WeightClass - (int) struck.Comp.WeightClass), 0.5f, 2f);
        var damage = new DamageSpecifier();
        damage.DamageDict["Structural"] = closing * mover.RamStructureDamage * heavier * _hardpoints.GetStructureDamageMultiplier(uid);
        _damageable.TryChangeDamage(struck, damage, true, origin: uid);
        DamageHull(uid, closing * mover.RamHullDamage / heavier, struck);
        PlayCollisionSound(uid, struck.Owner); // LuaM

        var crash = new VehicleCrashEvent(closing, crashDirection);
        RaiseLocalEvent(uid, ref crash);

        var struckCrash = new VehicleCrashEvent((impulse / otherMass).Length(), parentRot.RotateVec(normal));
        RaiseLocalEvent(struck, ref struckCrash);
    }

    // -- Отлёт и закрут после удара о машину: корпус сдвигается и доворачивается, пока импульс не погаснет или не упрётся
    private bool AdvanceImpact(
        EntityUid uid,
        GridVehicleMoverComponent mover,
        VehicleSeatsComponent seats,
        in Hull hull,
        TransformComponent xform,
        float frameTime)
    {
        if (mover.ImpactVelocity == Vector2.Zero && mover.ImpactSpinDegrees == 0f)
            return false;

        var position = xform.LocalPosition;
        var rotation = xform.LocalRotation;

        // LuaM-start
        var delta = (-hull.GridRot).RotateVec(mover.ImpactVelocity) * frameTime;
        var turn = mover.ImpactSpinDegrees * frameTime;
        var steps = ProbeCount(mover, hull, delta.Length(), turn);
        for (var i = 0; i < steps; i++)
        {
            if (delta != Vector2.Zero)
            {
                var target = position + delta / steps;
                if (CanOccupy(uid, mover, seats, hull, target, rotation, false))
                    position = target;
                else
                    delta = mover.ImpactVelocity = Vector2.Zero;
            }

            if (turn != 0f)
            {
                var desired = rotation + Angle.FromDegrees(turn / steps);
                if (CanOccupy(uid, mover, seats, hull, position, desired, false))
                    rotation = desired;
                else
                    turn = mover.ImpactSpinDegrees = 0f;
            }

            if (delta == Vector2.Zero && turn == 0f)
                break;
        }

        if (position != xform.LocalPosition)
            _transform.SetLocalPositionNoLerp(uid, position, xform);
        if (xform.ParentUid == hull.Grid && rotation != xform.LocalRotation)
            _transform.SetLocalRotationNoLerp(uid, rotation, xform);
        // LuaM-end

        mover.ImpactVelocity *= MathF.Exp(-ImpactVelocityDamping * frameTime);
        if (mover.ImpactVelocity.LengthSquared() < MinImpactVelocity * MinImpactVelocity)
            mover.ImpactVelocity = Vector2.Zero;

        mover.ImpactSpinDegrees *= MathF.Exp(-ImpactSpinDamping * frameTime);
        if (MathF.Abs(mover.ImpactSpinDegrees) < MinImpactSpinDegrees)
            mover.ImpactSpinDegrees = 0f;

        _physics.WakeBody(uid);
        return true;
    }

    private static Vector2 GetLocalVelocity(GridVehicleMoverComponent mover, TransformComponent xform, Angle parentRot) // LuaM
    {
        var heading = xform.LocalRotation - Angle.FromDegrees(mover.DriftDegrees);
        return heading.ToWorldVec() * mover.CurrentSpeed + (-parentRot).RotateVec(mover.ImpactVelocity); // LuaM
    }

    private (float Mass, float Inertia, float Reach) GetBodyMetrics(EntityUid uid)
    {
        var mass = _physicsQuery.TryComp(uid, out var body) ? MathF.Max(1f, body.Mass) : 1f;
        if (!_fixturesQuery.TryComp(uid, out var fixtures) || !TryGetLocalBounds(fixtures, out var bounds))
            return (mass, mass, 0.5f);

        var inertia = mass * (bounds.Width * bounds.Width + bounds.Height * bounds.Height) / 12f;
        return (mass, MathF.Max(1f, inertia), MathF.Max(bounds.Width, bounds.Height) / 2f);
    }

    private static float GetSpin(Vector2 arm, Vector2 impulse, float inertia)
    {
        var torque = arm.X * impulse.Y - arm.Y * impulse.X;
        return Math.Clamp(MathHelper.RadiansToDegrees(torque / inertia), -MaxImpactSpinDegrees, MaxImpactSpinDegrees);
    }

    // -- Таран: строение получает урон по скорости, сама машина тоже, после чего она упирается и встаёт
    private void Ram(EntityUid uid, GridVehicleMoverComponent mover, EntityUid target)
    {
        if (TryComp<GridVehicleMoverComponent>(target, out var struck))
        {
            RamVehicle(uid, mover, (target, struck));
            return;
        }

        var speed = MathF.Abs(mover.CurrentSpeed);
        if (_net.IsClient || speed < mover.RamMinSpeed || !TryStartHit(mover, target))
            return;

        if (HasComp<DamageableComponent>(target) && !_tag.HasTag(target, SmashIgnoreTag))
        {
            var damage = new DamageSpecifier();
            damage.DamageDict["Structural"] = speed * mover.RamStructureDamage * _hardpoints.GetStructureDamageMultiplier(uid);
            _damageable.TryChangeDamage(target, damage, true, origin: uid);
        }

        DamageHull(uid, speed * mover.RamHullDamage, target);
        PlayCollisionSound(uid, target); // LuaM

        var crash = new VehicleCrashEvent(speed, _transform.GetWorldRotation(uid).ToWorldVec() * MathF.Sign(mover.CurrentSpeed));
        RaiseLocalEvent(uid, ref crash);
    }

    // -- Деревья на скорости сносятся целиком: остаётся одно бревно, машина проезжает дальше, теряя скорость
    private void Crush(EntityUid uid, GridVehicleMoverComponent mover, Entity<VehicleCrushableComponent> target)
    {
        if (_net.IsClient)
            return;

        mover.CurrentSpeed *= mover.CrushSpeedRetention ?? target.Comp.SpeedMultiplier;
        var coords = Transform(target).Coordinates;
        _audio.PlayPvs(target.Comp.Sound, coords);
        if (target.Comp.Drop is { } drop)
            Spawn(drop, coords);

        QueueDel(target);
        DamageHull(uid, target.Comp.HullDamage * mover.CrushHullDamageScale, target);
        PlayCollisionSound(uid, target.Owner, coords); // LuaM
    }

    private void HitMob(EntityUid uid, GridVehicleMoverComponent mover, EntityUid mob, Vector2 hullPos, Angle hullRot)
    {
        if (_net.IsClient)
            return;

        // -- Сбитого отодвигаем вбок, только если там свободно: иначе его вдавливало в стену или окно
        var mobPos = _transform.GetWorldPosition(mob);
        var right = hullRot.RotateVec(new Vector2(1f, 0f));
        var side = Vector2.Dot(mobPos - hullPos, right) >= 0f ? 1f : -1f;
        var map = Transform(mob).MapID;
        var clearance = mobPos + right * side * (MobPushDistance + MobPushClearance);
        if (_interaction.InRangeUnobstructed(new MapCoordinates(mobPos, map), new MapCoordinates(clearance, map),
                0f, CollisionGroup.Impassable, e => e == mob || e == uid))
        {
            _transform.SetWorldPosition(mob, mobPos + right * side * MobPushDistance);
        }

        var speed = MathF.Abs(mover.CurrentSpeed);
        if (speed < mover.RamMinSpeed || !TryStartHit(mover, mob))
            return;

        var damage = new DamageSpecifier();
        damage.DamageDict["Blunt"] = speed * mover.MobRamDamage;
        _damageable.TryChangeDamage(mob, damage, origin: uid);
        _stun.TryKnockdown(mob, TimeSpan.FromSeconds(mover.MobKnockdownTime), true);

        var forward = hullRot.ToWorldVec() * MathF.Sign(mover.CurrentSpeed);
        var direction = Vector2.Normalize(forward + right * side * mover.MobThrowSideRatio);
        var distance = Math.Clamp(speed * mover.MobThrowDistancePerSpeed, mover.MobThrowMinDistance, mover.MobThrowMaxDistance);
        _throwing.TryThrow(mob, direction * distance, MathF.Max(speed, mover.MobThrowMinSpeed), uid,
            pushbackRatio: 0f, recoil: false, playSound: false, doSpin: false);

        DamageHull(uid, mover.MobCollisionHullDamage, mob);
        mover.CurrentSpeed *= mover.MobRamSpeedMultiplier;

        if (TryComp<VehicleSoundComponent>(uid, out var sound))
            _audio.PlayPvs(sound.MobCollisionSound, uid);
    }

    // LuaM-start
    private bool TryStartHit(GridVehicleMoverComponent mover, EntityUid target)
        => TryStartCooldown(mover.HitCooldowns, target, HitCooldown);

    private bool TryStartCooldown(Dictionary<EntityUid, TimeSpan> cooldowns, EntityUid target, TimeSpan delay)
    {
        var now = _timing.CurTime;
        if (cooldowns.TryGetValue(target, out var until) && now < until)
            return false;

        if (cooldowns.Count >= HitCooldownPruneCount)
        {
            _expiredHits.Clear();
            foreach (var (hit, end) in cooldowns)
            {
                if (now >= end)
                    _expiredHits.Add(hit);
            }

            foreach (var hit in _expiredHits)
            {
                cooldowns.Remove(hit);
            }
        }

        cooldowns[target] = now + delay;
        return true;
    }
    // LuaM-end

    private void DamageHull(EntityUid uid, float amount, EntityUid origin)
    {
        if (amount <= 0f)
            return;

        var hull = new DamageSpecifier();
        hull.DamageDict["Blunt"] = amount;
        _damageable.TryChangeDamage(uid, hull, true, origin: origin);
    }

    // LuaM-start
    private void PlayCollisionSound(EntityUid uid, EntityUid target, EntityCoordinates? position = null)
    {
        if (_net.IsClient || !TryComp<VehicleSoundComponent>(uid, out var sound) || sound.CollisionSound == null ||
            !TryStartCooldown(sound.CollisionSoundCooldowns, target, TimeSpan.FromSeconds(sound.CollisionSoundCooldown)))
            return;

        if (position is { } coords)
            _audio.PlayPvs(sound.CollisionSound, coords);
        else
            _audio.PlayPvs(sound.CollisionSound, uid);
    }
    // LuaM-end

    internal static bool TryGetLocalBounds(FixturesComponent fixtures, out Box2 bounds)
    {
        bounds = default;
        var found = false;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard)
                continue;

            var box = fixture.Shape switch
            {
                PolygonShape poly => poly.ComputeAABB(Robust.Shared.Physics.Transform.Empty, 0),
                PhysShapeCircle circle => Box2.CenteredAround(circle.Position, new Vector2(circle.Radius * 2f)),
                _ => fixture.Shape.ComputeAABB(Robust.Shared.Physics.Transform.Empty, 0),
            };

            bounds = found ? bounds.Union(box) : box;
            found = true;
        }

        return found;
    }

    private static bool IsHardAgainst(FixturesComponent ours, FixturesComponent theirs)
    {
        foreach (var a in ours.Fixtures.Values)
        {
            if (!a.Hard)
                continue;

            foreach (var b in theirs.Fixtures.Values)
            {
                if (!b.Hard)
                    continue;

                if ((a.CollisionMask & b.CollisionLayer) != 0 || (a.CollisionLayer & b.CollisionMask) != 0)
                    return true;
            }
        }

        return false;
    }

    private static bool IsMobPassable(FixturesComponent fixtures)
    {
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (fixture.Hard && ((fixture.CollisionMask & MobPassLayer) != 0 || (fixture.CollisionLayer & MobPassMask) != 0))
                return false;
        }

        return true;
    }
}
