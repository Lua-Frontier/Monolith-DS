/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Client.Gameplay;
// SCM-start
using Content.Shared._Mono.Tiles;
using Content.Client.Movement.Components;
using Content.Client.Movement.Systems;
// SCM-end
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.Buckle.Components;
using Content.Shared.Camera; // SCM
using Content.Shared.Maps; // SCM
using Content.Shared.Projectiles; // SCM
using Content.Shared._SCM.Weapons; // SCM
using Robust.Client.Audio;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Map;
using Robust.Shared.Map.Components; // SCM
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._SCM.Vehicles;

public sealed partial class VehicleVisualsSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private EyeCursorOffsetSystem _cursor = default!; // SCM
    [Dependency] private VehicleSeatsSystem _seats = default!; // SCM
    [Dependency] private VehicleTurretSystem _turrets = default!; // SCM
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private HoverVehicleSystem _hover = default!; // SCM
    [Dependency] private IInputManager _input = default!;
    [Dependency] private Robust.Client.Player.IPlayerManager _player = default!; // SCM
    // SCM-start
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private TurfSystem _turf = default!;
    // SCM-end
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;

    private static readonly EntProtoId InteriorVisual = "SCMVehicleInteriorVisual";
    private static readonly EntProtoId TurretVisual = "SCMVehicleTurretVisual";
    private const float TurretVisualCatchUp = 1.5f;
    private const float TurretVisualSnapDegrees = 45f;
    private const float HoverDelay = 0.15f;
    private const float HoverSearchRange = 5f;

    // SCM-start
    internal static readonly string[] ExhaustLayers = { "exhaust", "exhaust2", "exhaust3", "exhaust4" };
    private const float TracerBlendDistance = 6f;
    private const float TracerTimeout = 1f;
    // Два шага T60 при 30 Гц плюс допуск. У далёкого снаряда уже своя видимая траектория.
    private const float MaxTracerTravel = 5.1f;
    private const float MaxTracerShift = 2f;
    private const float MaxDriverLeadTime = 0.5f;
    private readonly Dictionary<EntityUid, TracerLaunch> _launches = new();
    private readonly List<EntityUid> _completed = new();

    private record struct TracerLaunch(
        EntityUid? TurretGun,
        EntityCoordinates Mount,
        MapCoordinates ServerMuzzle,
        Vector2 OriginalOffset)
    {
        public Vector2? UnshiftedStart;
        public Vector2 FirstPosition;
        public Vector2 Direction;
        public float Progress;
        public float BlendDistance;
        public Vector2 Correction;
        public Vector2 Shift;
        public float Age;
    }
    // SCM-end

    private readonly Dictionary<EntityUid, VisualState> _states = new();
    private readonly Dictionary<EntityUid, VisualState> _riderStates = new();
    private readonly HashSet<EntityUid> _hovered = new();

    // -- Пассажиров прячем под непрозрачным кузовом и сдвигаем их спрайты к сиденьям текущего ракурса
    // SCM-start
    private readonly record struct RiderPose(Vector2 Offset, Angle Rotation, bool NoRotation,
        bool OverrideDirection, Direction Direction);
    private readonly Dictionary<EntityUid, RiderPose> _shifted = new();
    // SCM-end
    private readonly HashSet<EntityUid> _hidden = new();
    private readonly HashSet<EntityUid> _seen = new();
    private readonly List<EntityUid> _restore = new();

    private sealed class VisualState
    {
        public EntityUid? Interior;
        public EntityUid? Overlay;
        // SCM-start
        public bool HeadlightsEnabled;
        public bool HasHeadlights;
        public bool HasTailLights;
        public float TailLightAlpha;
        public float WindowProgress;
        public Vector2 LiftOffset;
        public Vector2 ShadowOffset;
        public bool? HasShadowSurface;
        public bool? WindowTarget;
        public EntityUid? WindowStream;
        // SCM-end
        public EntityUid? Turret;
        public float Fade;
        public float HoverTime;
        public float LeaveTime;
        public Angle TurretRotation;
        // SCM-start
        public SpriteComponent.Layer? TurretTrim;
        public int WeaponLayer => TurretTrim == null ? 1 : 2;
        // SCM-end
        // SCM-start
        public string? FixedTurretState;
        public HardpointItemComponent? TurretBase;
        public HardpointItemComponent? TurretWeapon;
        public HardpointItemComponent? Launcher;
        public HardpointItemComponent? Support;
        public SpriteComponent.Layer? LauncherLayer;
        public SpriteComponent.Layer? SupportLayer;
        public HardpointType Selected;
        // SCM-end
    }

    public override void Initialize()
    {
        base.Initialize();

        UpdatesAfter.Add(typeof(TransformSystem));
        UpdatesBefore.Add(typeof(SpriteSystem)); // SCM

        // SCM-start
        SubscribeLocalEvent<VehicleOccupantComponent, GetEyeOffsetEvent>(OnRiderEyeOffset);
        SubscribeLocalEvent<ProjectileComponent, ComponentStartup>(OnProjectileStartup);
        SubscribeLocalEvent<VehiclePaintComponent, ComponentStartup>(OnPaintStartup);
        SubscribeLocalEvent<VehiclePaintComponent, AfterAutoHandleStateEvent>(OnPaintChanged);
        // SCM-end
        SubscribeLocalEvent<VehicleInteriorComponent, ComponentStartup>(OnInteriorStartup);
        SubscribeLocalEvent<VehicleInteriorComponent, ComponentShutdown>(OnInteriorShutdown);
        SubscribeLocalEvent<VehicleRiderVisualsComponent, ComponentStartup>(OnRiderStartup);
        SubscribeLocalEvent<VehicleRiderVisualsComponent, ComponentShutdown>(OnRiderShutdown);
        SubscribeLocalEvent<HardpointSlotsComponent, HardpointsChangedEvent>(OnHardpointsChanged);
        SubscribeLocalEvent<HardpointSlotsComponent, ComponentStartup>(OnHardpointsStartup);
    }

    // SCM-start
    private void OnRiderEyeOffset(Entity<VehicleOccupantComponent> rider, ref GetEyeOffsetEvent args)
    {
        var vehicle = rider.Comp.Vehicle;
        if (_player.LocalEntity != rider.Owner || TerminatingOrDeleted(vehicle) ||
            !TryComp<EyeComponent>(rider, out var eye) || eye.Target != null ||
            !TryComp<BuckleComponent>(rider, out var buckle) || buckle.BuckledTo != vehicle ||
            !TryComp(rider, out TransformComponent? xform) || xform.ParentUid != vehicle)
            return;

        // Компенсируем только смещение кресла. Обзор, отдача и точка видимости остаются у персонажа.
        args.Offset -= _transform.GetWorldRotation(vehicle).RotateVec(xform.LocalPosition);

        if (!TryComp<VehicleSeatsComponent>(vehicle, out var seats) || seats.Gunner != rider.Owner ||
            !TryComp<VehicleTurretComponent>(vehicle, out var turret) ||
            _hardpoints.GetSlotItem(vehicle, "support") is not { } support || !TryComp<EyeCursorOffsetComponent>(support, out var scope))
            return;

        if (turret.Manned)
            args.Offset += _cursor.OffsetAfterMouse(support, scope) ?? Vector2.Zero;
        else
            scope.CurrentPosition = scope.TargetPosition = Vector2.Zero;
    }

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
    // SCM-end

    // SCM-start: only these client-side sprites share their vehicle's waterline.
    internal bool IsTurretPart(EntityUid vehicle, EntityUid child) =>
        _states.TryGetValue(vehicle, out var state) && state.Turret == child ||
        _riderStates.TryGetValue(vehicle, out var rider) && rider.Turret == child;

    internal bool IsVisualPart(EntityUid vehicle, EntityUid child) =>
        _states.TryGetValue(vehicle, out var state) && Matches(state, child) ||
        _riderStates.TryGetValue(vehicle, out var rider) && Matches(rider, child);

    private static bool Matches(VisualState state, EntityUid child) =>
        state.Overlay == child || state.Interior == child || state.Turret == child;

    private EntityUid SpawnVisual(EntProtoId prototype, EntityCoordinates coordinates)
    {
        var part = Spawn(prototype, coordinates);
        EnsureComp<TileShaderTargetComponent>(part);
        return part;
    }
    // SCM-end

    private void OnInteriorStartup(Entity<VehicleInteriorComponent> ent, ref ComponentStartup args)
    {
        var state = new VisualState();
        _states[ent] = state;

        // SCM-start
        FindLights(ent, state);
        // SCM-end

        var coords = new EntityCoordinates(ent, Vector2.Zero);
        var interior = SpawnVisual(InteriorVisual, coords); // SCM
        if (TryComp<SpriteComponent>(interior, out var interiorSprite))
        {
            if (TryComp<SpriteComponent>(ent, out var hull))
                _sprite.SetScale((interior, interiorSprite), hull.Scale);

            _sprite.LayerSetRsi((interior, interiorSprite), 0, new ResPath(ent.Comp.Sprite), ent.Comp.State);
            _sprite.SetVisible((interior, interiorSprite), false);
        }

        state.Interior = interior;

        if (HasComp<VehicleTurretComponent>(ent))
            state.Turret = SpawnVisual(TurretVisual, coords); // SCM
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

        // SCM-start
        if (ent.Comp.OverlayVisual is { } overlayProto)
        {
            var overlay = SpawnVisual(overlayProto, coords);
            state.Overlay = overlay;
            FindLights(overlay, state);
        }
        // SCM-end

        if (ent.Comp.InteriorVisual is { } interiorProto)
        {
            var interior = SpawnVisual(interiorProto, coords); // SCM
            if (TryComp<SpriteComponent>(interior, out var interiorSprite))
                _sprite.SetVisible((interior, interiorSprite), false);

            state.Interior = interior;
        }

        if (hasTurret)
            state.Turret = SpawnVisual(TurretVisual, coords); // SCM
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
            // SCM-start
            // Пусковые с отдельным спрайтом вращаются вместе с башней.
            var module = CompOrNull<HardpointItemComponent>(item);
            var state = module?.VisualSprite == null ? module?.VisualState : null;
            if (state != null)
                _sprite.LayerSetRsiState((ent, sprite), layer, state);
            _sprite.LayerSetVisible((ent, sprite), layer, state != null);

            if (_sprite.LayerMapTryGet((ent, sprite), layerKey + "Trim", out var trim, false))
            {
                if (state != null)
                    _sprite.LayerSetRsiState((ent, sprite), trim, state + "_trim");
                _sprite.LayerSetVisible((ent, sprite), trim, state != null);
            }
            // SCM-end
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

            // SCM-start
            UpdateWheels(uid, sprite);
            UpdateLights(uid, uid, state);
            if (TryComp<VehicleWindowsComponent>(uid, out var windows))
                UpdateWindows(uid, sprite, state, windows, frameTime);

            var shown = UpdateFade(uid, sprite, state, interior.FadeRate, interior.FadedAlpha, frameTime, interior.FadeLayers);
            // SCM-end

            var (worldPos, worldRot) = _transform.GetWorldPositionRotation(xform);
            var hullDir = VehicleTurretSystem.GetSpriteDirection(worldRot + eyeRot, SpriteComponent.DirectionBias);

            // SCM-start
            UpdateShadows(uid, sprite, xform, worldPos, state);
            if (TryComp<HoverVehicleComponent>(uid, out var hover) && hover.LiftHeight > 0f)
            {
                UpdateLift(uid, sprite, hover, state, worldRot + eyeRot, frameTime);
                worldPos += worldRot.RotateVec(state.LiftOffset);
            }
            // SCM-end

            if (state.Turret is { } turretEnt)
                UpdateTurret(uid, xform, worldRot, state, turretEnt, hullDir, frameTime); // SCM

            if (TryComp<StrapComponent>(uid, out var strap) && strap.BuckledEntities.Count > 0)
                UpdateOccupants(interior, strap, shown, worldPos, sprite.Scale, GetImageRotation(sprite, worldRot, hullDir, eyeRot), hullDir, eyeRot);
        }

        UpdateRiders(eyeRot, frameTime);
        UpdateTracers(frameTime); // SCM
        RestoreUnseen();
    }

    // SCM-start
    private void UpdateShadows(EntityUid uid, SpriteComponent sprite, TransformComponent xform,
        Vector2 position, VisualState state)
    {
        var hasBakedShadow = _sprite.LayerMapTryGet((uid, sprite), "baked-shadow", out var hull, false);
        if (!hasBakedShadow && state.Turret == null && !HasComp<HoverVehicleComponent>(uid))
            return;

        var hasFloor = xform.GridUid is { } gridId && TryComp<MapGridComponent>(gridId, out var grid) &&
                       _maps.TryGetTileRef(gridId, grid, position, out var tile) &&
                       !tile.Tile.IsEmpty && !_turf.IsSpace(tile);
        if (state.HasShadowSurface == hasFloor)
            return;

        state.HasShadowSurface = hasFloor;
        if (_sprite.TryGetLayer((uid, sprite), "shadow", out var shadow, false))
            _sprite.LayerSetVisible(shadow, hasFloor);
        if (hasBakedShadow)
            SetBakedShadow(sprite, hull, hasFloor);

        if (state.Turret is { } turret && TryComp<SpriteComponent>(turret, out var turretSprite))
        {
            SetBakedShadow(turretSprite, 0, hasFloor);
            SetBakedShadow(turretSprite, state.WeaponLayer, hasFloor);
        }
    }

    private static void SetBakedShadow(SpriteComponent sprite, int index, bool hasFloor)
    {
        const string shader = "SCMVehicleInSpace";
        if (sprite[index] is not SpriteComponent.Layer layer)
            return;

        if (hasFloor && layer.ShaderPrototype?.Id == shader)
            sprite.LayerSetShader(index, null, null);
        else if (!hasFloor && layer.ShaderPrototype == null && layer.Shader == null)
            sprite.LayerSetShader(index, shader);
    }

    private void UpdateLift(EntityUid uid, SpriteComponent sprite, HoverVehicleComponent hover,
        VisualState state, Angle screenRotation, float frameTime)
    {
        var running = TryComp<VehicleEngineComponent>(uid, out var engine) && engine.EngineOn;
        var step = frameTime / MathF.Max(0.01f, hover.LiftDuration);
        hover.LiftProgress = Math.Clamp(hover.LiftProgress + (running ? step : -step), 0f, 1f);
        var lift = hover.Lift;
        // На ходу центр корпуса совпадает с коллизией. При посадке корпус опускается
        // максимум на три пикселя, остальную часть высоты передаёт движение тени.
        var up = (-screenRotation).RotateVec(Vector2.UnitY);
        var offset = up * ((lift - 1f) * MathF.Min(hover.LiftHeight, 3f / VehicleTurretSystem.PixelsPerMeter));
        var shadowOffset = up * (-lift * hover.LiftHeight);
        if (state.LiftOffset == offset && state.ShadowOffset == shadowOffset)
            return;

        state.ShadowOffset = shadowOffset;
        state.LiftOffset = offset;
        _sprite.SetOffset((uid, sprite), offset);
        if (state.Interior is { } interior && TryComp<SpriteComponent>(interior, out var cabin))
            _sprite.SetOffset((interior, cabin), offset);
        if (_sprite.TryGetLayer((uid, sprite), "shadow", out var shadow, false))
            _sprite.LayerSetOffset(shadow, shadowOffset);

        if (_sprite.TryGetLayer((uid, sprite), "indicators", out var lights, false))
            _sprite.LayerSetVisible(lights, running);

        // Как у Thruster, локальный +Y направлен от среза сопла к концу факела.
        var dir = VehicleTurretSystem.GetSpriteDirection(screenRotation, SpriteComponent.DirectionBias);
        if (!hover.ExhaustPixels.TryGetValue(dir, out var nozzles))
            return;

        var angle = Angle.FromDegrees(180) - dir.ToAngle();
        var length = 0.56f * lift;
        var width = dir is Direction.East or Direction.West ? hover.ExhaustSideWidth ?? hover.ExhaustWidth : hover.ExhaustWidth;
        for (var i = 0; i < ExhaustLayers.Length; i++)
        {
            if (!_sprite.TryGetLayer((uid, sprite), ExhaustLayers[i], out var jet, false))
                continue;
            var visible = i < nozzles.Count && length >= 1f / VehicleTurretSystem.PixelsPerMeter;
            _sprite.LayerSetVisible(jet, visible);
            if (!visible)
                continue;

            var nozzle = (-dir.ToAngle()).RotateVec(nozzles[i] / VehicleTurretSystem.PixelsPerMeter);
            _sprite.LayerSetScale(jet, new Vector2(width, length));
            _sprite.LayerSetRotation(jet, angle);
            _sprite.LayerSetOffset(jet, nozzle + angle.RotateVec(Vector2.UnitY * (length / 2f)));
        }
    }
    // SCM-end

    // -- Пока машина поворачивается, её силуэт пробегает под курсором: короткие касания не должны мигать прозрачностью
    private bool UpdateFade(EntityUid uid, SpriteComponent sprite, VisualState state, float fadeRate,
        float fadedAlpha, float frameTime, string[]? fadeLayers = null) // SCM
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
        var previousFade = state.Fade; // SCM
        state.Fade = target > state.Fade
            ? MathF.Min(target, state.Fade + fadeRate * frameTime)
            : MathF.Max(target, state.Fade - fadeRate * frameTime);

        var hullAlpha = MathHelper.Lerp(1f, fadedAlpha, state.Fade);
        // SCM-start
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
        // SCM-end

        if (state.Overlay is { } overlay && TryComp<SpriteComponent>(overlay, out var overlaySprite) &&
            !MathHelper.CloseTo(overlaySprite.Color.A, hullAlpha))
        {
            _sprite.SetColor((overlay, overlaySprite), overlaySprite.Color.WithAlpha(hullAlpha));
        }

        // SCM — при открытых окнах салон и экипаж видны через проёмы. Крыша бледнеет только при наведении.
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
                _seats.MarkCabinSound(uid, state.WindowStream); // SCM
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

            SetOccupantVisible(occupant, sprite, shown); // SCM
            ShiftToSeat(occupant, sprite, seats, hullPos, hullScale, imageRot, hullDir, eyeRot); // SCM
        }
    }

    // SCM-start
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
    // SCM-end

    // SCM-start
    private void UpdateWheels(EntityUid uid, SpriteComponent sprite)
    {
        if (!_sprite.TryGetLayer((uid, sprite), "wheels", out var wheels, false) ||
            !TryComp<GridVehicleMoverComponent>(uid, out var mover))
            return;

        // После предсказания останавливаем колёса на текущем кадре без сброса фазы при сетевой коррекции.
        var moving = !mover.Floating && MathF.Abs(mover.CurrentSpeed) > 0.01f;
        if (wheels.AutoAnimated != moving)
            _sprite.LayerSetAutoAnimated(wheels, moving);
    }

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
    // SCM-end

    private void UpdateRiders(Angle eyeRot, float frameTime)
    {
        var query = EntityQueryEnumerator<VehicleRiderVisualsComponent, SpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var riders, out var sprite, out var xform))
        {
            UpdateWheels(uid, sprite); // SCM
            var (worldPos, worldRot) = _transform.GetWorldPositionRotation(xform);
            var hullDir = VehicleTurretSystem.GetSpriteDirection(worldRot + eyeRot, SpriteComponent.DirectionBias);
            var depth = (int) (hullDir is Direction.East or Direction.West ? riders.SideDrawDepth : riders.FrontDrawDepth);
            if (sprite.DrawDepth != depth)
                _sprite.SetDrawDepth((uid, sprite), depth);

            if (_riderStates.TryGetValue(uid, out var state))
            {
                // SCM-start
                UpdateShadows(uid, sprite, xform, worldPos, state);
                if (state.Overlay is { } overlay)
                    UpdateLights(uid, overlay, state);
                // SCM-end

                if (state.Interior is { } interiorEnt)
                {
                    UpdateFade(uid, sprite, state, riders.FadeRate, riders.FadedAlpha, frameTime, riders.FadeLayers); // SCM
                    if (TryComp<SpriteComponent>(interiorEnt, out var interiorSprite) && interiorSprite.DrawDepth != depth - 1)
                        _sprite.SetDrawDepth((interiorEnt, interiorSprite), depth - 1);
                }

                if (state.Turret is { } turretEnt)
                    UpdateTurret(uid, xform, worldRot, state, turretEnt, hullDir, frameTime); // SCM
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
                SetOccupantVisible(occupant, occupantSprite, true); // SCM
                ShiftToSeat(occupant, occupantSprite, seats, worldPos, sprite.Scale, imageRot, hullDir, eyeRot); // SCM
            }
        }
    }

    // SCM-start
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
    // SCM-end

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
                // SCM-start
                sprite.NoRotation = original.NoRotation;
                sprite.EnableDirectionOverride = original.OverrideDirection;
                sprite.DirectionOverride = original.Direction;
                _sprite.SetRotation((occupant, sprite), original.Rotation);
                _sprite.SetOffset((occupant, sprite), original.Offset);
                // SCM-end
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

    // SCM-start
    private void OnProjectileStartup(Entity<ProjectileComponent> ent, ref ComponentStartup args)
    {
        if (ent.Comp.IsFragment || ent.Comp.Weapon is not { } gun)
            return;

        EntityCoordinates muzzle;
        EntityUid? turretGun = null;
        if (TryComp<HardpointItemComponent>(gun, out var item))
        {
            if (item.Type is not (HardpointType.Cannon or HardpointType.Launcher or HardpointType.Support)) // SCM
                return;

            var ev = new SCMGetMuzzleFlashOriginEvent();
            RaiseLocalEvent(gun, ref ev);
            if (ev.Origin is not { } barrel)
                return;

            muzzle = barrel;
            turretGun = gun;
        }
        else
        {
            if (ent.Comp.Shooter is not { } shooter || !TryComp<VehicleOccupantComponent>(shooter, out var rider))
                return;

            var direction = (_transform.GetWorldRotation(ent) - ent.Comp.Angle).ToWorldVec();
            if (!TryGetPersonalMuzzle(gun, shooter, rider, direction, out muzzle))
                return;
        }

        // Сохраняем положение дула из пакета со снарядом до повторного расчёта движения водителя.
        if (TryComp<SpriteComponent>(ent, out var sprite))
            _launches[ent] = new TracerLaunch(turretGun, muzzle, _transform.ToMapCoordinates(muzzle), sprite.Offset);
    }

    public bool TryGetPersonalMuzzle(EntityUid gun, EntityUid shooter, Vector2 direction, out EntityCoordinates muzzle)
    {
        muzzle = default;
        return TryComp<VehicleOccupantComponent>(shooter, out var rider) &&
               TryGetPersonalMuzzle(gun, shooter, rider, direction, out muzzle);
    }

    private bool TryGetPersonalMuzzle(EntityUid gun, EntityUid shooter, VehicleOccupantComponent rider,
        Vector2 direction, out EntityCoordinates muzzle)
    {
        muzzle = default;
        if (!TryComp(gun, out TransformComponent? weapon) || weapon.ParentUid != shooter ||
            TerminatingOrDeleted(rider.Vehicle))
            return false;

        // Та же точка выхода из корпуса, что и у серверного выстрела из рук.
        var target = _transform.ToCoordinates(_transform.GetMapCoordinates(shooter).Offset(direction));
        var ev = new SCMGetShootOriginEvent(gun, target);
        RaiseLocalEvent(shooter, ref ev);
        if (ev.Origin is not { } exit)
            return false;

        muzzle = _transform.WithEntityId(exit, rider.Vehicle);
        return true;
    }

    // Первый кадр привязан к видимому стволу. Серверные координаты, скорость и попадания не меняются.
    private void UpdateTracers(float frameTime)
    {
        if (_launches.Count == 0)
            return;

        foreach (var (uid, previous) in _launches)
        {
            if (!TryComp<SpriteComponent>(uid, out var sprite))
            {
                _completed.Add(uid);
                continue;
            }

            var launch = previous;
            if (launch.Age >= TracerTimeout || !TryComp<ProjectileComponent>(uid, out var projectile) ||
                projectile.ProjectileSpent)
            {
                _sprite.SetOffset((uid, sprite), launch.OriginalOffset);
                _completed.Add(uid);
                continue;
            }

            var xform = Transform(uid);
            var (position, rotation) = _transform.GetWorldPositionRotation(xform);
            var forward = (rotation - projectile.Angle).ToWorldVec();
            if (launch.UnshiftedStart == null)
            {
                var muzzle = launch.Mount;
                var vehicle = muzzle.EntityId;
                if (TerminatingOrDeleted(vehicle) || launch.ServerMuzzle.MapId != xform.MapID ||
                    Transform(vehicle).MapID != xform.MapID ||
                    launch.TurretGun is { } gun && (TerminatingOrDeleted(gun) || !TryGetVisualMuzzle(vehicle, gun, out muzzle)))
                {
                    _completed.Add(uid);
                    continue;
                }

                var origin = _transform.ToMapCoordinates(muzzle).Position;
                var delta = position - launch.ServerMuzzle.Position;
                var travel = Vector2.Dot(delta, forward);
                var sideways = delta - forward * travel;
                var limit = MaxTracerShift;
                if (_player.LocalEntity is { } driver && TryComp<VehicleSeatsComponent>(vehicle, out var seats) &&
                    seats.Driver == driver && TryComp<GridVehicleMoverComponent>(vehicle, out var mover))
                {
                    var topSpeed = mover.Floating && TryComp<HoverVehicleComponent>(vehicle, out var hover)
                        ? _hover.GetMaxSpeed(vehicle, hover, mover)
                        : mover.EffectiveMaxSpeed; // SCM
                    limit += topSpeed * MaxDriverLeadTime;
                }

                // Отсечку для далёких и рикошетящих пуль проверяем в серверной позе даже на OneMan.
                if (travel is < 0f or > MaxTracerTravel || sideways.LengthSquared() > MaxTracerShift * MaxTracerShift ||
                    Vector2.DistanceSquared(origin, launch.ServerMuzzle.Position) > limit * limit)
                {
                    _completed.Add(uid);
                    continue;
                }

                // Снаряд может покинуть грид в первые же тики. Смена родителя не прерывает полёт на той же карте.
                launch.FirstPosition = position;
                launch.Direction = forward;
                // Машина может обогнать собственную гранату. Не рисуем снаряд за стволом
                // и не выносим его вперёд дальше уже полученной от сервера позиции.
                var visibleTravel = Math.Clamp(Vector2.Dot(position - origin, forward), 0f, travel);
                var start = position - forward * visibleTravel;
                launch.UnshiftedStart = start;
                launch.Correction = origin - start;
                var lateral = MathF.Abs(launch.Correction.X * forward.Y - launch.Correction.Y * forward.X);
                // За тайл полёта убираем не больше четверти тайла поперечной поправки.
                launch.BlendDistance = MathF.Max(TracerBlendDistance, lateral * 4f);
                launch.BlendDistance = MathF.Max(launch.BlendDistance, launch.Correction.Length() * 2f);
                // При стрельбе вперёд оставляем хотя бы 2/3 скорости снаряда, чтобы Humvee не обгонял свою гранату.
                launch.BlendDistance = MathF.Max(launch.BlendDistance, Vector2.Dot(launch.Correction, forward) * 3f);
            }

            // Между пакетами пуля может стоять несколько кадров. Сдвиг по таймеру даёт поперечную ступеньку.
            var travelSinceLaunch = Vector2.Dot(position - launch.FirstPosition, launch.Direction);
            launch.Progress = MathF.Max(launch.Progress, travelSinceLaunch);
            if (launch.Progress >= launch.BlendDistance || xform.MapID != launch.ServerMuzzle.MapId ||
                Vector2.Dot(forward, launch.Direction) < 0.99f)
            {
                _sprite.SetOffset((uid, sprite), launch.OriginalOffset);
                _completed.Add(uid);
                continue;
            }

            launch.Shift = launch.Correction * (1f - launch.Progress / launch.BlendDistance);
            _sprite.SetOffset((uid, sprite), launch.OriginalOffset + (-rotation).RotateVec(launch.Shift));
            launch.Age += frameTime;
            _launches[uid] = launch;
        }

        foreach (var uid in _completed)
            _launches.Remove(uid);
        _completed.Clear();
    }

    public Vector2 GetTracerShift(EntityUid uid, out Vector2? start)
    {
        if (_launches.Count > 0 && _launches.TryGetValue(uid, out var launch))
        {
            // У начала и головы следа один сдвиг на весь кадр, в том числе у штатного трассера.
            start = launch.UnshiftedStart + launch.Shift;
            return launch.Shift;
        }

        start = null;
        return Vector2.Zero;
    }

    public bool TryGetVisualMuzzle(EntityUid vehicle, EntityUid weapon, out EntityCoordinates muzzle)
    {
        muzzle = default;
        if ((!_states.TryGetValue(vehicle, out var state) && !_riderStates.TryGetValue(vehicle, out state)) ||
            state.Turret is not { } visual || TerminatingOrDeleted(visual) ||
            !TryComp<VehicleTurretComponent>(vehicle, out var turret) ||
            !TryComp<HardpointItemComponent>(weapon, out var item))
            return false;

        muzzle = new EntityCoordinates(visual, BarrelOffset(turret, item, state.TurretRotation));
        return true;
    }

    private Vector2 BarrelOffset(VehicleTurretComponent turret, HardpointItemComponent item, Angle rotation)
    {
        var dir = VehicleTurretSystem.GetSpriteDirection(rotation + _eye.CurrentEye.Rotation, SpriteComponent.DirectionBias);
        return VehicleTurretSystem.GetBarrelOffset(turret, item, dir);
    }
    // SCM-end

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

        // SCM-start
        HardpointItemComponent? mount = null;
        HardpointItemComponent? weapon = null;
        HardpointItemComponent? launcher = null;
        HardpointItemComponent? support = null;
        if (_hardpoints.GetSlotItem(vehicle, turret.TurretSlot) is { } turretItem)
        {
            mount = CompOrNull<HardpointItemComponent>(turretItem);
            foreach (var (holder, slot, item) in _hardpoints.EnumerateSlots(vehicle))
            {
                if (item == null || !TryComp<HardpointItemComponent>(item, out var part) || part.VisualState == null)
                    continue;

                // На танках установки видны одновременно. У Humvee сменные стволы занимают один слой.
                if (slot.Type == HardpointType.Support && part.VisualSprite != null)
                    support = part;
                else if (slot.Type == HardpointType.Launcher && part.VisualSprite != null)
                    launcher = part;
                else if (holder == turretItem && (weapon == null || slot.Type == turret.SelectedWeapon))
                    weapon = part;
            }
        }

        TryComp<VehiclePaintComponent>(vehicle, out var paint);
        var changed = state.FixedTurretState != turret.FixedState ||
                      mount != state.TurretBase || weapon != state.TurretWeapon ||
                      launcher != state.Launcher || support != state.Support;
        var removeFlash = (changed || state.Selected != turret.SelectedWeapon) && state.TurretBase != null;
        state.Selected = turret.SelectedWeapon;
        if (changed)
        {
            state.FixedTurretState = turret.FixedState;
            state.TurretBase = mount;
            state.TurretWeapon = weapon;
            state.Launcher = launcher;
            state.Support = support;
            var rsi = new ResPath(mount?.VisualSprite ?? turret.Sprite);
            var baseState = mount?.VisualState ?? turret.FixedState;
            SetTurretLayer((turretEnt, sprite), 0, rsi, baseState);
            if (paint?.TurretTrim is { } trim && baseState != null)
            {
                state.TurretTrim ??= _sprite.AddBlankLayer((turretEnt, sprite), 1);
                _sprite.LayerSetRsi(state.TurretTrim, rsi, trim);
            }
            if (state.TurretTrim != null)
                _sprite.LayerSetVisible(state.TurretTrim, baseState != null);
            SetTurretLayer((turretEnt, sprite), state.WeaponLayer,
                weapon?.VisualSprite is { } path ? new ResPath(path) : rsi, weapon?.VisualState);
            UpdateAuxiliary((turretEnt, sprite), ref state.LauncherLayer, launcher);
            UpdateAuxiliary((turretEnt, sprite), ref state.SupportLayer, support);
            // SCM-end
        }

        var target = worldRot + VehicleTurretSystem.GetLocalRotation(turret, vehicleXform); // SCM
        var delta = Angle.ShortestDistance(state.TurretRotation, target);
        var step = MathHelper.DegreesToRadians(turret.RotationSpeedDegrees * TurretVisualCatchUp) * frameTime;
        state.TurretRotation = !turret.Tracking || Math.Abs(delta.Theta) <= step || Math.Abs(delta.Degrees) >= TurretVisualSnapDegrees // SCM
            ? target.Reduced()
            : (state.TurretRotation + new Angle(step * Math.Sign(delta.Theta))).Reduced();
        var localRotation = (state.TurretRotation - worldRot).Reduced();

        // SCM-start
        if (turret.WeaponPixelOffsets is { } offsets)
        {
            var dir = VehicleTurretSystem.GetSpriteDirection(state.TurretRotation + _eye.CurrentEye.Rotation,
                SpriteComponent.DirectionBias);
            var pixels = offsets.GetValueOrDefault(dir);
            var shift = (-dir.ToAngle()).RotateVec(pixels / VehicleTurretSystem.PixelsPerMeter);
            if (sprite[state.WeaponLayer] is SpriteComponent.Layer weaponLayer && weaponLayer.Offset != shift)
                _sprite.LayerSetOffset((turretEnt, sprite), state.WeaponLayer, shift);
        }

        var localOffset = VehicleTurretSystem.GetTurretPivot(turret, hullDir, vehicleXform.LocalRotation) + state.LiftOffset;
        // SCM-end

        var xform = Transform(turretEnt);
        if (!xform.LocalPosition.EqualsApprox(localOffset))
            _transform.SetLocalPositionNoLerp(turretEnt, localOffset, xform);

        if (!xform.LocalRotation.EqualsApprox(localRotation))
            _transform.SetLocalRotationNoLerp(turretEnt, localRotation, xform);

        // SCM-start
        // Поворот и сдвиг опоры наследуются от визуальной башни. При смене кадра RSI меняется и сам срез.
        if (xform.ChildCount > 0)
        {
            var barrel = !removeFlash && _turrets.TryGetSelectedWeapon(vehicle, turret, out var gun, out _)
                ? CompOrNull<HardpointItemComponent>(gun)
                : null;
            var offset = barrel == null ? Vector2.Zero : BarrelOffset(turret, barrel, state.TurretRotation);
            var children = xform.ChildEnumerator;
            while (children.MoveNext(out var flash))
            {
                if (!HasComp<Content.Client.Effects.EffectVisualsComponent>(flash))
                    continue;

                if (barrel == null)
                {
                    QueueDel(flash);
                    continue;
                }

                if (!Transform(flash).LocalPosition.EqualsApprox(offset))
                    _transform.SetLocalPositionNoLerp(flash, offset);
            }
        }
        // SCM-end

        var alpha = MathHelper.Lerp(1f, Math.Clamp(turret.FadedAlpha, 0f, 1f), state.Fade); // SCM
        // SCM-start
        // Ствол и фурнитуру затеняем вместе с башней, краску наносим только на броню.
        if (paint != null && sprite[0] is SpriteComponent.Layer armor && armor.Color != paint.Tint)
            _sprite.LayerSetColor(armor, paint.Tint);

        var color = Color.White.WithAlpha(alpha);
        if (sprite.Color != color)
            _sprite.SetColor((turretEnt, sprite), color);
        // SCM-end
    }

    // SCM-start
    private void UpdateAuxiliary(Entity<SpriteComponent> sprite, ref SpriteComponent.Layer? layer, HardpointItemComponent? part)
    {
        if (part?.VisualSprite is { } path && part.VisualState is { } state)
        {
            layer ??= _sprite.AddBlankLayer(sprite);
            _sprite.LayerSetRsi(layer, new ResPath(path), state);
            _sprite.LayerSetVisible(layer, true);
        }
        else if (layer != null)
            _sprite.LayerSetVisible(layer, false);
    }
    // SCM-end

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
