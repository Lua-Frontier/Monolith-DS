/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1207 (810f086f60), Happyowl93 and pepe.
 * See AGPLv3.txt for details.
 */

using Content.Client.Graphics;
using Content.Client._Mono.Tiles;
// SCM-start
using Content.Client._SCM.Vehicles;
using Content.Client._WG.GroundCover;
using Content.Shared.Buckle.Components;
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
// SCM-end
using Content.Shared.Damage.Components;
using Content.Shared.Gravity;
using Content.Shared.Humanoid;
using Content.Shared.Item;
using Content.Shared.Maps;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Throwing;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._Mono.Tiles;
using Content.Shared._WG.Liquids;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Audio;
using Robust.Shared.Map.Components;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using System.Numerics;

namespace Content.Client._SCM.Liquids;

/// <summary>Moves the existing wading shader's waterline with the local column.</summary>
public sealed partial class WGLiquidVisualsSystem : EntitySystem
{
    [Dependency] private IGameTiming _time = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private WGLiquidSystem _liquids = default!;
    // SCM-start
    [Dependency] private GridVehicleMoverSystem _mover = default!;
    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private VehicleVisualsSystem _vehicles = default!;
    private readonly List<Vector2i> _footprint = new();
    private static readonly Color HullTint = Color.FromHex("#159894");
    // SCM-end

    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    private static readonly SoundSpecifier Splash = new SoundPathSpecifier("/Audio/Effects/Fluids/watersplash.ogg");
    private WGWakeOverlay _wake = default!;
    private WGSplashOverlay _splash = default!;

    public override void Initialize()
    {
        base.Initialize();
        InitializeObjects();
        SubscribeNetworkEvent<WGSplashdownEvent>(OnSplashdown);
        _overlays.AddOverlay(_wake = new WGWakeOverlay());
        _overlays.AddOverlay(_splash = new WGSplashOverlay());
        SubscribeNetworkEvent<WGPlumeEvent>(ev =>
        {
            if (TryGetEntity(ev.Grid, out var grid))
                _splash.Add(grid.Value, ev);
        });
        SubscribeNetworkEvent<WGSplashEvent>(ev =>
        {
            if (TryGetEntity(ev.Grid, out var grid))
                _splash.Add(grid.Value, ev);
        });
        SubscribeLocalEvent<TileShaderTargetComponent, MoveEvent>(OnStep);
        SubscribeLocalEvent<TileShaderTargetComponent, TileShaderParametersEvent>(OnWaterline);
        SubscribeLocalEvent<SCMShallowPoolComponent, ComponentInit>(OnPoolInit); // SCM
    }

    // SCM-start
    private void OnPoolInit(Entity<SCMShallowPoolComponent> ent, ref ComponentInit args)
    {
        // Keep the placement preview in nullspace. The grid overlay draws the actual water.
        if (IsClientSide(ent.Owner) && Transform(ent).MapID == MapId.Nullspace)
            return;

        if (TryComp<SpriteComponent>(ent, out var sprite))
            _sprites.SetVisible((ent.Owner, sprite), false);
    }
    // SCM-end

    public override void Shutdown()
    {
        _liquids.SurfaceChanged -= OnSurfaceChanged;
        _overlays.RemoveOverlay<WGWakeOverlay>();
        _overlays.RemoveOverlay<WGSplashOverlay>();
        _immersed.Clear();
        _contacts.Clear();
        _steps.Clear(); // SCM
        base.Shutdown();
    }

    /// <summary>Animate a stroke in the water shader without overwriting z-level offsets.</summary>
    private float SwimOffset(EntityUid uid)
    {
        if (!_liquids.Swimming(uid) || !TryComp<InputMoverComponent>(uid, out var mover) ||
            _mobs.IsIncapacitated(uid) || !HasComp<HumanoidAppearanceComponent>(uid))
            return 0f;

        var buttons = SharedMoverController.GetNormalizedMovement(mover.HeldMoveButtons);
        var moving = (buttons & MoveButtons.AnyDirection) != 0;
        var phase = (float) _time.CurTime.TotalSeconds * (moving ? 7f : 3.2f) + (int) uid % 17;
        return (moving ? 0.052f : 0.028f) * MathF.Sin(phase);
    }

    private void OnSplashdown(WGSplashdownEvent ev)
    {
        if (!TryGetEntity(ev.Map, out var map))
            return;

        _audio.PlayStatic(Splash, Filter.Local(), new EntityCoordinates(map.Value, ev.Centre), false);
        var id = Transform(map.Value).MapID;
        for (var i = 0; i < 16; i++)
        {
            var angle = i * MathF.Tau / 16;
            var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            _wake.Add(id, ev.Centre + direction * ev.Radius, 1.8f, 0f);
        }
    }

    // SCM-start
    private readonly Dictionary<EntityUid, Vector2i> _steps = new();

    private void OnStep(Entity<TileShaderTargetComponent> ent, ref MoveEvent ev)
    {
        if (!_immersed.TryGetValue(ent, out var entry) || !HasComp<InputMoverComponent>(ent))
            return;
        if (ev.ParentChanged)
        {
            entry.Stroke = default;
            _steps.Remove(ent);
            return;
        }
        if (ev.OldPosition.Position != ev.NewPosition.Position)
            _steps.TryAdd(ent, ev.OldPosition.Position.Floored());
    }

    // Movement can be replayed several times in one frame. Only sample the final position.
    private void DrawSteps()
    {
        foreach (var (uid, previous) in _steps)
        {
            if (!_immersed.TryGetValue(uid, out var entry) || TerminatingOrDeleted(uid) ||
                !TryComp<SpriteComponent>(uid, out var sprite) || !sprite.Visible ||
                _sprites.HasPostShader(sprite, ContentPostShaderIds.Stealth))
                continue;

            var xf = Transform(uid);
            var water = entry.Water;
            var ocean = water.Infinite && HasComp<WGSwimSurfaceComponent>(xf.GridUid);
            var glow = ocean && TryComp<MapLightComponent>(xf.MapUid, out var light)
                ? Math.Clamp((0.36f - light.AmbientLightColor.G) * 4f, 0f, 1f) : 0f;
            if (ocean && water.Depth >= WGSwimming.MinimumDepth)
            {
                if (xf.ParentUid != xf.MapUid || HasComp<GridVehicleMoverComponent>(uid) ||
                    TryComp<BuckleComponent>(uid, out var seat) && seat.Buckled ||
                    _mobs.IsIncapacitated(uid) || _liquids.HeadUnder(uid, water))
                {
                    entry.Stroke = default;
                    continue;
                }

                if (entry.Stroke.Advance(xf.LocalPosition, _time.RealTime, out var forward))
                    _wake.Swim(xf.ParentUid, xf.LocalPosition, forward, entry.Stroke.Left, glow);
                continue;
            }

            entry.Stroke = default;
            if (previous != xf.LocalPosition.Floored())
                _wake.Add(xf.MapID, _transform.GetWorldPosition(uid),
                    0.35f + MathF.Min(water.Depth, 1f) * 0.22f, glow);
        }
        _steps.Clear();
    }

    internal struct SwimStroke
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(16.0 / 30.0);
        private Vector2? _sample;
        private TimeSpan _next;
        public bool Left { get; private set; }

        public bool Advance(Vector2 position, TimeSpan now, out Vector2 forward)
        {
            forward = default;
            var delta = position - (_sample ?? position);
            _sample ??= position;
            // Accumulate short steps, ignore interpolation jitter and break the trail at teleports.
            if (delta.LengthSquared() < 0.06f * 0.06f)
                return false;
            _sample = position;
            if (delta.LengthSquared() > 1f || now < _next)
                return false;
            forward = Vector2.Normalize(delta);
            Left = !Left;
            _next = (now - _next < TimeSpan.FromSeconds(0.1) ? _next : now) + Interval;
            return true;
        }
    }
    // SCM-end

    private void OnWaterline(Entity<TileShaderTargetComponent> ent, ref TileShaderParametersEvent args)
    {
        // SCM-start: the hull may be over dry land while a wheel is already in water.
        if (TryVehicleWater(ent, out var water))
        {
            // Each wheel gets its depth from the mask. Crossing a tile centre must not recolour the entire hull.
            args.Shader.SetParameter("WG_VERTICAL_OFFSET", 0f);
            args.Shader.SetParameter("TINT", water.Infinite ? HullTint : water.Tint);
            args.Shader.SetParameter("TINT_STRENGTH", 0.316f);
            args.Shader.SetParameter("SUBMERGED_ALPHA", 0.756f);
            args.Shader.SetParameter("WAVE_AMPLITUDE", 0.009f);
            return;
        }
        if (args.Tile.WGLiquidDepth <= 0f && !HasComp<WGLiquidSurfaceComponent>(Transform(ent).GridUid))
            return;
        water = _liquids.Contact(ent);
        // SCM-end
        if (water.Depth <= 0)
            return;
        var height = 1f;
        if (TryComp<SpriteComponent>(ent, out var sprite))
        {
            var bounds = _sprites.GetLocalBounds((ent.Owner, sprite));
            // The post-shader target already follows pixel shifts. Ignore oversized equipment layers on humanoids.
            height = MathF.Max(0.01f, HasComp<HumanoidAppearanceComponent>(ent)
                ? MathF.Abs(sprite.Scale.Y) : bounds.Height);
            args.Shader.SetParameter("GROUND", -height * 0.5f); // SCM: coordinates are relative to the hull.
        }

        args.Shader.SetParameter("TINT", water.Tint);
        args.Shader.SetParameter("SURFACE_COLOR", Color.InterpolateBetween(water.Tint, Color.White, 0.56f).WithAlpha(0.8f));
        if (_immersed.TryGetValue(ent, out var entry) && !HasComp<Content.Shared.Mobs.Components.MobStateComponent>(ent))
        {
            ObjectWaterline(ent, entry, water, height, ref args);
            return;
        }

        args.Shader.SetParameter("WG_VERTICAL_OFFSET", SwimOffset(ent));
        var reserve = TryComp<StaminaComponent>(ent, out var stamina)
            ? WGSwimming.Reserve(stamina) / Math.Max(1f, stamina.CritThreshold) : 1f;
        if (water.Depth >= 0.45f && _liquids.Supported(ent.Owner))
            reserve = 1f;
        args.Shader.SetParameter("SUBMERGE_HEIGHT", WGSwimming.Waterline(water.Depth, height, reserve, _liquids.HeadUnder(ent.Owner, water)));
        args.Shader.SetParameter("TINT_STRENGTH", 0.48f);
        args.Shader.SetParameter("SUBMERGED_ALPHA", 0.58f);
        args.Shader.SetParameter("WAVE_AMPLITUDE", 0.017f);
    }

    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private SharedItemSystem _items = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;

    private readonly Dictionary<EntityUid, float> _contacts = new();
    private readonly HashSet<Entity<PhysicsComponent>> _near = new();
    private readonly Dictionary<EntityUid, Immersion> _immersed = new();

    private sealed class Immersion(bool temporary, TimeSpan entered)
    {
        public readonly bool Temporary = temporary;
        public TimeSpan Entered = entered;
        public bool Floating;
        public WGLiquidColumn Water; // SCM
        public SwimStroke Stroke; // SCM
        public float StartCover;
        public float StartOffset;
        public float Cover;
        public float Offset;
    }

    private void InitializeObjects()
    {
        _liquids.SurfaceChanged += OnSurfaceChanged;
        SubscribeLocalEvent<PhysicsComponent, MoveEvent>(OnBodyMove);
        SubscribeLocalEvent<PhysicsComponent, MapInitEvent>(Recheck);
        SubscribeLocalEvent<PhysicsComponent, PhysicsBodyTypeChangedEvent>(Recheck);
        SubscribeLocalEvent<PhysicsComponent, VehicleWaterLiftChangedEvent>(OnLiftChanged); // SCM
        SubscribeLocalEvent<PhysicsComponent, WeightlessnessChangedEvent>(Recheck);
        SubscribeLocalEvent<PhysicsComponent, PhysicsBodyStatusChangedEvent>(OnLanding);
        SubscribeLocalEvent<PhysicsComponent, ComponentRemove>(OnBodyRemoved);
        SubscribeLocalEvent<ThrownItemComponent, ComponentRemove>(OnThrowEnded);
    }

    private void Recheck<T>(Entity<PhysicsComponent> ent, ref T args)
    {
        if (_immersed.ContainsKey(ent) || ent.Comp.BodyType != BodyType.Static && OnWaterGrid(Transform(ent)))
            _contacts.TryAdd(ent, -1f);
    }

    private bool OnWaterGrid(TransformComponent xform) =>
        xform.GridUid is { } grid && WGLiquidNetworkSystem.HasOcean(EntityManager, grid);

    private void OnBodyRemoved(EntityUid ent, PhysicsComponent body, ComponentRemove args)
    {
        _contacts.Remove(ent);
        ExitWater(ent);
    }

    private void OnBodyMove(Entity<PhysicsComponent> ent, ref MoveEvent args)
    {
        _liquids.RefreshRiders(ent, args.Component); // SCM
        if (!args.ParentChanged && args.OldPosition.Position.Floored() == args.NewPosition.Position.Floored() &&
            !HasComp<GridVehicleMoverComponent>(ent)) // SCM: a turn or sub-tile step changes the hull footprint.
            return;

        if (!_immersed.ContainsKey(ent) && (ent.Comp.BodyType == BodyType.Static || !OnWaterGrid(args.Component)))
            return;

        // Initial placement and entering PVS do not mean the body just hit the water.
        if (!args.OldPosition.EntityId.IsValid() || args.Entity.Comp2.EntityLifeStage < EntityLifeStage.MapInitialized)
            _contacts.TryAdd(ent, -1f);
        else
        {
            _contacts[ent] = ent.Comp.LinearVelocity.Length();
            if (args.ParentChanged && HasComp<WGSwimBelowComponent>(args.NewPosition.EntityId))
                OnDescent(ent, args);
        }
    }

    /// <summary>A deep ocean can transfer the body before a surface frame is ever drawn.</summary>
    private void OnDescent(Entity<PhysicsComponent> ent, in MoveEvent args)
    {
        if (!_levels.TryMapUp(args.NewPosition.EntityId, out var sea) ||
            !TryComp(args.OldPosition.EntityId, out TransformComponent? from) || from.MapUid != sea.Owner ||
            !TryComp<SpriteComponent>(ent, out var sprite) || !sprite.Visible || _sprites.HasPostShader(sprite, ContentPostShaderIds.Stealth) ||
            !_turf.TryGetTileRef(new EntityCoordinates(sea.Owner, args.NewPosition.Position), out var tile))
            return;

        var water = _liquids.At(sea.Owner, tile.Value.GridIndices, tile.Value.Tile);
        if (water is not { Infinite: true, Depth: >= WGSwimming.MinimumDepth })
            return;

        var size = SizeOf((ent.Owner, sprite));
        _wake.Impact(from.MapID, sea.Owner, args.NewPosition.Position,
            ImpactSize(size, ent.Comp.LinearVelocity.Length(), water.Depth), water.Tint, ent.Owner);
    }

    /// <summary>Amount of the projected seabed descent still to draw.</summary>
    public float Descending(EntityUid uid) => _wake.Descending(uid);

    /// <summary>A replicated throw can end after the last motion and body status notifications.</summary>
    private void OnThrowEnded(EntityUid uid, ThrownItemComponent thrown, ComponentRemove args)
    {
        if (!TerminatingOrDeleted(uid) && TryComp<PhysicsComponent>(uid, out var body) && OnWaterGrid(Transform(uid)))
            _contacts[uid] = Math.Max(_contacts.GetValueOrDefault(uid), Math.Max(2f, body.LinearVelocity.Length()));
    }

    private void OnLanding(Entity<PhysicsComponent> ent, ref PhysicsBodyStatusChangedEvent args)
    {
        if (!_immersed.ContainsKey(ent) && !OnWaterGrid(Transform(ent)))
            return;
        if (args.NewStatus == BodyStatus.OnGround)
            _contacts[ent] = Math.Max(2f, ent.Comp.LinearVelocity.Length());
        else
            _contacts.TryAdd(ent, -1f);
    }

    /// <summary>Flooding, draining and bridges can change contact without a move.</summary>
    private void OnSurfaceChanged(EntityCoordinates at, float radius)
    {
        if (_immersed.Count == 0 && !WGLiquidNetworkSystem.HasOcean(EntityManager, at.EntityId))
            return;
        _lookup.GetEntitiesInRange(at, radius, _near, LookupFlags.Dynamic | LookupFlags.Sundries);
        foreach (var ent in _near)
            _contacts.TryAdd(ent, -1f);
        _near.Clear();
    }

    // SCM-start
    private void OnLiftChanged(Entity<PhysicsComponent> ent, ref VehicleWaterLiftChangedEvent args)
    {
        Recheck(ent, ref args);
        if (TryComp<StrapComponent>(ent, out var strap))
        {
            foreach (var rider in strap.BuckledEntities)
                _contacts.TryAdd(rider, -1f);
        }
    }

    internal bool IsVehiclePart(EntityUid vehicle, EntityUid child, TransformComponent xf) =>
        HasComp<GridVehicleMoverComponent>(vehicle) &&
        (_vehicles.IsVisualPart(vehicle, child) || xf.GridUid is { } grid && _liquids.Exposed(child, xf, grid));

    internal float Rain(EntityUid grid) =>
        HasComp<MapComponent>(grid) && _overlays.TryGetOverlay<WGGroundCoverOverlay>(out var cover)
            ? cover.GetRain(grid) : 0f;

    internal float HullFoam(EntityUid uid)
    {
        if (!TryVehicleWater(uid, out var water) || !water.Infinite ||
            !TryComp<GridVehicleMoverComponent>(uid, out var mover))
            return 0f;

        return 0.55f + 0.35f * Math.Clamp(MathF.Abs(mover.CurrentSpeed) / 8f, 0f, 1f);
    }

    internal float VehicleLayer(EntityUid source, EntityUid sprite)
    {
        if (!HasComp<GridVehicleMoverComponent>(source))
            return 0f;
        return sprite != source && (_vehicles.IsTurretPart(source, sprite) || HasComp<BuckleComponent>(sprite)) ? 2f : 1f;
    }

    internal bool TryVehicleWater(EntityUid uid, out WGLiquidColumn water)
    {
        water = default;
        if (!HasComp<GridVehicleMoverComponent>(uid) || !_immersed.TryGetValue(uid, out var entry))
            return false;

        water = entry.Water;
        return water.Depth > 0f;
    }

    private WGLiquidColumn VisualContact(EntityUid uid, PhysicsComponent body)
    {
        var water = _liquids.Contact(uid);
        if (water.Depth > 0f || !HasComp<GridVehicleMoverComponent>(uid) ||
            Transform(uid) is not { GridUid: { } grid } xf || xf.ParentUid != grid ||
            body.BodyStatus == BodyStatus.InAir || _liquids.Hovers(uid) || _gravity.IsWeightless(uid) ||
            !OnWaterGrid(xf) || !_mover.TryGetVehicleFootprint(uid, grid, _footprint))
            return water;

        foreach (var cell in _footprint)
        {
            var sample = _liquids.WaterAt(grid, cell);
            if (sample.Depth > water.Depth)
                water = sample;
        }
        return water;
    }
    // SCM-end

    /// <summary>Resolve once after prediction, inventory transfers and throw landing agree on the parent.</summary>
    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        foreach (var (uid, speed) in _contacts)
        {
            if (TerminatingOrDeleted(uid) || !TryComp<PhysicsComponent>(uid, out var body) ||
                body.BodyType is not (BodyType.Dynamic or BodyType.KinematicController) ||
                Transform(uid).Anchored || HasComp<MapGridComponent>(uid) ||
                TryComp<ProjectileComponent>(uid, out var projectile) && !projectile.OnlyCollideWhenShot ||
                HasComp<ThrownItemComponent>(uid) || !TryComp<SpriteComponent>(uid, out var sprite) ||
                VisualContact(uid, body) is not { Depth: > 0 } water) // SCM
            {
                ExitWater(uid);
                continue;
            }

            // SCM-start
            if (_immersed.TryGetValue(uid, out var existing))
            {
                existing.Water = water;
                continue;
            }
            // SCM-end

            var temporary = !HasComp<TileShaderTargetComponent>(uid);
            if (temporary)
                AddComp<TileShaderTargetComponent>(uid);
            var impact = speed >= 0f && sprite.Visible && !_sprites.HasPostShader(sprite, ContentPostShaderIds.Stealth);
            _immersed.Add(uid, new Immersion(temporary, impact ? _time.RealTime : _time.RealTime - TimeSpan.FromSeconds(1))
            {
                Floating = _liquids.Floats(uid),
                Water = water, // SCM
            });
            if (!impact || Transform(uid) is not { GridUid: { } grid } xf)
                continue;

            var size = SizeOf((uid, sprite));
            var strength = ImpactSize(size, Math.Max(speed, body.LinearVelocity.Length()), water.Depth);
            var position = Vector2.Transform(_transform.GetWorldPosition(uid), _transform.GetInvWorldMatrix(grid));
            _wake.Impact(xf.MapID, grid, position, strength, water.Tint);
        }
        _contacts.Clear();
        DrawSteps(); // SCM
    }

    private void ExitWater(EntityUid uid)
    {
        if (_immersed.Remove(uid, out var entry) && entry.Temporary && !TerminatingOrDeleted(uid))
            RemComp<TileShaderTargetComponent>(uid);
    }

    /// <summary>Storage footprint distinguishes small items sharing the same 32-pixel canvas.</summary>
    private Vector2 SizeOf(Entity<SpriteComponent> sprite)
    {
        var size = _sprites.GetLocalBounds(sprite).Size;
        if (!TryComp<ItemComponent>(sprite.Owner, out var item))
            return size;

        var area = 0;
        var shape = _items.GetItemShape(item);
        for (var i = 0; i < shape.Count; i++)
            area += (shape[i].Width + 1) * (shape[i].Height + 1);
        return size * Math.Clamp(0.35f * MathF.Sqrt(area), 0.3f, 1.4f);
    }

    /// <summary>Shallow water limits spray, even for large fast bodies.</summary>
    public static float ImpactSize(Vector2 size, float speed, float depth) =>
        Math.Clamp(0.12f + MathF.Sqrt(size.X * size.Y) * 0.26f + speed * 0.045f, 0.18f, 1.15f)
        * Math.Clamp(MathF.Sqrt(depth), 0.2f, 1f);

    /// <summary>Sink through the waterline, keeping animated offsets out of the sprite and inventory icon.</summary>
    private void ObjectWaterline(EntityUid uid, Immersion entry, WGLiquidColumn water, float height, ref TileShaderParametersEvent args)
    {
        var now = _time.RealTime;
        var floating = _liquids.Floats(uid);
        if (floating != entry.Floating)
        {
            entry.StartCover = entry.Cover;
            entry.StartOffset = entry.Offset;
            entry.Floating = floating;
            entry.Entered = now;
        }
        var age = (float) (now - entry.Entered).TotalSeconds;
        var t = Math.Clamp(age / 0.46f, 0f, 1f);
        t *= 2f - t;
        var bob = MathF.Sin((float) now.TotalSeconds * 3.2f + (int) uid % 17);
        var depth = Math.Clamp(water.Depth / Math.Max(0.12f, height * 0.65f), 0f, 1f);
        var cover = floating ? Math.Min(depth, 0.39f - 0.04f * bob) : depth * 1.08f;
        var offset = floating ? 0.04f * bob : -0.06f * depth;
        entry.Cover = entry.StartCover + (cover - entry.StartCover) * t;
        entry.Offset = entry.StartOffset + (offset - entry.StartOffset) * t;
        var amount = Math.Clamp(water.Depth * 0.55f, 0f, 1f) * Math.Min(1f, entry.Cover);
        args.Shader.SetParameter("WG_VERTICAL_OFFSET", entry.Offset);
        args.Shader.SetParameter("SUBMERGE_HEIGHT", height * entry.Cover);
        args.Shader.SetParameter("TINT_STRENGTH", 0.23f + 0.39f * amount);
        args.Shader.SetParameter("SUBMERGED_ALPHA", 0.86f - 0.47f * amount);
        args.Shader.SetParameter("WAVE_AMPLITUDE", 0.006f + 0.013f * amount);
    }
}
