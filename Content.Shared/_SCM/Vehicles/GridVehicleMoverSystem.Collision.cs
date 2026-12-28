/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared._Goobstation.ChronoLegionnaire.Components;
using Content.Shared.Doors.Components;
using Content.Shared.Doors.Systems;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Stunnable;
using Content.Shared.Tag;
using Content.Shared.Throwing;
using Content.Shared.Tiles;
using Robust.Shared.Audio; // SCM
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components; // SCM
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using PhysicsTransform = Robust.Shared.Physics.Transform;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class GridVehicleMoverSystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private VehicleSeatsSystem _vehicleSeats = default!; // SCM
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedDoorSystem _door = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private TagSystem _tag = default!;
    [Dependency] private ThrowingSystem _throwing = default!;

    [Dependency] private VehicleSmashRuleSystem _smashRules = default!;

    private static readonly ProtoId<TagPrototype> SmashIgnoreTag = "VehicleSmashIgnore";
    private static readonly TimeSpan HitCooldown = TimeSpan.FromSeconds(0.75);
    private const int HitCooldownPruneCount = 16;
    private const float ImpactRestitution = 0.15f;
    private const float FullImpactSpeed = 8f;
    private const float MaxImpactSpinDegrees = 90f;
    private const float ImpactVelocityDamping = 2f;
    private const float ImpactSpinDamping = 3f;
    private const float MinImpactVelocity = 0.05f;
    private const float MinImpactSpinDegrees = 0.5f;
    private const float MobPushDistance = 0.6f;

    private readonly List<(EntityUid Target, VehicleSmashRulePrototype Rule)> _smashes = new();
    private readonly List<EntityUid> _mobs = new();
    private readonly ChainShape _mobPushPath = new() { Vertices = new Vector2[3] }; // SCM — один сегмент с радиусом тела
    private readonly List<Entity<VehicleCrushableComponent>> _crushables = new();
    private readonly PolygonShape _probeBounds = new(0f); // SCM

    // -- То, что не меняется между пробами одного тика: считается один раз, а не на каждую пробу
    private readonly record struct Hull(
        FixturesComponent? Fixtures,
        PolygonShape? Shape,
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
            return new Hull(null, null, default, grid, default, default, xform.MapID); // SCM: отсутствие коллизий не меняет родителя
        }

        var (gridPos, gridRot) = _transform.GetWorldPositionRotation(grid);
        // Контур из прототипа общий с физикой. Для составных корпусов сохраняем охватывающий прямоугольник.
        var shape = fixtures.Fixtures.Count == 1 && fixtures.Fixtures.TryGetValue("hull", out var bodyFixture)
            ? bodyFixture.Shape as PolygonShape
            : null;
        return new Hull(fixtures, shape, localBounds.Enlarged(-Clearance), grid, gridPos, gridRot, xform.MapID);
    }

    private bool CanOccupy(EntityUid uid, GridVehicleMoverComponent mover, VehicleSeatsComponent seats,
        in Hull hull, Vector2 position, Angle rotation, EntityUid? ignore = null)
        => Probe(uid, mover, seats, hull, position, rotation, false, out _, ignore: ignore);

    // SCM-start
    /// <summary>Проверка позы на своём гриде без тарана. Без угла резервируем место под разворот.</summary>
    public bool CanOccupy(EntityUid uid, Vector2 localPosition, Angle? localRotation)
    {
        var xf = Transform(uid);
        if (xf.GridUid is not { } grid || xf.ParentUid != grid ||
            !TryComp<GridVehicleMoverComponent>(uid, out var mover) || !TryComp<VehicleSeatsComponent>(uid, out var seats))
            return false;

        var hull = GetHull(uid, grid, xf);
        if (hull.Fixtures == null)
            return false;

        if (localRotation == null)
        {
            var radius = (Vector2.Abs(hull.Bounds.Center) + hull.Bounds.Size * 0.5f).Length();
            hull = hull with { Shape = null, Bounds = Box2.CenteredAround(Vector2.Zero, new Vector2(2f * radius)) };
        }

        return CanOccupy(uid, mover, seats, hull, localPosition, localRotation ?? Angle.Zero);
    }

    /// <summary>Project the vehicle onto another layer without ramming anything at the destination.</summary>
    public bool CanLand(EntityUid uid, EntityUid targetGrid, Vector2? worldPosition = null)
    {
        if (!TryComp<GridVehicleMoverComponent>(uid, out var mover) || !TryComp<VehicleSeatsComponent>(uid, out var seats))
            return false;

        var xf = Transform(uid);
        var hull = GetHull(uid, targetGrid, xf) with { Map = Transform(targetGrid).MapID };
        var (pos, rot) = _transform.GetWorldPositionRotation(xf);
        return hull.Fixtures != null && CanOccupy(uid, mover, seats, hull,
            (-hull.GridRot).RotateVec((worldPosition ?? pos) - hull.GridPos), rot - hull.GridRot);
    }

    /// <summary>Tiles touched by the hard hull, including unloaded terrain on the opposite layer.</summary>
    public bool TryGetVehicleFootprint(EntityUid uid, EntityUid targetGrid, List<Vector2i> tiles, Vector2? worldPosition = null)
    {
        tiles.Clear();
        if (!TryComp<MapGridComponent>(targetGrid, out var grid) || !_fixturesQuery.TryComp(uid, out var fixtures))
            return false;

        var xf = Transform(uid);
        var pose = new PhysicsTransform(xf.LocalPosition, xf.LocalRotation);
        if (xf.ParentUid != targetGrid || worldPosition != null)
        {
            var (pos, rot) = _transform.GetWorldPositionRotation(xf);
            var (origin, angle) = _transform.GetWorldPositionRotation(targetGrid);
            pose = new PhysicsTransform((-angle).RotateVec((worldPosition ?? pos) - origin), rot - angle);
        }

        var size = grid.TileSize;
        var half = size * 0.5f;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard)
                continue;
            var shape = fixture.Shape;
            var bounds = shape.ComputeAABB(pose, 0);
            // A mere touch at a tile edge or the physics skin cannot support a vehicle.
            bounds = bounds.Enlarged(-(shape is PolygonShape p ? p.Radius : 0f) - 0.0001f);
            var min = (bounds.BottomLeft / size).Floored();
            var max = (bounds.TopRight / size).Floored();
            for (var y = min.Y; y <= max.Y; y++)
            for (var x = min.X; x <= max.X; x++)
            {
                var cell = new Vector2i(x, y);
                var center = new Vector2(x * size + half, y * size + half);
                if (shape is PolygonShape polygon && !TouchesTile(polygon, pose, center, half))
                    continue;
                if (shape is PhysShapeCircle circle)
                {
                    var delta = Vector2.Abs(PhysicsTransform.Mul(pose, circle.Position) - center) - new Vector2(half);
                    if (Vector2.Max(delta, Vector2.Zero).LengthSquared() >= circle.Radius * circle.Radius)
                        continue;
                }
                if (fixtures.Fixtures.Count == 1 || !tiles.Contains(cell))
                    tiles.Add(cell);
            }
        }
        return tiles.Count != 0;
    }

    private static bool TouchesTile(PolygonShape polygon, in PhysicsTransform pose, Vector2 center, float half)
    {
        // The bounding box already tested the two tile axes. Check the remaining hull axes.
        var local = PhysicsTransform.MulT(pose, center);
        for (var i = 0; i < polygon.VertexCount; i++)
        {
            var normal = polygon.Normals[i];
            var axis = PhysicsTransform.Mul(pose.Quaternion2D, normal);
            if (Vector2.Dot(local - polygon.Vertices[i], normal) >= half * (MathF.Abs(axis.X) + MathF.Abs(axis.Y)) - 0.0001f)
                return false;
        }
        return true;
    }
    // SCM-end

    private bool Probe(
        EntityUid uid,
        GridVehicleMoverComponent mover,
        VehicleSeatsComponent seats,
        in Hull hullData,
        Vector2 localPos,
        Angle localRot,
        bool applyEffects,
        out Vector2 resolved,
        Vector2 pushDelta = default,
        Angle? turnFrom = null,
        EntityUid? ignore = null)
    {
        resolved = localPos;
        if (hullData.Fixtures is not { } fixtures)
            return true;

        var grid = hullData.Grid;
        var worldRot = hullData.GridRot + localRot;
        var worldPos = hullData.GridPos + hullData.GridRot.RotateVec(localPos);
        const LookupFlags flags = LookupFlags.Dynamic | LookupFlags.Static;
        _intersecting.Clear();
        // SCM-start
        // Запрос по компоненту на пустой карте отсекает стены, чей центр лежит вне корпуса.
        var shape = hullData.Shape;
        if (shape == null)
        {
            _probeBounds.SetAsBox(hullData.Bounds);
            shape = _probeBounds;
        }
        _lookup.GetEntitiesIntersecting(hullData.Map, shape, new PhysicsTransform(worldPos, worldRot), _intersecting, flags);
        // SCM-end

        // SCM-start
        // Сначала собираем контакты. Проверка выхода из стены и инерционный ход
        // требуют уже свободного места и не могут снести препятствие.
        EntityUid? blocker = null;
        var multiple = false;
        var slide = Vector2.Zero;
        var firstContact = float.PositiveInfinity;
        _smashes.Clear();
        _mobs.Clear();
        _crushables.Clear();
        foreach (var other in _intersecting)
        {
            if (other == uid || other == grid || other == ignore ||
                !_physicsQuery.TryComp(other, out var otherBody) || !otherBody.CanCollide ||
                TerminatingOrDeleted(other) || EntityManager.IsQueuedForDeletion(other))
                continue;

            var otherXform = Transform(other);
            if (otherXform.ParentUid == uid ||
                !_fixturesQuery.TryComp(other, out var otherFixtures) || !IsHardAgainst(fixtures, otherFixtures))
                continue;

            if (TryComp<MobStateComponent>(other, out var mobState))
            {
                if (applyEffects && !HasComp<VehicleOccupantComponent>(other) &&
                    !_mobState.IsDead(other, mobState) && !_standing.IsDown(other))
                    _mobs.Add(other);

                continue;
            }

            // Мыши и другие подбираемые мобы тоже имеют Item.
            if (!otherXform.Anchored && HasComp<ItemComponent>(other) || IsMobPassable(otherFixtures))
                continue;

            var protectedGrid = IsProtectedGrid(otherXform);
            if (!otherXform.Anchored && otherBody.BodyType != BodyType.Static && !HasComp<GridVehicleMoverComponent>(other))
            {
                if (applyEffects && !protectedGrid && TryGetSmash(mover, other, out var looseRule))
                    _smashes.Add((other, looseRule));

                continue;
            }

            if (!applyEffects && pushDelta == Vector2.Zero)
                return false;

            // Сначала проверяем скользящий контакт. На отклонённом пути нельзя сносить ни фонари, ни столы.
            if ((pushDelta != Vector2.Zero || turnFrom != null) &&
                TryGlance(uid, other, hullData, localPos - pushDelta, turnFrom ?? localRot,
                    pushDelta, mover, out var projected, out var fraction) &&
                (fraction < firstContact || fraction == firstContact &&
                    (projected.X < slide.X || projected.X == slide.X && projected.Y < slide.Y)))
            {
                slide = projected;
                firstContact = fraction;
            }

            if (!applyEffects)
            {
                blocker = other;
                continue;
            }

            if (!protectedGrid && TryComp<VehicleCrushableComponent>(other, out var crushable))
            {
                // Crush удаляет цель напрямую, минуя события отмены урона.
                if (mover.WeightClass >= crushable.MinDestroyWeightClass && // SCM
                    MathF.Abs(mover.CurrentSpeed) >= crushable.MinSpeed * mover.CrushMinSpeedScale &&
                    !HasComp<GodmodeComponent>(other) && !HasComp<InsideStasisComponent>(other))
                {
                    _crushables.Add((other, crushable));
                    continue;
                }
            }
            else if (!protectedGrid && TryGetSmash(mover, other, out var rule))
            {
                _smashes.Add((other, rule));
                continue;
            }

            // Стена важнее машины, при равном приоритете порядок HashSet не должен выбирать цель удара.
            multiple |= blocker != null;
            if (blocker == null || PreferBlocker(other, blocker.Value))
                blocker = other;
        }

        if (slide != Vector2.Zero)
        {
            // Поворот у стены ограничиваем без удара. Линейный ход проверяется отдельно.
            if (turnFrom != null)
                return false;

            // Только одна повторная проба. Заново собираем все контакты для фактического пути,
            // чтобы не задеть пешехода на отвергнутом шаге и не проскочить вторую стену.
            return Probe(uid, mover, seats, hullData, localPos - pushDelta + slide, localRot, applyEffects, out resolved);
        }

        if (!applyEffects)
            return blocker == null;

        if (blocker is { } obstacle)
        {
            if (!_net.IsClient && seats.Driver is { } driver &&
                TryComp<DoorComponent>(obstacle, out var door) && door.State == DoorState.Closed && door.BumpOpen)
                _door.TryOpen(obstacle, door, driver);

            // Вложенная проверка толкаемой машины переиспользует пустые списки.
            if (!multiple && pushDelta != Vector2.Zero && _smashes.Count == 0 &&
                _crushables.Count == 0 && _mobs.Count == 0 && TryPush(uid, mover, obstacle, pushDelta))
                return true;

            var plow = 1f;
            if (pushDelta != Vector2.Zero && mover.CurrentSpeed > 0f &&
                TryComp<HardpointSlotsComponent>(uid, out var mounts) && mounts.ActivePlowMultiplier > 1f &&
                !HasComp<DoorComponent>(obstacle) && !IsProtectedGrid(Transform(obstacle)) &&
                !_tag.HasTag(obstacle, SmashIgnoreTag) && _smashRules.IsPlowable(obstacle) &&
                Vector2.Dot(_transform.GetWorldPosition(obstacle) - worldPos, worldRot.ToWorldVec()) >= -hullData.Bounds.Bottom - 0.1f)
            {
                plow = mounts.ActivePlowMultiplier;
                if (_net.IsServer && mounts.DemolitionDps > 0f && GetInput(uid, seats).Throttle > 0f)
                    Demolish(uid, mounts, obstacle, seats.Driver);
            }

            Ram(uid, mover, obstacle, seats.Driver, plow: plow);
            return false;
        }

        // Порядок обхода контактов может отличаться на клиенте и сервере.
        // Отмена одного удара не должна пропускать другие цели в этой же пробе.
        var canContinue = true;
        EntityUid? resisted = null;
        foreach (var (target, rule) in _smashes)
        {
            if (!TrySmash(uid, mover, target, rule, seats.Driver) &&
                (resisted == null || PreferBlocker(target, resisted.Value)))
                resisted = target;

            canContinue &= mover.WeightClass >= rule.MinContinueWeightClass;
        }

        if (resisted is { } intact)
        {
            Ram(uid, mover, intact, seats.Driver, damageObstacle: false); // SCM
            return false;
        }

        if (!canContinue)
            return false;

        foreach (var target in _crushables)
            Crush(uid, mover, target, seats.Driver);

        // Все пешеходы в одной пробе получают удар на одной входной скорости.
        var contactSpeed = mover.CurrentSpeed;
        foreach (var mob in _mobs)
            HitMob(uid, mover, mob, contactSpeed, worldPos, worldRot);

        return true;
        // SCM-end
    }

    // Нормаль берём между ближайшими точками до пересечения. Все вычисления в осях
    // грида относительно начала пробы, чтобы не терять точность вдали от центра карты.
    private bool TryGlance(EntityUid uid, EntityUid other, in Hull hull, Vector2 start, Angle rotation,
        Vector2 delta, GridVehicleMoverComponent mover, out Vector2 projected, out float fraction)
    {
        projected = default;
        fraction = 0f;
        var turning = delta == Vector2.Zero;
        if (turning)
            delta = (rotation - Angle.FromDegrees(mover.DriftDegrees)).ToWorldVec() * MathF.Sign(mover.CurrentSpeed);

        var length = delta.Length();
        if (length < MinMove)
            return false;

        var target = Transform(other);
        var relative = target.ParentUid == hull.Grid
            ? new PhysicsTransform(target.LocalPosition - start, target.LocalRotation)
            : PhysicsTransform.MulT(new PhysicsTransform(hull.GridPos + hull.GridRot.RotateVec(start),
                hull.GridRot), _physics.GetPhysicsTransform(other, target));

        // У края плоского бампера нормаль может смениться на скос до конца шага.
        // Уточняем её один раз у плоскости контакта.
        var vehicle = new PhysicsTransform(Vector2.Zero, rotation);
        for (var i = 0; i < 2; i++)
        {
            if (!_physics.TryGetNearest(uid, other, out var a, out var b, out var gap, vehicle, relative, hull.Fixtures) ||
                gap <= 0f || (b - a).LengthSquared() < 1e-12f)
                return false;

            var normal = Vector2.Normalize(b - a);
            var inward = Vector2.Dot(delta, normal);
            if (inward <= 0f)
            {
                // На выходе из поворота корму может прижать к стене, хотя машина едет от неё.
                projected = delta;
                return turning;
            }

            var remaining = gap / inward;
            if (!turning && i == 0 && gap > 2f * PhysicsConstants.LinearSlop && remaining < 1f)
            {
                fraction = (gap - PhysicsConstants.LinearSlop) / inward;
                vehicle.Position = delta * fraction;
                continue;
            }

            // До 30° к поверхности. Скос в 45° также отводит машину при зацепе краем бампера.
            const float grazingLimit = 0.5f; // sin(30°)
            const float diagonal = 0.7071068f;
            var side = MathF.Abs((-rotation).RotateVec(normal).X);
            var bevel = hull.Shape?.VertexCount == 8 && MathF.Abs(side - diagonal) < 0.015f;
            if (inward > length * (bevel ? diagonal + 0.01f : grazingLimit))
                return false;

            // У другой машины удар может быть лобовым даже при нашем касательном контакте.
            if (TryComp<GridVehicleMoverComponent>(other, out var peer))
            {
                var velocity = GetRamMotion(other, peer, target, false).Velocity;
                if (target.ParentUid != hull.Grid)
                    velocity -= GridVelocityDifference(Transform(uid), target);

                if (Vector2.Dot(velocity, hull.GridRot.RotateVec(normal)) < -grazingLimit * velocity.Length())
                    return false;
            }

            fraction = MathF.Min(1f, fraction + remaining);
            projected = delta - normal * MathF.Min(inward, inward * (1f - fraction) + PhysicsConstants.LinearSlop);
            return true;
        }

        return false;
    }

    // SCM-start
    private bool PreferBlocker(EntityUid candidate, EntityUid current)
    {
        var vehicle = HasComp<GridVehicleMoverComponent>(candidate);
        return vehicle != HasComp<GridVehicleMoverComponent>(current)
            ? !vehicle
            : GetNetEntity(candidate).Id < GetNetEntity(current).Id;
    }
    // SCM-end

    private bool IsProtectedGrid(TransformComponent target)
        => target.GridUid is { } grid && TryComp<ProtectedGridComponent>(grid, out var protection) &&
           protection.PreventExplosions;

    private bool TryGetSmash(GridVehicleMoverComponent mover, EntityUid target, [NotNullWhen(true)] out VehicleSmashRulePrototype? rule)
    {
        if (!_smashRules.TryGetRule(target, out rule) || mover.WeightClass < rule.MinDestroyWeightClass)
            return false;

        return !rule.RequiresDoorUnpowered ||
               !(TryComp<AirlockComponent>(target, out var airlock) && airlock.Powered ||
                 TryComp<FirelockComponent>(target, out var firelock) && firelock.Powered);
    }

    private bool TrySmash(EntityUid uid, GridVehicleMoverComponent mover, EntityUid target, VehicleSmashRulePrototype rule, EntityUid? driver)
    {
        if (TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target))
            return true;

        var coords = Transform(target).Coordinates;
        var damage = new DamageSpecifier();
        damage.DamageDict["Structural"] = rule.Damage;
        damage.DamageDict["Blunt"] = rule.Damage;

        // Сначала общий расчёт урона, включая отмену через BeforeDamageChangedEvent.
        // Только успешный снос даёт право предсказать проезд и замедление.
        // SCM-start
        var dealt = DamageObstacle(uid, target, driver, damage, out var before);
        // SCM-end
        var removed = TerminatingOrDeleted(target) || EntityManager.IsQueuedForDeletion(target);
        if (!removed && (dealt == null || dealt.GetTotal() <= 0))
            return false;

        if (mover.WeightClass < rule.SlowdownBelowWeightClass)
        {
            var contacts = EnsureComp<VehicleRamContactsComponent>(uid);
            contacts.SmashSlowMultiplier = rule.SlowdownMultiplier;
            contacts.SmashSlowUntil = _timing.CurTime + TimeSpan.FromSeconds(rule.SlowdownDuration);
            Dirty(uid, contacts);
        }

        if (_net.IsClient)
        {
            // SCM-start
            SoundSpecifier? material = null;
            if (TryComp<DamageableComponent>(target, out var damaged))
                _smashRules.TryGetDestruction(target, before, damaged.TotalDamage.Float(), out material);
            PredictImpact(uid, target, coords, rule.SmashSound, material);
            // SCM-end
            if (!removed)
                PredictedQueueDel(target);

            return true;
        }

        // Содержимое уцелевшего шкафа высыпаем до удаления.
        if (!removed)
        {
            EmptyBeforeRemoval(target);
            QueueDel(target);
        }

        _audio.PlayPredicted(rule.SmashSound, coords, driver); // SCM
        PlayCollisionSound(uid, target, coords, driver); // SCM
        return true;
    }

    private Vector2 GridVelocityDifference(TransformComponent first, TransformComponent second)
        => _physics.GetLinearVelocity(first.ParentUid, first.LocalPosition) -
           _physics.GetLinearVelocity(second.ParentUid, second.LocalPosition);

    private bool CanPush(GridVehicleMoverComponent mover, GridVehicleMoverComponent pushed,
        TransformComponent first, TransformComponent second)
    {
        return mover.CanPushVehicles && !pushed.Floating &&
               MathF.Abs(mover.CurrentSpeed) <= mover.PushMaxSpeed &&
               MathF.Abs(pushed.CurrentSpeed) <= mover.PushMaxSpeed && pushed.ImpactVelocity == Vector2.Zero &&
               pushed.WeightClass != VehicleWeightClass.Heavy && pushed.WeightClass <= mover.WeightClass &&
               (first.ParentUid == second.ParentUid ||
                GridVelocityDifference(first, second).LengthSquared() <= mover.PushMaxSpeed * mover.PushMaxSpeed);
    }

    private bool TryPush(EntityUid uid, GridVehicleMoverComponent mover, EntityUid target, Vector2 delta)
    {
        if (!TryComp<GridVehicleMoverComponent>(target, out var pushed) ||
            !TryComp<VehicleSeatsComponent>(target, out var pushedSeats))
        {
            return false;
        }

        var xform = Transform(uid);
        var targetXform = Transform(target);
        if (targetXform.Anchored || targetXform.GridUid is not { } grid || targetXform.ParentUid != grid ||
            !CanPush(mover, pushed, xform, targetXform))
            return false;

        var hull = GetHull(target, grid, targetXform);
        if (grid != xform.ParentUid)
            delta = (_transform.GetWorldRotation(xform.ParentUid) - hull.GridRot).RotateVec(delta);

        var position = targetXform.LocalPosition + delta;
        if (!CanOccupy(target, pushed, pushedSeats, hull, position, targetXform.LocalRotation, ignore: uid))
            return false;

        // Обе машины должны пройти один и тот же шаг. Предсказанный Transform
        // откатится с позицией водителя при получении состояния сервера.
        if (_net.IsClient)
            targetXform.ActivelyLerping = false;

        _transform.SetLocalPositionNoLerp(target, position, targetXform);
        if (!_net.IsClient)
            _physics.WakeBody(target);
        return true;
    }

    // При экспоненциальном затухании полный путь равен начальной скорости, делённой на коэффициент затухания.
    private static void ApplyKnockback(GridVehicleMoverComponent mover, Vector2 direction, float speed, float spin, float closing)
    {
        var maxTravel = mover.WeightClass switch
        {
            VehicleWeightClass.Weak => 2f,
            VehicleWeightClass.Light => 0.5f,
            VehicleWeightClass.Medium => 0.25f,
            _ => 0f, // Танк не сдвигается и не разворачивается от удара.
        };
        if (maxTravel == 0f || speed <= 0f)
            return;

        var maxSpeed = maxTravel * ImpactVelocityDamping;
        var strength = MathF.Min(1f, closing / FullImpactSpeed);
        var applied = MathF.Min(speed, maxSpeed * strength);
        var combined = mover.ImpactVelocity + direction * applied;
        if (combined.LengthSquared() > maxSpeed * maxSpeed)
            combined = Vector2.Normalize(combined) * maxSpeed;

        mover.ImpactVelocity = combined;
        mover.ImpactSpinDegrees = Math.Clamp(mover.ImpactSpinDegrees + spin * (applied / speed), -MaxImpactSpinDegrees, MaxImpactSpinDegrees);
    }

    // При встречном ударе первый участник уже мог пройти часть тика, а второй ещё не тормозил.
    private readonly record struct RamMotion(Vector2 Position, Vector2 Forward, Vector2 Velocity);
    private readonly Dictionary<EntityUid, RamMotion> _ramStarts = new();

    private static RamMotion GetRamMotion(GridVehicleMoverComponent mover, Vector2 position, Angle rotation)
    {
        var heading = (rotation - Angle.FromDegrees(mover.DriftDegrees)).ToWorldVec();
        return new RamMotion(position, heading * MathF.Sign(mover.CurrentSpeed),
            heading * mover.CurrentSpeed + mover.ImpactVelocity);
    }

    private RamMotion GetRamMotion(EntityUid uid, GridVehicleMoverComponent mover, TransformComponent xform, bool atStart)
    {
        if (atStart && _ramStarts.TryGetValue(uid, out var motion))
            return motion;

        var (position, rotation) = _transform.GetWorldPositionRotation(xform);
        return GetRamMotion(mover, position, rotation);
    }

    private void RamVehicle(EntityUid uid, GridVehicleMoverComponent mover, Entity<GridVehicleMoverComponent> struck)
    {
        var xform = Transform(uid);
        var otherXform = Transform(struck);
        var other = struck.Comp;
        if (other.Floating || otherXform.GridUid != otherXform.ParentUid || CanPush(mover, other, xform, otherXform))
            return;

        // Сравниваем движения в мировых осях. У неподвижной цели сохраняем скорость удара на текущей пробе.
        var bothMoving = mover.CurrentSpeed != 0f && other.CurrentSpeed != 0f;
        var a = GetRamMotion(uid, mover, xform, bothMoving);
        var b = GetRamMotion(struck, other, otherXform, bothMoving);
        var delta = b.Position - a.Position;
        if (delta.LengthSquared() < 0.001f)
            return;

        var normal = Vector2.Normalize(delta);
        var approach = Vector2.Dot(a.Velocity, normal);
        var opposite = -Vector2.Dot(b.Velocity, normal);
        var closing = approach + opposite;
        if (xform.ParentUid != otherXform.ParentUid)
            closing += Vector2.Dot(GridVelocityDifference(xform, otherXform), normal);
        if (closing <= 0.05f)
            return;

        // Водитель предсказывает свою остановку. Импульс и урон обоих участников выдаёт сервер.
        mover.CurrentSpeed = 0f;
        mover.DriftDegrees = 0f;
        var headOn = approach > 0.05f && opposite > 0.05f;
        var threshold = headOn ? MathF.Min(mover.RamMinSpeed, other.RamMinSpeed) : mover.RamMinSpeed;
        if (_net.IsClient || closing < threshold ||
            (other.HitCooldowns.TryGetValue(uid, out var until) && _timing.CurTime < until) ||
            !TryStartHit(mover, struck))
            return;

        var (mass, inertia, reach) = GetBodyMetrics(uid);
        var (otherMass, otherInertia, otherReach) = GetBodyMetrics(struck);
        var impulse = (1f + ImpactRestitution) * closing / (1f / mass + 1f / otherMass);
        var contact = a.Position + a.Forward * reach;
        if (headOn)
        {
            other.CurrentSpeed = 0f;
            other.DriftDegrees = 0f;
            contact = (contact + (b.Position + b.Forward * otherReach)) * 0.5f;
            ApplyKnockback(mover, -normal, impulse / mass,
                GetSpin(contact - a.Position, -normal * impulse, inertia), closing);
        }

        ApplyKnockback(other, normal, impulse / otherMass,
            GetSpin(contact - b.Position, normal * impulse, otherInertia), closing);
        Dirty(struck);
        Dirty(uid, mover);

        // Каждый корпус вносит свою долю скорости сближения. Рассчитываем оба удара до разрушения обвеса.
        var scale = headOn ? closing / (approach + opposite) : 1f;
        var ownSpeed = headOn ? approach * scale : closing;
        var otherSpeed = headOn ? opposite * scale : 0f;
        var ownWeight = RamWeightFactor(mover, other);
        var otherWeight = RamWeightFactor(other, mover);
        var dealt = ownSpeed * mover.RamStructureDamage * ownWeight * _hardpoints.GetStructureDamageMultiplier(uid);
        var received = headOn
            ? otherSpeed * other.RamStructureDamage * otherWeight * _hardpoints.GetStructureDamageMultiplier(struck)
            : 0f;
        DamageVehicle(struck, uid, dealt, otherSpeed * other.RamHullDamage / otherWeight);
        DamageVehicle(uid, struck, received, ownSpeed * mover.RamHullDamage / ownWeight);
        PlayCollisionSound(uid, struck.Owner);

        var crash = headOn
            ? new VehicleCrashEvent(impulse / mass, -normal)
            : new VehicleCrashEvent(closing, a.Forward);
        RaiseLocalEvent(uid, ref crash);

        var struckCrash = new VehicleCrashEvent(impulse / otherMass, normal);
        RaiseLocalEvent(struck, ref struckCrash);
    }

    private static float RamWeightFactor(GridVehicleMoverComponent source, GridVehicleMoverComponent target)
        => Math.Clamp(1f + 0.25f * ((int) source.WeightClass - (int) target.WeightClass), 0.5f, 2f);

    private void DamageVehicle(EntityUid target, EntityUid origin, float structural, float blunt)
    {
        var damage = new DamageSpecifier();
        if (structural > 0f)
            damage.DamageDict["Structural"] = structural;
        if (blunt > 0f)
            damage.DamageDict["Blunt"] = blunt;
        _damageable.TryChangeDamage(target, damage, true, origin: origin);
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

        // SCM-start
        var decay = MathF.Exp(-ImpactVelocityDamping * frameTime);
        var delta = (-hull.GridRot).RotateVec(mover.ImpactVelocity) * ((1f - decay) / ImpactVelocityDamping);
        var turn = mover.ImpactSpinDegrees * frameTime;
        var steps = ProbeCount(mover, hull, delta.Length(), turn);
        for (var i = 0; i < steps; i++)
        {
            if (delta != Vector2.Zero)
            {
                var step = delta / steps;
                var target = position + step;
                if (!Probe(uid, mover, seats, hull, target, rotation, false, out var resolved, step))
                {
                    delta = mover.ImpactVelocity = Vector2.Zero;
                }
                else
                {
                    if (resolved != target)
                    {
                        // Потерянная часть шага направлена по нормали. Гасим её и у остатка импульса.
                        var normal = Vector2.Normalize(target - resolved);
                        delta -= normal * Vector2.Dot(delta, normal);
                        var worldNormal = hull.GridRot.RotateVec(normal);
                        mover.ImpactVelocity -= worldNormal * Vector2.Dot(mover.ImpactVelocity, worldNormal);
                    }

                    position = resolved;
                }
            }

            if (turn != 0f)
            {
                var desired = rotation + Angle.FromDegrees(turn / steps);
                if (CanOccupy(uid, mover, seats, hull, position, desired))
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
        // SCM-end

        mover.ImpactVelocity *= decay;
        if (mover.ImpactVelocity.LengthSquared() < MinImpactVelocity * MinImpactVelocity)
            mover.ImpactVelocity = Vector2.Zero;

        mover.ImpactSpinDegrees *= MathF.Exp(-ImpactSpinDamping * frameTime);
        if (MathF.Abs(mover.ImpactSpinDegrees) < MinImpactSpinDegrees)
            mover.ImpactSpinDegrees = 0f;

        _physics.WakeBody(uid);
        return true;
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

    // SCM-start
    private void Demolish(EntityUid vehicle, HardpointSlotsComponent mounts, EntityUid target, EntityUid? driver)
    {
        // Прогрев сбрасываем при смене цели или выходе из контакта. Подшаги движения не умножают урон.
        var now = _timing.CurTime;
        if (mounts.PlowTarget != target || now - mounts.LastPlowContact > TimeSpan.FromSeconds(0.15))
        {
            mounts.PlowTarget = target;
            mounts.NextDemolition = now + TimeSpan.FromSeconds(0.5);
        }

        mounts.LastPlowContact = now;
        if (now < mounts.NextDemolition)
            return;

        const float interval = 0.1f;
        mounts.NextDemolition = now + TimeSpan.FromSeconds(interval);
        var damage = new DamageSpecifier();
        damage.DamageDict["Structural"] = mounts.DemolitionDps * interval;
        DamageObstacle(vehicle, target, driver, damage, out _);
    }
    // SCM-end

    // -- Таран: строение получает урон по скорости, сама машина тоже, после чего она упирается и встаёт
    private void Ram(EntityUid uid, GridVehicleMoverComponent mover, EntityUid target, EntityUid? driver,
        bool damageObstacle = true, float plow = 1f) // SCM
    {
        if (TryComp<GridVehicleMoverComponent>(target, out var struck))
        {
            RamVehicle(uid, mover, (target, struck));
            return;
        }

        // SCM-start
        var incomingSpeed = mover.CurrentSpeed; // Поломка корпуса обнуляет скорость до выброса экипажа.
        var speed = MathF.Abs(incomingSpeed);
        if (speed < mover.RamMinSpeed || !TryStartPredictedHit(uid, target))
            return;

        if (damageObstacle && !IsProtectedGrid(Transform(target)) &&
            HasComp<DamageableComponent>(target) && !_tag.HasTag(target, SmashIgnoreTag) &&
            (!_net.IsClient || _smashRules.CanPredictDestruction(target)))
        {
            var damage = new DamageSpecifier();
            damage.DamageDict["Structural"] = speed * mover.RamStructureDamage * _hardpoints.GetStructureDamageMultiplier(uid) * plow;
            var dealt = DamageObstacle(uid, target, driver, damage, out var before);

            // Обычный удар всё равно останавливает машину. Убираем разрушенное
            // препятствие до следующего шага, не дожидаясь сетевого удаления.
            if (_net.IsClient && dealt != null && TryComp<DamageableComponent>(target, out var damaged) &&
                _smashRules.TryGetDestruction(target, before, damaged.TotalDamage.Float(), out var material))
            {
                PredictImpact(uid, target, Transform(target).Coordinates, material: material);
                PredictedQueueDel(target);
                return;
            }
        }

        if (_net.IsClient)
        {
            PredictImpact(uid, target);
            return;
        }
        // SCM-end

        DamageHull(uid, speed * mover.RamHullDamage, target);
        PlayCollisionSound(uid, target, driver: driver); // SCM

        var crash = new VehicleCrashEvent(speed, _transform.GetWorldRotation(uid).ToWorldVec() * MathF.Sign(incomingSpeed)); // SCM
        RaiseLocalEvent(uid, ref crash);
    }

    private void EmptyBeforeRemoval(EntityUid target)
    {
        if (!TryComp<ContainerManagerComponent>(target, out var manager))
            return;

        foreach (var container in _container.GetAllContainers(target, manager))
            _container.EmptyContainer(container, true);
    }

    private void Crush(EntityUid uid, GridVehicleMoverComponent mover, Entity<VehicleCrushableComponent> target, EntityUid? driver)
    {
        // Предсказываем и потерю скорости, и удаление. Иначе следующая проба упрётся
        // в тот же объект уже на скорости ниже порога тарана.
        mover.CurrentSpeed *= mover.CrushSpeedRetention ?? target.Comp.SpeedMultiplier;
        if (_net.IsClient)
        {
            PredictImpact(uid, target.Owner, Transform(target).Coordinates, target.Comp.Sound); // SCM
            PredictedQueueDel(target.Owner);
            return;
        }

        _ramStarts.Remove(uid);
        EmptyBeforeRemoval(target.Owner);
        var coords = Transform(target).Coordinates;
        _audio.PlayPredicted(target.Comp.Sound, coords, driver); // SCM
        if ((target.Comp.RamDrop ?? target.Comp.Drop) is { } drop)
            Spawn(drop, coords);

        QueueDel(target);
        DamageHull(uid, target.Comp.HullDamage * mover.CrushHullDamageScale, target);
        PlayCollisionSound(uid, target.Owner, coords, driver); // SCM
    }

    private void HitMob(EntityUid uid, GridVehicleMoverComponent mover, EntityUid mob, float contactSpeed,
        Vector2 hullPos, Angle hullRot)
    {
        var speed = MathF.Abs(contactSpeed);
        var sign = MathF.Sign(contactSpeed);
        var hit = speed >= mover.RamMinSpeed;
        if (hit)
        {
            if (!TryStartPredictedHit(uid, mob)) // SCM
                return;

            mover.CurrentSpeed *= mover.MobRamSpeedMultiplier;
        }

        if (_net.IsClient)
            return;

        // SCM-start
        var xform = Transform(mob);
        var pose = _physics.GetPhysicsTransform(mob, xform);
        var right = hullRot.RotateVec(Vector2.UnitX);
        var side = Vector2.Dot(pose.Position - hullPos, right) >= 0f ? 1f : -1f;
        var push = right * side * MobPushDistance;
        if (CanPushMob(uid, mob, xform.MapID, pose, push))
            _transform.SetWorldPosition(mob, pose.Position + push);
        // SCM-end

        if (!hit)
            return;

        _ramStarts.Remove(uid);
        var damage = new DamageSpecifier();
        damage.DamageDict["Blunt"] = speed * mover.MobRamDamage;
        _damageable.TryChangeDamage(mob, damage, origin: uid);
        _stun.TryKnockdown(mob, TimeSpan.FromSeconds(mover.MobKnockdownTime), true);

        var forward = hullRot.ToWorldVec() * sign;
        var direction = Vector2.Normalize(forward + right * side * mover.MobThrowSideRatio);
        var distance = Math.Clamp(speed * mover.MobThrowDistancePerSpeed, mover.MobThrowMinDistance, mover.MobThrowMaxDistance);
        _throwing.TryThrow(mob, direction * distance, MathF.Max(speed, mover.MobThrowMinSpeed), uid,
            pushbackRatio: 0f, recoil: false, playSound: false, doSpin: false);

        DamageHull(uid, mover.MobCollisionHullDamage, mob);

        if (TryComp<VehicleSoundComponent>(uid, out var sound))
            _audio.PlayPvs(sound.MobCollisionSound, uid);
    }

    // SCM-start
    private readonly struct MobPushCheck(EntityUid vehicle) : IFixtureQueryCallback<EntityUid>
    {
        public bool Invoke(ref EntityUid mob, in FixtureProxy other)
            => other.Entity == mob || other.Entity == vehicle || !other.Body.CanCollide;
    }

    private bool CanPushMob(EntityUid vehicle, EntityUid mob, MapId map, PhysicsTransform pose, Vector2 push)
    {
        if (!_fixturesQuery.TryComp(mob, out var fixtures))
            return false;

        var check = new MobPushCheck(vehicle);
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard)
                continue;

            var query = new FixtureQueryArgs(new QueryFilter
            {
                MaskBits = fixture.CollisionMask,
                LayerBits = fixture.CollisionLayer,
            });

            if (fixture.Shape is PhysShapeCircle circle)
            {
                // След круга при сдвиге — отрезок с радиусом, включая обе конечные точки.
                _mobPushPath.Vertices[1] = push;
                _mobPushPath.Radius = circle.Radius;
                var origin = new PhysicsTransform(PhysicsTransform.Mul(pose, circle.Position), 0f);
                if (!_lookup.ForEachFixtureIntersecting(map, _mobPushPath, origin, ref mob, check, query))
                    return false;

                continue;
            }

            // Для некруглых тел проверяем габариты каждой части на всём пути.
            for (var i = 0; i < fixture.Shape.ChildCount; i++)
            {
                var bounds = fixture.Shape.ComputeAABB(pose, i);
                if (!_lookup.ForEachFixtureIntersecting(map, bounds.Union(bounds.Translated(push)), ref mob, check, query))
                    return false;
            }
        }

        return true;
    }

    private bool TryStartPredictedHit(EntityUid uid, EntityUid target)
    {
        var contacts = EnsureComp<VehicleRamContactsComponent>(uid);
        if (!TryStartCooldown(contacts.Hits, GetNetEntity(target), HitCooldown))
            return false;

        Dirty(uid, contacts);
        return true;
    }

    private bool TryStartHit(GridVehicleMoverComponent mover, EntityUid target)
        => TryStartCooldown(mover.HitCooldowns, target, HitCooldown);

    private bool TryStartCooldown<T>(Dictionary<T, TimeSpan> cooldowns, T target, TimeSpan delay) where T : notnull
    {
        var now = _timing.CurTime;
        if (cooldowns.TryGetValue(target, out var until) && now < until)
            return false;

        if (cooldowns.Count >= HitCooldownPruneCount)
        {
            foreach (var (hit, end) in cooldowns)
            {
                if (now >= end)
                    cooldowns.Remove(hit);
            }
        }

        cooldowns[target] = now + delay;
        return true;
    }
    // SCM-end

    private void DamageHull(EntityUid uid, float amount, EntityUid origin)
    {
        if (amount <= 0f)
            return;

        var hull = new DamageSpecifier();
        hull.DamageDict["Blunt"] = amount;
        _damageable.TryChangeDamage(uid, hull, true, origin: origin);
    }

    // SCM-start
    private (EntityUid Vehicle, EntityUid Target, EntityUid? Driver, float Before) _activeSmash;

    private DamageSpecifier? DamageObstacle(EntityUid vehicle, EntityUid target, EntityUid? driver,
        DamageSpecifier damage, out float before)
    {
        // PlaySoundBehavior вызывается синхронно внутри TryChangeDamage.
        before = CompOrNull<DamageableComponent>(target)?.TotalDamage.Float() ?? 0f;
        var previous = _activeSmash;
        _activeSmash = (vehicle, target, driver, before);
        try
        {
            return _damageable.TryChangeDamage(target, damage, true, origin: vehicle);
        }
        finally
        {
            _activeSmash = previous;
        }
    }

    public EntityUid? PredictedBreakDriver(EntityUid vehicle, EntityUid target, SoundSpecifier actual)
    {
        if (_activeSmash.Vehicle != vehicle || _activeSmash.Target != target || _activeSmash.Driver == null ||
            !TryComp<DamageableComponent>(target, out var damage))
            return null;

        _smashRules.TryGetDestruction(target, _activeSmash.Before, damage.TotalDamage.Float(), out var predicted);
        return (predicted, actual) switch
        {
            (SoundCollectionSpecifier a, SoundCollectionSpecifier b) when a.Collection == b.Collection => _activeSmash.Driver,
            (SoundPathSpecifier a, SoundPathSpecifier b) when a.Path == b.Path => _activeSmash.Driver,
            _ => null
        };
    }

    private readonly Dictionary<(EntityUid Vehicle, EntityUid Target, bool Break), TimeSpan> _predictedImpacts = new();
    private readonly List<(EntityUid Vehicle, EntityUid Target, EntityCoordinates? Coords,
        SoundSpecifier? Smash, SoundSpecifier? Material)> _pendingImpacts = new();

    private void PredictImpact(EntityUid vehicle, EntityUid target, EntityCoordinates? coords = null,
        SoundSpecifier? smash = null, SoundSpecifier? material = null)
    {
        // При коррекции первый контакт иногда приходится на переигрываемый тик.
        // В этот момент PlayPredicted ничего не воспроизводит. Дождёмся текущего тика.
        if (TryStartCooldown(_predictedImpacts, (vehicle, target, coords != null), HitCooldown))
            _pendingImpacts.Add((vehicle, target, coords, smash, material));
    }

    private void FlushPredictedImpacts()
    {
        if (_pendingImpacts.Count == 0 || !_timing.IsFirstTimePredicted)
            return;

        foreach (var (vehicle, target, coords, smash, material) in _pendingImpacts)
        {
            if (_player.LocalEntity is not { } driver ||
                !TryComp<VehicleSeatsComponent>(vehicle, out var seats) || seats.Driver != driver)
                continue;

            if (coords is { } pos)
            {
                if (!pos.IsValid(EntityManager))
                    continue;

                _audio.PlayPredicted(material, pos, driver);
                _audio.PlayPredicted(smash, pos, driver);
            }

            PlayCollisionSound(vehicle, target, coords, driver);
        }

        _pendingImpacts.Clear();
    }

    private void PlayCollisionSound(EntityUid uid, EntityUid target, EntityCoordinates? position = null, EntityUid? driver = null)
    {
        if (!TryComp<VehicleSoundComponent>(uid, out var sound) || sound.CollisionSound == null ||
            !TryStartCooldown(sound.CollisionSoundCooldowns, target, TimeSpan.FromSeconds(sound.CollisionSoundCooldown)))
            return;

        var impact = position is { } coords
            ? _audio.PlayPredicted(sound.CollisionSound, coords, driver)
            : _audio.PlayPredicted(sound.CollisionSound, uid, driver);
        // На защищённой постройке есть только контакт, разрушения нет.
        // Водитель и пассажиры должны слышать этот удар через стенку салона.
        if (position == null && (HasComp<GodmodeComponent>(target) || IsProtectedGrid(Transform(target))) &&
            TryGetSmash(Comp<GridVehicleMoverComponent>(uid), target, out _))
            return;

        _vehicleSeats.MarkCabinSound(uid, impact?.Entity);
    }
    // SCM-end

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
