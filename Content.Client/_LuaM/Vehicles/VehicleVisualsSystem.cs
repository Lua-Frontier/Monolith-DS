/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Client.Gameplay;
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Buckle.Components;
using Robust.Client.Audio;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._LuaM.Vehicles;

public sealed partial class VehicleVisualsSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;

    private static readonly EntProtoId InteriorVisual = "LuaMVehicleInteriorVisual";
    private static readonly EntProtoId TurretVisual = "LuaMVehicleTurretVisual";
    private const float TurretVisualCatchUp = 1.5f;
    private const float TurretVisualSnapDegrees = 45f;
    private const float HoverDelay = 0.15f;
    private const float HoverSearchRange = 5f;

    private readonly Dictionary<EntityUid, VisualState> _states = new();
    private readonly Dictionary<EntityUid, VisualState> _riderStates = new();
    private readonly HashSet<EntityUid> _hovered = new();

    // -- Пассажиров прячем под непрозрачным кузовом и сдвигаем их спрайты к сиденьям текущего ракурса
    // LuaM-start
    private readonly record struct RiderPose(Vector2 Offset, Angle Rotation, bool NoRotation,
        bool OverrideDirection, Direction Direction);
    private readonly Dictionary<EntityUid, RiderPose> _shifted = new();
    // LuaM-end
    private readonly HashSet<EntityUid> _hidden = new();
    private readonly HashSet<EntityUid> _seen = new();
    private readonly List<EntityUid> _restore = new();

    private sealed class VisualState
    {
        public EntityUid? Interior;
        public EntityUid? Overlay;
        // LuaM-start
        public bool HeadlightsEnabled;
        public bool HasHeadlights;
        public bool HasTailLights;
        public float TailLightAlpha;
        public float WindowProgress;
        public bool? WindowTarget;
        public EntityUid? WindowStream;
        // LuaM-end
        public EntityUid? Turret;
        public float Fade;
        public float HoverTime;
        public float LeaveTime;
        public Angle TurretRotation;
        public string? TurretBase;
        public string? TurretWeapon;
    }

    public override void Initialize()
    {
        base.Initialize();

        UpdatesAfter.Add(typeof(TransformSystem));

        // LuaM-start
        SubscribeLocalEvent<VehiclePaintComponent, ComponentStartup>(OnPaintStartup);
        SubscribeLocalEvent<VehiclePaintComponent, AfterAutoHandleStateEvent>(OnPaintChanged);
        // LuaM-end
        SubscribeLocalEvent<VehicleInteriorComponent, ComponentStartup>(OnInteriorStartup);
        SubscribeLocalEvent<VehicleInteriorComponent, ComponentShutdown>(OnInteriorShutdown);
        SubscribeLocalEvent<VehicleRiderVisualsComponent, ComponentStartup>(OnRiderStartup);
        SubscribeLocalEvent<VehicleRiderVisualsComponent, ComponentShutdown>(OnRiderShutdown);
        SubscribeLocalEvent<HardpointSlotsComponent, HardpointsChangedEvent>(OnHardpointsChanged);
        SubscribeLocalEvent<HardpointSlotsComponent, ComponentStartup>(OnHardpointsStartup);
    }

    // LuaM-start
    private void OnPaintStartup(Entity<VehiclePaintComponent> ent, ref ComponentStartup args) => ApplyPaint(ent);

    private void OnPaintChanged(Entity<VehiclePaintComponent> ent, ref AfterAutoHandleStateEvent args) => ApplyPaint(ent);

    private void ApplyPaint(Entity<VehiclePaintComponent> ent)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        Tint(ent.Comp.Layers, ent.Comp.Tint);
        Tint(ent.Comp.AccentLayers, Color.InterpolateBetween(Color.White, ent.Comp.Tint, 0.75f));

        void Tint(string[] layers, Color color)
        {
            foreach (var key in layers)
            {
                if (_sprite.TryGetLayer((ent.Owner, sprite), key, out var layer, true))
                    _sprite.LayerSetColor(layer, color.WithAlpha(layer.Color.A));
            }
        }
    }
    // LuaM-end

    private void OnInteriorStartup(Entity<VehicleInteriorComponent> ent, ref ComponentStartup args)
    {
        var state = new VisualState();
        _states[ent] = state;

        // LuaM-start
        FindLights(ent, state);
        // LuaM-end

        var coords = new EntityCoordinates(ent, Vector2.Zero);
        var interior = Spawn(InteriorVisual, coords);
        if (TryComp<SpriteComponent>(interior, out var interiorSprite))
        {
            if (TryComp<SpriteComponent>(ent, out var hull))
                _sprite.SetScale((interior, interiorSprite), hull.Scale);

            _sprite.LayerSetRsi((interior, interiorSprite), 0, new ResPath(ent.Comp.Sprite), ent.Comp.State);
            _sprite.SetVisible((interior, interiorSprite), false);
        }

        state.Interior = interior;

        if (HasComp<VehicleTurretComponent>(ent))
            state.Turret = Spawn(TurretVisual, coords);
    }

    // -- При удалении машины дочерние визуалы уже удалены вместе с ней, повторно их не трогаем
    private void OnInteriorShutdown(Entity<VehicleInteriorComponent> ent, ref ComponentShutdown args)
    {
        if (!_states.Remove(ent, out var state))
            return;

        _audio.Stop(state.WindowStream);
        if (state.Interior is { } interior && !TerminatingOrDeleted(interior))
            QueueDel(interior);

        if (state.Turret is { } turret && !TerminatingOrDeleted(turret))
            QueueDel(turret);
    }

    private void OnRiderStartup(Entity<VehicleRiderVisualsComponent> ent, ref ComponentStartup args)
    {
        var hasTurret = HasComp<VehicleTurretComponent>(ent);
        if (ent.Comp.OverlayVisual == null && ent.Comp.InteriorVisual == null && !hasTurret)
            return;

        var state = new VisualState();
        _riderStates[ent] = state;
        var coords = new EntityCoordinates(ent, Vector2.Zero);

        // LuaM-start
        if (ent.Comp.OverlayVisual is { } overlayProto)
        {
            var overlay = Spawn(overlayProto, coords);
            state.Overlay = overlay;
            FindLights(overlay, state);
        }
        // LuaM-end

        if (ent.Comp.InteriorVisual is { } interiorProto)
        {
            var interior = Spawn(interiorProto, coords);
            if (TryComp<SpriteComponent>(interior, out var interiorSprite))
                _sprite.SetVisible((interior, interiorSprite), false);

            state.Interior = interior;
        }

        if (hasTurret)
            state.Turret = Spawn(TurretVisual, coords);
    }

    private void OnRiderShutdown(Entity<VehicleRiderVisualsComponent> ent, ref ComponentShutdown args)
    {
        if (!_riderStates.Remove(ent, out var state))
            return;

        if (state.Overlay is { } overlay && !TerminatingOrDeleted(overlay))
            QueueDel(overlay);

        if (state.Interior is { } interior && !TerminatingOrDeleted(interior))
            QueueDel(interior);

        if (state.Turret is { } turret && !TerminatingOrDeleted(turret))
            QueueDel(turret);
    }

    private void OnHardpointsStartup(Entity<HardpointSlotsComponent> ent, ref ComponentStartup args)
    {
        UpdateHullLayers(ent);
    }

    private void OnHardpointsChanged(Entity<HardpointSlotsComponent> ent, ref HardpointsChangedEvent args)
    {
        UpdateHullLayers(ent);
    }

    private void UpdateHullLayers(Entity<HardpointSlotsComponent> ent)
    {
        if (!TryComp<SpriteComponent>(ent, out var sprite))
            return;

        foreach (var slot in ent.Comp.Slots)
        {
            if (slot.VisualLayer is not { } layerKey || !_sprite.LayerMapTryGet((ent, sprite), layerKey, out var layer, false))
                continue;

            var item = _hardpoints.GetSlotItem(ent, slot.Id);
            if (item != null && TryComp<HardpointItemComponent>(item, out var hardpoint) && hardpoint.VisualState is { } state)
            {
                _sprite.LayerSetRsiState((ent, sprite), layer, state);
                _sprite.LayerSetVisible((ent, sprite), layer, true);
            }
            else
            {
                _sprite.LayerSetVisible((ent, sprite), layer, false);
            }
        }
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        if (_states.Count > 0 || _riderStates.Count > 0)
            UpdateHovered();

        var eyeRot = _eye.CurrentEye.Rotation;

        var query = EntityQueryEnumerator<VehicleInteriorComponent, SpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var interior, out var sprite, out var xform))
        {
            if (!_states.TryGetValue(uid, out var state))
                continue;

            // LuaM-start
            UpdateLights(uid, uid, state);
            if (TryComp<VehicleWindowsComponent>(uid, out var windows))
                UpdateWindows(uid, sprite, state, windows, frameTime);

            var shown = UpdateFade(uid, sprite, state, interior.FadeRate, interior.FadedAlpha, frameTime, interior.FadeLayers);
            // LuaM-end

            var (worldPos, worldRot) = _transform.GetWorldPositionRotation(xform);
            var hullDir = VehicleTurretSystem.GetSpriteDirection(worldRot + eyeRot, SpriteComponent.DirectionBias);

            if (state.Turret is { } turretEnt)
                UpdateTurret(uid, xform, worldRot, state, turretEnt, hullDir, frameTime); // LuaM

            if (TryComp<StrapComponent>(uid, out var strap) && strap.BuckledEntities.Count > 0)
                UpdateOccupants(interior, strap, shown, worldPos, sprite.Scale, GetImageRotation(sprite, worldRot, hullDir, eyeRot), hullDir, eyeRot);
        }

        UpdateRiders(eyeRot, frameTime);
        RestoreUnseen();
    }

    // -- Пока машина поворачивается, её силуэт пробегает под курсором: короткие касания не должны мигать прозрачностью
    private bool UpdateFade(EntityUid uid, SpriteComponent sprite, VisualState state, float fadeRate,
        float fadedAlpha, float frameTime, string[]? fadeLayers = null) // LuaM
    {
        if (_hovered.Contains(uid))
        {
            state.HoverTime += frameTime;
            state.LeaveTime = 0f;
        }
        else if ((state.LeaveTime += frameTime) >= HoverDelay)
        {
            state.HoverTime = 0f;
        }

        var target = state.HoverTime >= HoverDelay ? 1f : 0f;
        var previousFade = state.Fade; // LuaM
        state.Fade = target > state.Fade
            ? MathF.Min(target, state.Fade + fadeRate * frameTime)
            : MathF.Max(target, state.Fade - fadeRate * frameTime);

        var hullAlpha = MathHelper.Lerp(1f, fadedAlpha, state.Fade);
        // LuaM-start
        if (fadeLayers is { Length: > 0 })
        {
            // Слои кузова и колёс остаются непрозрачными, в том числе во время движения.
            if (previousFade != state.Fade)
            {
                foreach (var key in fadeLayers)
                {
                    if (_sprite.TryGetLayer((uid, sprite), key, out var layer, true))
                        _sprite.LayerSetColor(layer, layer.Color.WithAlpha(hullAlpha));
                }
            }
        }
        else if (!MathHelper.CloseTo(sprite.Color.A, hullAlpha))
        {
            _sprite.SetColor((uid, sprite), sprite.Color.WithAlpha(hullAlpha));
        }
        // LuaM-end

        if (state.Overlay is { } overlay && TryComp<SpriteComponent>(overlay, out var overlaySprite) &&
            !MathHelper.CloseTo(overlaySprite.Color.A, hullAlpha))
        {
            _sprite.SetColor((overlay, overlaySprite), overlaySprite.Color.WithAlpha(hullAlpha));
        }

        // LuaM — при открытых окнах салон и экипаж видны через проёмы. Крыша бледнеет только при наведении.
        var shown = state.Fade > 0f || MathF.Round(state.WindowProgress) > 0f;
        if (state.Interior is { } interiorEnt && TryComp<SpriteComponent>(interiorEnt, out var interiorSprite) &&
            interiorSprite.Visible != shown)
        {
            _sprite.SetColor((interiorEnt, interiorSprite), interiorSprite.Color.WithAlpha(1f));
            _sprite.SetVisible((interiorEnt, interiorSprite), shown);
        }

        return shown;
    }

    private void UpdateWindows(EntityUid uid, SpriteComponent sprite, VisualState state, VehicleWindowsComponent windows, float frameTime)
    {
        const int steps = 4;
        const float duration = 0.4f;
        var open = windows.Open;
        var previous = (int) MathF.Round(state.WindowProgress);

        // При первом появлении машины сразу показываем положение стекла без звука.
        if (state.WindowTarget == null)
            state.WindowProgress = open ? steps : 0f;
        else if (state.WindowTarget != open)
        {
            state.WindowStream = _audio.Stop(state.WindowStream);
            var sound = open ? windows.LowerSound : windows.RaiseSound;
            // При реверсе оставляем только часть записи до конца хода.
            var offset = (open ? state.WindowProgress : steps - state.WindowProgress) * duration / steps;
            if (sound != null && offset < duration)
            {
                var parameters = sound.Params.WithPlayOffset(offset).WithMaxDistance(6f);
                state.WindowStream = _audio.PlayEntity(sound, Filter.Local(), uid, false, parameters)?.Entity;
            }
        }

        state.WindowTarget = open;
        state.WindowProgress = Math.Clamp(state.WindowProgress + (open ? 1f : -1f) * frameTime * steps / duration, 0f, steps);
        var current = (int) MathF.Round(state.WindowProgress);
        if (previous != current && _sprite.LayerMapTryGet((uid, sprite), "windows", out var layer, false))
            _sprite.LayerSetRsiState((uid, sprite), layer, $"window_{current}");
    }

    private static Angle GetImageRotation(SpriteComponent sprite, Angle worldRot, Direction hullDir, Angle eyeRot)
    {
        return sprite.NoRotation ? -eyeRot : worldRot - hullDir.ToAngle();
    }

    private void UpdateOccupants(
        VehicleInteriorComponent interior,
        StrapComponent strap,
        bool shown,
        Vector2 hullPos,
        Vector2 hullScale,
        Angle imageRot,
        Direction hullDir,
        Angle eyeRot)
    {
        interior.SeatOffsets.TryGetValue(hullDir, out var seats);

        foreach (var occupant in strap.BuckledEntities)
        {
            if (!TryComp<SpriteComponent>(occupant, out var sprite))
                continue;

            _seen.Add(occupant);

            SetOccupantVisible(occupant, sprite, shown); // LuaM
            ShiftToSeat(occupant, sprite, seats, hullPos, hullScale, imageRot, hullDir, eyeRot); // LuaM
        }
    }

    // LuaM-start
    private void ShiftToSeat(EntityUid occupant, SpriteComponent sprite, List<Vector2>? seats, Vector2 hullPos,
        Vector2 hullScale, Angle imageRot, Direction hullDir, Angle eyeRot)
    {
        if (seats == null ||
            !TryComp<VehicleOccupantComponent>(occupant, out var seat) ||
            seat.Seat < 0 || seat.Seat >= seats.Count)
        {
            return;
        }

        if (!_shifted.TryGetValue(occupant, out var original))
        {
            original = new RiderPose(sprite.Offset, sprite.Rotation, sprite.NoRotation,
                sprite.EnableDirectionOverride, sprite.DirectionOverride);
            _shifted[occupant] = original;
        }

        // Берём тот же кадр RSI, что у корпуса. Доворачиваем его на остаточный угол
        // вокруг центра сиденья, включая исходное смещение спрайта персонажа.
        sprite.NoRotation = true;
        sprite.EnableDirectionOverride = true;
        sprite.DirectionOverride = hullDir;
        var tilt = (imageRot + eyeRot).Reduced();
        var target = hullPos + imageRot.RotateVec(seats[seat.Seat] * hullScale / VehicleTurretSystem.PixelsPerMeter + original.Offset);
        var offset = eyeRot.RotateVec(target - _transform.GetWorldPosition(occupant));
        if (!sprite.Offset.EqualsApprox(offset, 0.0001))
            _sprite.SetOffset((occupant, sprite), offset);
        if (!sprite.Rotation.EqualsApprox(tilt + original.Rotation))
            _sprite.SetRotation((occupant, sprite), tilt + original.Rotation);
    }
    // LuaM-end

    // LuaM-start
    private void FindLights(EntityUid visual, VisualState state)
    {
        if (!TryComp<SpriteComponent>(visual, out var sprite))
            return;

        state.HasHeadlights = _sprite.LayerMapTryGet((visual, sprite), "headlights", out _, false);
        state.HasTailLights = _sprite.LayerMapTryGet((visual, sprite), "taillights", out _, false);
    }

    private void UpdateLights(EntityUid vehicle, EntityUid visual, VisualState state)
    {
        if (!state.HasHeadlights && !state.HasTailLights)
            return;

        const float runningAlpha = 0.36f;
        var enabled = TryComp<VehicleSpotlightComponent>(vehicle, out var light) && light.Enabled;
        var braking = state.HasTailLights && TryComp<GridVehicleMoverComponent>(vehicle, out var mover) &&
                      !mover.Floating && (mover.Braking || mover.Handbrake);
        var tailAlpha = braking ? 1f : (enabled && state.HasTailLights ? runningAlpha : 0f);
        if (state.HeadlightsEnabled == enabled && state.TailLightAlpha == tailAlpha)
            return;

        if (!TryComp<SpriteComponent>(visual, out var sprite))
            return;

        if (state.HasHeadlights && state.HeadlightsEnabled != enabled &&
            _sprite.TryGetLayer((visual, sprite), "headlights", out var lamps, false))
            _sprite.LayerSetVisible(lamps, enabled);

        if (state.TailLightAlpha != tailAlpha &&
            _sprite.TryGetLayer((visual, sprite), "taillights", out var rear, false))
        {
            _sprite.LayerSetColor(rear, rear.Color.WithAlpha(tailAlpha));
            _sprite.LayerSetVisible(rear, tailAlpha > 0f);
        }

        state.HeadlightsEnabled = enabled;
        state.TailLightAlpha = tailAlpha;
    }
    // LuaM-end

    private void UpdateRiders(Angle eyeRot, float frameTime)
    {
        var query = EntityQueryEnumerator<VehicleRiderVisualsComponent, SpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var riders, out var sprite, out var xform))
        {
            var (worldPos, worldRot) = _transform.GetWorldPositionRotation(xform);
            var hullDir = VehicleTurretSystem.GetSpriteDirection(worldRot + eyeRot, SpriteComponent.DirectionBias);
            var depth = (int) (hullDir is Direction.East or Direction.West ? riders.SideDrawDepth : riders.FrontDrawDepth);
            if (sprite.DrawDepth != depth)
                _sprite.SetDrawDepth((uid, sprite), depth);

            if (_riderStates.TryGetValue(uid, out var state))
            {
                // LuaM-start
                if (state.Overlay is { } overlay)
                    UpdateLights(uid, overlay, state);
                // LuaM-end

                if (state.Interior is { } interiorEnt)
                {
                    UpdateFade(uid, sprite, state, riders.FadeRate, riders.FadedAlpha, frameTime);
                    if (TryComp<SpriteComponent>(interiorEnt, out var interiorSprite) && interiorSprite.DrawDepth != depth - 1)
                        _sprite.SetDrawDepth((interiorEnt, interiorSprite), depth - 1);
                }

                if (state.Turret is { } turretEnt)
                    UpdateTurret(uid, xform, worldRot, state, turretEnt, hullDir, frameTime); // LuaM
            }

            if (!TryComp<StrapComponent>(uid, out var strap) || strap.BuckledEntities.Count == 0)
                continue;

            riders.SeatOffsets.TryGetValue(hullDir, out var seats);
            var imageRot = GetImageRotation(sprite, worldRot, hullDir, eyeRot);
            foreach (var occupant in strap.BuckledEntities)
            {
                if (!TryComp<SpriteComponent>(occupant, out var occupantSprite))
                    continue;

                _seen.Add(occupant);
                SetOccupantVisible(occupant, occupantSprite, true); // LuaM
                ShiftToSeat(occupant, occupantSprite, seats, worldPos, sprite.Scale, imageRot, hullDir, eyeRot); // LuaM
            }
        }
    }

    // LuaM-start
    private void SetOccupantVisible(EntityUid occupant, SpriteComponent sprite, bool visible)
    {
        if (visible)
        {
            if (_hidden.Remove(occupant))
                _sprite.SetVisible((occupant, sprite), true);
        }
        else if (sprite.Visible)
        {
            _hidden.Add(occupant);
            _sprite.SetVisible((occupant, sprite), false);
        }
    }
    // LuaM-end

    private void RestoreUnseen()
    {
        _restore.Clear();
        foreach (var occupant in _hidden)
        {
            if (!_seen.Contains(occupant))
                _restore.Add(occupant);
        }

        foreach (var occupant in _restore)
        {
            _hidden.Remove(occupant);
            if (TryComp<SpriteComponent>(occupant, out var sprite))
                _sprite.SetVisible((occupant, sprite), true);
        }

        _restore.Clear();
        foreach (var occupant in _shifted.Keys)
        {
            if (!_seen.Contains(occupant))
                _restore.Add(occupant);
        }

        foreach (var occupant in _restore)
        {
            _shifted.Remove(occupant, out var original);
            if (TryComp<SpriteComponent>(occupant, out var sprite))
            {
                // LuaM-start
                sprite.NoRotation = original.NoRotation;
                sprite.EnableDirectionOverride = original.OverrideDirection;
                sprite.DirectionOverride = original.Direction;
                _sprite.SetRotation((occupant, sprite), original.Rotation);
                _sprite.SetOffset((occupant, sprite), original.Offset);
                // LuaM-end
            }
        }

        _seen.Clear();
    }

    private void UpdateHovered()
    {
        _hovered.Clear();

        if (_ui.CurrentlyHovered is not IViewportControl vp ||
            !_input.MouseScreenPosition.IsValid ||
            _state.CurrentState is not GameplayStateBase gameplay)
        {
            return;
        }

        var coords = vp.PixelToMap(_input.MouseScreenPosition.Position);
        if (coords.MapId == MapId.Nullspace || !IsVehicleNear(coords))
            return;

        foreach (var ent in gameplay.GetClickableEntities(coords, false))
        {
            if (IsHoverable(ent))
                _hovered.Add(ent);
        }
    }

    // -- Поиск кликабельных сущностей под курсором дорогой, без машины рядом с курсором он не нужен
    private bool IsVehicleNear(MapCoordinates coords)
    {
        foreach (var uid in _states.Keys)
        {
            if (IsNear(uid, coords))
                return true;
        }

        foreach (var (uid, state) in _riderStates)
        {
            if (state.Interior != null && IsNear(uid, coords))
                return true;
        }

        return false;
    }

    private bool IsNear(EntityUid uid, MapCoordinates coords)
    {
        return TryComp(uid, out TransformComponent? xform) && xform.MapID == coords.MapId &&
               (_transform.GetWorldPosition(xform) - coords.Position).LengthSquared() <= HoverSearchRange * HoverSearchRange;
    }

    private bool IsHoverable(EntityUid uid)
    {
        return _states.ContainsKey(uid) || _riderStates.TryGetValue(uid, out var state) && state.Interior != null;
    }

    private void UpdateTurret(
        EntityUid vehicle,
        TransformComponent vehicleXform,
        Angle worldRot,
        VisualState state,
        EntityUid turretEnt,
        Direction hullDir,
        float frameTime)
    {
        if (!TryComp<VehicleTurretComponent>(vehicle, out var turret) ||
            !TryComp<SpriteComponent>(turretEnt, out var sprite))
        {
            return;
        }

        string? baseState = null;
        string? weaponState = null;
        if (_hardpoints.GetSlotItem(vehicle, turret.TurretSlot) is { } turretItem)
        {
            baseState = CompOrNull<HardpointItemComponent>(turretItem)?.VisualState;
            foreach (var (_, slot, item) in _hardpoints.EnumerateSlots(turretItem))
            {
                if (item == null || CompOrNull<HardpointItemComponent>(item)?.VisualState is not { } visual)
                    continue;

                if (slot.Type == turret.SelectedWeapon)
                {
                    weaponState = visual;
                    break;
                }

                weaponState ??= visual;
            }
        }

        if (baseState != state.TurretBase || weaponState != state.TurretWeapon)
        {
            state.TurretBase = baseState;
            state.TurretWeapon = weaponState;
            var rsi = new ResPath(turret.Sprite);
            SetTurretLayer((turretEnt, sprite), 0, rsi, baseState);
            SetTurretLayer((turretEnt, sprite), 1, rsi, weaponState);
        }

        var target = worldRot - vehicleXform.LocalRotation + turret.Rotation;
        var delta = Angle.ShortestDistance(state.TurretRotation, target);
        var step = MathHelper.DegreesToRadians(turret.RotationSpeedDegrees * TurretVisualCatchUp) * frameTime;
        state.TurretRotation = Math.Abs(delta.Theta) <= step || Math.Abs(delta.Degrees) >= TurretVisualSnapDegrees
            ? target.Reduced()
            : (state.TurretRotation + new Angle(step * Math.Sign(delta.Theta))).Reduced();
        var localRotation = (state.TurretRotation - worldRot).Reduced();

        var localOffset = VehicleTurretSystem.GetTurretPivot(turret, hullDir);

        var xform = Transform(turretEnt);
        if (!xform.LocalPosition.EqualsApprox(localOffset))
            _transform.SetLocalPositionNoLerp(turretEnt, localOffset, xform);

        if (!xform.LocalRotation.EqualsApprox(localRotation))
            _transform.SetLocalRotationNoLerp(turretEnt, localRotation, xform);

        var alpha = MathHelper.Lerp(1f, Math.Clamp(turret.FadedAlpha, 0f, 1f), state.Fade); // LuaM
        if (!MathHelper.CloseTo(sprite.Color.A, alpha))
            _sprite.SetColor((turretEnt, sprite), sprite.Color.WithAlpha(alpha));
    }

    private void SetTurretLayer(Entity<SpriteComponent> sprite, int layer, ResPath rsi, string? state)
    {
        if (state == null)
        {
            _sprite.LayerSetVisible(sprite.AsNullable(), layer, false);
            return;
        }

        _sprite.LayerSetRsi(sprite.AsNullable(), layer, rsi, state);
        _sprite.LayerSetVisible(sprite.AsNullable(), layer, true);
    }
}
