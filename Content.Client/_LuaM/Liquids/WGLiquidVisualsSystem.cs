/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1207 (810f086f60), Happyowl93 and pepe.
 * See AGPLv3.txt for details.
 */

using Content.Client.Graphics;
using Content.Client._Mono.Tiles;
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

namespace Content.Client._LuaM.Liquids;

/// <summary>Moves the existing wading shader's waterline with the local column.</summary>
public sealed partial class WGLiquidVisualsSystem : EntitySystem
{
    [Dependency] private IGameTiming _time = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private WGLiquidSystem _liquids = default!;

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
    }

    public override void Shutdown()
    {
        _liquids.SurfaceChanged -= OnSurfaceChanged;
        _overlays.RemoveOverlay<WGWakeOverlay>();
        _overlays.RemoveOverlay<WGSplashOverlay>();
        _immersed.Clear();
        _contacts.Clear();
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

    private void OnStep(Entity<TileShaderTargetComponent> ent, ref MoveEvent ev)
    {
        if (!_immersed.ContainsKey(ent) || !HasComp<InputMoverComponent>(ent) ||
            ev.NewPosition.Position.Floored() == ev.OldPosition.Position.Floored() ||
            _liquids.Contact(ent, out var tile) is not { Depth: > 0 } water)
            return;
        var glow = 0f;
        if (water.Infinite && TryComp<MapLightComponent>(ev.Component.MapUid, out var light) &&
            light.AmbientLightColor.G < 0.36f && _turf.GetContentTileDefinition(tile).WGSeabedTile != null)
            glow = Math.Clamp((0.36f - light.AmbientLightColor.G) * 4f, 0f, 1f);

        _wake.Add(ev.Component.MapID, _transform.GetWorldPosition(ent.Owner),
            0.35f + MathF.Min(water.Depth, 1f) * 0.22f, glow);
    }

    private void OnWaterline(Entity<TileShaderTargetComponent> ent, ref TileShaderParametersEvent args)
    {
        if (args.Tile.WGLiquidDepth <= 0f && !HasComp<WGLiquidSurfaceComponent>(Transform(ent).GridUid))
            return;
        var water = _liquids.Contact(ent);
        if (water.Depth <= 0)
            return;
        var height = 1f;
        if (TryComp<SpriteComponent>(ent, out var sprite))
        {
            var bounds = _sprites.GetLocalBounds((ent.Owner, sprite));
            // The post-shader target already follows pixel shifts. Ignore oversized equipment layers on humanoids.
            height = MathF.Max(0.01f, HasComp<HumanoidAppearanceComponent>(ent)
                ? MathF.Abs(sprite.Scale.Y) : bounds.Height);
            args.Shader.SetParameter("GROUND", -height * 0.5f - bounds.Center.Y);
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
        if (!args.ParentChanged && args.OldPosition.Position.Floored() == args.NewPosition.Position.Floored())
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
                _liquids.Contact(uid) is not { Depth: > 0 } water)
            {
                ExitWater(uid);
                continue;
            }

            if (_immersed.ContainsKey(uid))
                continue;

            var temporary = !HasComp<TileShaderTargetComponent>(uid);
            if (temporary)
                AddComp<TileShaderTargetComponent>(uid);
            var impact = speed >= 0f && sprite.Visible && !_sprites.HasPostShader(sprite, ContentPostShaderIds.Stealth);
            _immersed.Add(uid, new Immersion(temporary, impact ? _time.RealTime : _time.RealTime - TimeSpan.FromSeconds(1))
            {
                Floating = _liquids.Floats(uid),
            });
            if (!impact || Transform(uid) is not { GridUid: { } grid } xf)
                continue;

            var size = SizeOf((uid, sprite));
            var strength = ImpactSize(size, Math.Max(speed, body.LinearVelocity.Length()), water.Depth);
            var position = Vector2.Transform(_transform.GetWorldPosition(uid), _transform.GetInvWorldMatrix(grid));
            _wake.Impact(xf.MapID, grid, position, strength, water.Tint);
        }
        _contacts.Clear();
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
