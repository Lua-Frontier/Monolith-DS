/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Client.Clickable;
using Content.Client.Storage.Components;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared._Mono.ShipGuns;
using Content.Shared.Buckle.Components;
using Content.Shared.Climbing.Components;
using Content.Shared.Foldable;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Placeable;
using Content.Shared.Projectiles;
using Content.Shared.Stealth.Components;
using Content.Shared.Vehicle.Components;
using Content.Shared.VendingMachines;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Graphics;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;
using Depth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._LuaM.Graphics;

// Both overlays use the same candidates and the same poses for this frame.
internal sealed partial class ObjectEffectSources
{
    private enum Kind : byte { Item, Seat, Furniture, Vehicle }

    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IEyeManager _eyes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IClickMapManager _clickMaps = default!;

    private readonly record struct Candidate(
        EntityUid Uid, SpriteComponent Sprite, TransformComponent Transform, Kind Kind,
        Vector2 Position, Angle Rotation, float Distance);

    private readonly FoldableSystem _foldable;
    private readonly SpriteTreeSystem _spriteTree;
    private readonly SharedTransformSystem _transforms;
    private readonly SharedMapSystem _maps;
    private readonly OccluderSystem _occluders;
    private readonly SpriteSystem _sprites;
    private readonly List<Entity<SpriteComponent, TransformComponent>> _nearby = new();
    private readonly List<Candidate> _objects = new();
    private readonly Dictionary<(EntityUid Parent, Vector2i Cell), (int Index, Vector2 Anchor)> _stacks = new();
    private readonly Dictionary<(Texture Frame, bool Mounted), (Box2 Bounds, Box2 Support, Vector2[] Outline, bool Diagonal)> _bounds = new();
    private static readonly Matrix3x2 DiagonalBasis = Matrix3x2.CreateRotation(-MathF.PI / 4f);
    private const int MaxFrameSize = 128;
    private const int MaxMountSize = 256;
    private readonly int[] _rowCoverage = new int[MaxMountSize];
    private readonly List<(int Owner, int Emitter, Box2 Bounds)> _itemLights = new();
    private readonly List<(int Owner, Box2 Bounds, Texture Texture, Matrix3x2 Transform, float Alpha)> _covers = new();
    public readonly List<(int Emitter, Texture Texture, Matrix3x2 Transform, float Alpha)> Masks = new();
    private MapId? _map;
    private uint? _frame;
    private bool _shadows;
    private bool _glow;

    public readonly List<(Box2 Quad, float Alpha, Matrix3x2 ToWorld)> Contacts = new();
    public readonly List<(Box2 Quad, float Alpha, Matrix3x2 ToWorld)> VehicleContacts = new();
    public readonly List<(Texture Texture, Matrix3x2 Transform, Color Tint)> Emitters = new();

    public ObjectEffectSources()
    {
        IoCManager.InjectDependencies(this);
        _foldable = _entities.System<FoldableSystem>();
        _spriteTree = _entities.System<SpriteTreeSystem>();
        _transforms = _entities.System<SharedTransformSystem>();
        _maps = _entities.System<SharedMapSystem>();
        _occluders = _entities.System<OccluderSystem>();
        _sprites = _entities.System<SpriteSystem>();
    }

    public void SetEnabled(bool shadows, bool glow)
    {
        _frame = null;
        _shadows = shadows;
        _glow = glow;
        if (!shadows && !glow)
            _bounds.Clear();
        if (!glow)
        {
            Emitters.Clear();
            Masks.Clear();
        }
    }

    private static bool ObjectLayer(int depth) =>
        depth >= (int) Depth.Objects && depth <= (int) Depth.Items && depth != (int) Depth.WallMountedItems;

    private bool IsVehicle(EntityUid uid) =>
        _entities.HasComponent<GridVehicleMoverComponent>(uid) ||
        _entities.HasComponent<VehicleComponent>(uid) &&
        (!_entities.TryGetComponent(uid, out FoldableComponent? foldable) || !_foldable.IsFolded(uid, foldable));

    private void Collect(MapId map, Box2 area, Angle eyeRotation)
    {
        // Query the same tree as Clyde after the frame's container and transform updates.
        _stacks.Clear();
        _spriteTree.QueryAabb(_nearby, map, area);
        foreach (var (uid, sprite, xform) in _nearby)
        {
            // Vehicles change draw depth to put the driver in front of or behind the hull.
            var depth = sprite.DrawDepth;
            var regular = ObjectLayer(depth);
            var mountLayer = depth == (int) Depth.OverMobs || depth == (int) Depth.Overdoors;
            if (!regular && (!_shadows || !mountLayer && depth != (int) Depth.Doors && depth != (int) Depth.WallMountedItems))
                continue;

            if (!sprite.AddToTree || sprite.Color.A <= 0f || xform.MapID != map ||
                xform.ParentUid != xform.GridUid && xform.ParentUid != xform.MapUid ||
                _entities.HasComponent<MobStateComponent>(uid) || _entities.HasComponent<ProjectileComponent>(uid) ||
                _entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled)
                continue;

            Kind kind;
            var seat = _entities.HasComponent<StrapComponent>(uid);
            if (_shadows && seat && IsVehicle(uid))
                kind = Kind.Vehicle;
            else if (!regular)
            {
                if (!mountLayer || !_entities.HasComponent<ShipGunTypeComponent>(uid))
                    continue;

                kind = Kind.Furniture;
            }
            else if (_entities.HasComponent<ItemComponent>(uid))
                kind = Kind.Item;
            else if (seat)
                kind = Kind.Seat;
            else if (_entities.HasComponent<ClimbableComponent>(uid) || _entities.HasComponent<EntityStorageComponent>(uid) ||
                     _entities.HasComponent<PlaceableSurfaceComponent>(uid) || _entities.HasComponent<VendingMachineComponent>(uid))
                kind = Kind.Furniture;
            else
                continue;

            var (position, rotation) = _transforms.GetWorldPositionRotation(xform);
            if (!area.Contains(position))
                continue;

            var source = new Candidate(uid, sprite, xform, kind, position, rotation,
                Vector2.DistanceSquared(position, area.Center));
            if (kind == Kind.Item && TryStack(source, eyeRotation))
                continue;

            _objects.Add(source);
        }

        _nearby.Clear();
        if (_glow)
        {
            _objects.Sort(static (a, b) => a.Distance != b.Distance
                ? a.Distance.CompareTo(b.Distance)
                : a.Uid.CompareTo(b.Uid));
        }
    }

    private bool TryStack(in Candidate item, Angle eyeRotation)
    {
        // Work in grid coordinates so rotating a shuttle or the camera cannot split a pile.
        // Look across cell boundaries, but keep distinct items on the same tile independent.
        const float reach = 3f / EyeManager.PixelsPerMeter;
        var parent = item.Transform.ParentUid;
        var pos = item.Transform.LocalPosition;
        var cell = new Vector2i((int) MathF.Floor(pos.X / reach), (int) MathF.Floor(pos.Y / reach));
        for (var y = -1; y <= 1; y++)
        for (var x = -1; x <= 1; x++)
        {
            if (!_stacks.TryGetValue((parent, cell + new Vector2i(x, y)), out var stack))
                continue;

            var delta = Vector2.Abs(pos - stack.Anchor);
            if ((x != 0 && delta.X >= reach) || (y != 0 && delta.Y >= reach))
                continue;

            if (DrawnAbove(item, _objects[stack.Index], eyeRotation))
                _objects[stack.Index] = item;
            return true;
        }

        _stacks.Add((parent, cell), (_objects.Count, pos));
        return false;
    }

    // Follow Clyde's draw order. Only the visible item contributes its full set of layers.
    private bool DrawnAbove(in Candidate item, in Candidate top, Angle eyeRotation)
    {
        if (item.Sprite.DrawDepth != top.Sprite.DrawDepth)
            return item.Sprite.DrawDepth > top.Sprite.DrawDepth;
        if (item.Sprite.RenderOrder != top.Sprite.RenderOrder)
            return item.Sprite.RenderOrder > top.Sprite.RenderOrder;

        var y = Bottom(item, eyeRotation);
        var otherY = Bottom(top, eyeRotation);
        return y != otherY ? y < otherY : item.Uid.CompareTo(top.Uid) > 0;
    }

    private float Bottom(in Candidate item, Angle eyeRotation)
    {
        var sprite = item.Sprite;
        var rotation = sprite.NoRotation ? Angle.Zero : item.Rotation + eyeRotation;
        var box = _sprites.GetLocalBounds((item.Uid, sprite));
        return eyeRotation.RotateVec(item.Position).Y + rotation.RotateVec(sprite.Offset).Y +
               new Box2Rotated(box, rotation + sprite.Rotation).CalcBoundingBox().Bottom;
    }

    public bool Prepare(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { } eye || eye != _eyes.CurrentEye)
            return false;
        if (_frame == _timing.CurFrame && _map == args.MapId)
            return true;

        _frame = _timing.CurFrame;
        _map = args.MapId;
        Contacts.Clear();
        VehicleContacts.Clear();
        Emitters.Clear();
        Masks.Clear();
        Collect(args.MapId, args.WorldAABB.Enlarged(1f), eye.Rotation);

        for (var owner = 0; owner < _objects.Count; owner++)
        {
            var (uid, sprite, xform, kind, position, rotation, _) = _objects[owner];
            var cast = _shadows && xform.GridUid is { } gridId &&
                       _entities.TryGetComponent(gridId, out MapGridComponent? grid) &&
                       _maps.TryGetTileRef(gridId, grid, position, out var tile) && !tile.Tile.IsEmpty;
            var regular = ObjectLayer(sprite.DrawDepth);
            var emit = _glow && regular && Emitters.Count < ItemGlowOverlay.Capacity;
            // Even non-emitting items and items past the light budget can cover a source.
            var mask = _glow && kind == Kind.Item;
            if (!cast && !emit && !mask)
                continue;

            var angle = (rotation + eye.Rotation).Reduced().FlipPositive();
            var transform = sprite.LocalMatrix * Matrix3Helpers.CreateTransform(position,
                sprite.NoRotation ? -eye.Rotation : sprite.SnapCardinals ? rotation - angle.RoundToCardinalAngle() : rotation);
            var contactKind = kind == Kind.Item && (sprite.NoRotation || sprite.SnapCardinals)
                ? Kind.Furniture
                : kind;
            var mounted = cast && kind == Kind.Furniture && (!regular || _entities.HasComponent<ShipGunTypeComponent>(uid));
            var basis = Matrix3x2.Identity;
            var toWorld = Matrix3x2.Identity;
            var bounds = default(Box2);
            var alpha = 0f;
            var checkedSource = false;
            for (var i = 0; _sprites.TryGetLayer((uid, sprite), i, out var layer, false); i++)
            {
                if (!layer.Visible || layer.Blank || layer.Color.A <= 0f || layer.CopyToShaderParameters != null)
                    continue;

                var unshaded = layer.ShaderPrototype == SpriteSystem.UnshadedId;
                if (!mask && (unshaded ? !emit : !cast))
                    continue;

                // Match SpriteSystem.RenderLayer, including the direction used before an override.
                var state = layer.ActualState;
                var dir = state == null ? RsiDirection.South : SpriteComponent.Layer.GetDirection(state.RsiDirections, angle);
                // One reference frame keeps the footprint stable when the camera switches RSI directions.
                // Lights and screen-aligned riders still use the displayed frame.
                var mountFrame = mounted && !unshaded;
                var hullFrame = kind == Kind.Vehicle && !unshaded;
                if ((mountFrame || hullFrame) && !sprite.NoRotation && !sprite.SnapCardinals && !sprite.EnableDirectionOverride &&
                    layer.DirOffset == default && layer.RenderingStrategy == LayerRenderingStrategy.UseSpriteStrategy)
                    dir = RsiDirection.South;

                layer.GetLayerDrawMatrix(dir, out var local);
                if (state != null && sprite.EnableDirectionOverride)
                    dir = sprite.DirectionOverride.Convert(state.RsiDirections);
                dir = dir.OffsetRsiDir(layer.DirOffset);
                var texture = state?.GetFrame(dir, layer.AnimationFrame) ?? layer.Texture;
                var limit = mountFrame || hullFrame ? MaxMountSize : MaxFrameSize;
                if (texture == null || texture.Width > limit || texture.Height > limit)
                    continue;

                var matrix = transform;
                if (sprite.GranularLayersRendering && layer.RenderingStrategy != LayerRenderingStrategy.UseSpriteStrategy)
                {
                    var orientation = layer.RenderingStrategy switch
                    {
                        LayerRenderingStrategy.NoRotation => -eye.Rotation,
                        LayerRenderingStrategy.SnapToCardinals => rotation - angle.RoundToCardinalAngle(),
                        _ => rotation,
                    };
                    matrix = sprite.LocalMatrix * Matrix3Helpers.CreateTransform(position, orientation);
                }

                matrix = local * matrix;
                var emitter = -1;
                if (unshaded && emit)
                {
                    if (texture.Width < 2 || texture.Height < 2)
                        continue;

                    if (!checkedSource && eye.DrawFov &&
                        !_occluders.InRangeUnoccluded(eye.Position, new MapCoordinates(position, args.MapId), 0f, true))
                    {
                        emit = false;
                        continue;
                    }

                    checkedSource = true;
                    emitter = Emitters.Count;
                    Emitters.Add((texture, matrix, layer.Color * sprite.Color));
                    emit = Emitters.Count < ItemGlowOverlay.Capacity;
                    if (!mask)
                        continue;
                }

                if (!_bounds.TryGetValue((texture, mountFrame), out var pixels))
                {
                    if (_bounds.Count >= 4096)
                        _bounds.Clear();
                    var rows = _rowCoverage.AsSpan(0, texture.Height);
                    var frame = _clickMaps.GetOpaqueFrame(texture, layer.ActualRsi, layer.State, dir, layer.AnimationFrame, rows);
                    // Tools are often drawn diagonally within a square RSI. Pick the tighter box once.
                    var diagonal = frame.Outline.Length > 0 ? Project(frame.Bounds, frame.Outline, DiagonalBasis) : default;
                    pixels = (frame.Bounds, SupportBounds(frame.Bounds, frame.Outline, rows, mountFrame), frame.Outline,
                        diagonal.Width * diagonal.Height < frame.Bounds.Width * frame.Bounds.Height * 0.85f);
                    _bounds.Add((texture, mountFrame), pixels);
                }

                if (pixels.Outline.Length == 0)
                    continue;

                var pixelToWorld = Matrix3x2.CreateScale(1f / EyeManager.PixelsPerMeter) * matrix;
                if (mask)
                {
                    var area = pixelToWorld.TransformBox(pixels.Bounds);
                    _covers.Add((owner, area, texture, matrix, sprite.Color.A * layer.Color.A));
                    if (emitter >= 0)
                        _itemLights.Add((owner, emitter, area));
                }

                if (unshaded || !cast)
                    continue;

                if (alpha == 0f)
                {
                    // Measure every layer in the first solid layer's frame. For an upright machine
                    // this includes the residual rotation after the engine snaps to a cardinal.
                    var flat = contactKind == Kind.Item;
                    var axis = Vector2.TransformNormal(flat && pixels.Diagonal ? Vector2.One : Vector2.UnitX, matrix);
                    if (axis.LengthSquared() < 0.000001f)
                        continue;

                    // A horizontal flip must not move the base to the top of the sprite.
                    if (!flat && matrix.GetDeterminant() < 0f)
                        axis = -axis;

                    axis = Vector2.Normalize(axis);
                    var shift = flat ? (rotation - xform.LocalRotation).RotateVec(new Vector2(0f, -0.045f)) : Vector2.Zero;
                    basis = new Matrix3x2(axis.X, -axis.Y, axis.Y, axis.X, 0f, 0f);
                    toWorld = new Matrix3x2(axis.X, axis.Y, -axis.Y, axis.X, shift.X, shift.Y);
                }

                var projection = pixelToWorld * basis;
                var footprint = contactKind == Kind.Furniture && pixels.Support != pixels.Bounds
                    ? projection.TransformBox(pixels.Support)
                    : Project(pixels.Bounds, pixels.Outline, projection);
                bounds = alpha == 0f ? footprint : bounds.Union(footprint);
                alpha = MathF.Max(alpha, layer.Color.A);
            }

            if (alpha <= 0f)
                continue;

            alpha *= sprite.Color.A;
            if (kind != Kind.Vehicle)
            {
                AddContact(bounds, contactKind, alpha, toWorld);
                continue;
            }

            // Steering rotates the footprint, but the drop stays in world space.
            if (sprite.NoRotation || sprite.SnapCardinals)
            {
                // Screen-aligned bikes use a small oval under the visible frame.
                toWorld.Translation = new Vector2(0f, -2f / EyeManager.PixelsPerMeter);
                var oval = Box2.CenteredAround(bounds.Center, bounds.Size * new Vector2(1.34f, 1.06f));
                Contacts.Add((oval, alpha * 0.58f, toWorld));
                continue;
            }

            toWorld.Translation = new Vector2(0f, -4f / EyeManager.PixelsPerMeter);
            var pivot = Vector2.Transform(transform.Translation, basis);
            var margin = Math.Clamp(MathF.Min(bounds.Width, bounds.Height) * 0.12f, 0.08f, 0.22f);
            var quad = Box2.CenteredAround(pivot, bounds.Size + new Vector2(2f * margin));
            VehicleContacts.Add((quad, alpha * 0.52f, toWorld));
        }

        // Only overlapping foreground layers need a draw into the source atlas.
        // Each light has one contiguous run of masks, so it only needs one scissor.
        if (_itemLights.Count > 0)
        {
            _covers.Sort(static (a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
            _itemLights.Sort(static (a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
        }

        var first = 0;
        foreach (var light in _itemLights)
        {
            while (first < _covers.Count && _covers[first].Bounds.Right < light.Bounds.Left)
                first++;

            for (var i = first; i < _covers.Count; i++)
            {
                var cover = _covers[i];
                if (cover.Bounds.Left > light.Bounds.Right)
                    break;
                if (light.Owner == cover.Owner || !light.Bounds.Intersects(cover.Bounds) ||
                    !DrawnAbove(_objects[cover.Owner], _objects[light.Owner], eye.Rotation))
                    continue;

                Masks.Add((light.Emitter, cover.Texture, cover.Transform, cover.Alpha));
            }
        }

        _itemLights.Clear();
        _covers.Clear();
        _objects.Clear();
        return true;
    }

    // Row coverage is measured in the original sprite, so turning the camera cannot
    // change the chosen base. Require a sustained widening, including tapered shoulders.
    private static Box2 SupportBounds(Box2 bounds, Vector2[] outline, ReadOnlySpan<int> rows, bool mounted)
    {
        if (outline.Length == 0)
            return bounds;

        var peak = 0;
        foreach (var width in rows)
            peak = Math.Max(peak, width);

        // On long mounts even the projecting part can be over half as wide as the body.
        // Look for a sustained gain over its average coverage near the sprite's pivot.
        var extended = mounted && bounds.Height > EyeManager.PixelsPerMeter && -bounds.Bottom >= peak * 0.8f;
        var covered = 0;
        for (var i = outline.Length - 1; i >= 0;)
        {
            var right = outline[i--];
            var left = i >= 0 && outline[i].Y == right.Y ? outline[i--] : right;
            var y = (int) (rows.Length / 2f - right.Y);
            var bottom = right.Y - 0.5f;
            var length = bottom - bounds.Bottom;
            var threshold = 0.48f * peak;
            if (extended)
            {
                threshold = Math.Clamp(1.3f * covered / MathF.Max(1f, length), threshold, 0.8f * peak);
                covered += rows[y];
                if (-bottom > peak * 0.6f)
                    continue;
            }

            if (rows[y] < threshold)
            {
                // Widely spaced furniture legs can still carry the whole object.
                if (!mounted && right.X - left.X + 1f >= bounds.Width * 0.75f)
                    break;
                continue;
            }

            if (length < MathF.Max(4f, bounds.Height * 0.12f))
                break;
            if (y < 2 || rows[y - 1] < threshold || rows[y - 2] < threshold)
                continue;

            return new Box2(left.X - 0.5f, bottom, right.X + 0.5f, bounds.Top);
        }

        return bounds;
    }

    private static Box2 Project(Box2 bounds, Vector2[] outline, Matrix3x2 transform)
    {
        if (MathF.Abs(transform.M12) + MathF.Abs(transform.M21) < 0.00001f ||
            MathF.Abs(transform.M11) + MathF.Abs(transform.M22) < 0.00001f)
            return transform.TransformBox(bounds);

        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var point in outline)
        {
            var p = Vector2.Transform(point, transform);
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }

        // Expand pixel centers by the projected half-pixel along each axis.
        var pad = new Vector2(MathF.Abs(transform.M11) + MathF.Abs(transform.M21),
            MathF.Abs(transform.M12) + MathF.Abs(transform.M22)) * 0.5f;
        return new Box2(min - pad, max + pad);
    }

    private void AddContact(Box2 bounds, Kind kind, float alpha, Matrix3x2 toWorld)
    {
        if (kind == Kind.Item)
        {
            var extent = Vector2.Clamp(bounds.Size, new Vector2(0.06f), new Vector2(3f));
            var oval = Box2.CenteredAround(bounds.Center, extent * 1.24f + new Vector2(0.16f));
            Contacts.Add((oval, alpha * 0.58f, toWorld));
            return;
        }

        // Upright furniture still needs a narrow shadow at the visible base.
        var width = Math.Clamp(bounds.Width, 0.1f, 3f);
        var center = new Vector2(bounds.Center.X, bounds.Bottom);
        var size = new Vector2(width * 1.44f, 0.30f);
        Contacts.Add((Box2.CenteredAround(center, size), alpha * 0.62f, toWorld));
        if (kind != Kind.Seat || width > 0.78f)
            return;

        var leg = new Vector2(width * 0.40f, 0f);
        var pad = new Vector2(width * 0.32f, 0.10f);
        Contacts.Add((Box2.CenteredAround(center - leg, pad), alpha * 0.45f, toWorld));
        Contacts.Add((Box2.CenteredAround(center + leg, pad), alpha * 0.45f, toWorld));
    }
}
