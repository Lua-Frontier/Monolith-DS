/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Client.Clickable;
using Content.Client.Storage.Components;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared._Mono.ShipGuns;
using Content.Shared.Buckle.Components;
using Content.Shared.Climbing.Components;
using Content.Shared.Foldable;
using Content.Shared.Item;
using Content.Shared.Maps; // SCM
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

namespace Content.Client._SCM.Graphics;

// Both overlays use the same candidates and the same poses for this frame.
internal sealed partial class ObjectEffectSources
{
    private enum Kind : byte { Item, Seat, Furniture, Vehicle, Cover } // SCM

    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IEyeManager _eyes = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IClickMapManager _clickMaps = default!;

    private readonly record struct Candidate(
        EntityUid Uid, SpriteComponent Sprite, TransformComponent Transform, Kind Kind,
        Vector2 Position, Angle Rotation, float Distance, float Bottom, int Pile = -1); // SCM

    private readonly FoldableSystem _foldable;
    private readonly SpriteTreeSystem _spriteTree;
    private readonly SharedTransformSystem _transforms;
    private readonly SharedMapSystem _maps;
    private readonly TurfSystem _turf; // SCM
    private readonly OccluderSystem _occluders;
    private readonly SpriteSystem _sprites;
    private readonly List<Entity<SpriteComponent, TransformComponent>> _nearby = new();
    private readonly List<Candidate> _objects = new();
    private readonly Dictionary<(EntityUid Parent, Vector2i Cell), (int Index, Vector2 Anchor)> _stacks = new();
    private readonly Dictionary<(Texture Frame, bool Mounted), (Box2 Bounds, Box2 Support, Vector2[] Outline)> _bounds = new(); // SCM
    private const int MaxFrameSize = 128;
    private const int MaxMountSize = 256;
    private readonly int[] _rowCoverage = new int[MaxMountSize];
    // SCM-start
    // Limit only the emitting items in each three-pixel stack. All items can still block light.
    private const int MaxPileLights = 4;
    private readonly Dictionary<int, int> _pileLights = new();
    private readonly HashSet<(int Pile, int Layer, Texture Texture, Matrix3x2 Transform)> _itemFrames = new();
    private readonly List<(int Owner, int Layer, int Emitter, Box2 Bounds)> _lights = new();
    private readonly List<(int Owner, int Layer, Box2 Bounds, Texture Texture, Matrix3x2 Transform, float Alpha)> _covers = new();
    public readonly List<(int Emitter, Texture Texture, Matrix3x2 Transform, float Alpha)> Masks = new();
    // SCM-end
    private MapId? _map;
    private uint? _frame;
    private bool _shadows;
    private bool _glow;

    public readonly List<(Box2 Quad, float Alpha, Matrix3x2 ToWorld)> Contacts = new();
    // SCM-start
    public readonly List<(Texture Texture, Matrix3x2 Local, float Alpha)> ShadowLayers = new();
    public readonly List<(int Start, int End, Box2 Bounds, Matrix3x2 ToWorld, float Alpha)> Silhouettes = new();
    // SCM-end
    public readonly List<(Texture Texture, Matrix3x2 Transform, Color Tint)> Emitters = new();

    public ObjectEffectSources()
    {
        IoCManager.InjectDependencies(this);
        _foldable = _entities.System<FoldableSystem>();
        _spriteTree = _entities.System<SpriteTreeSystem>();
        _transforms = _entities.System<SharedTransformSystem>();
        _maps = _entities.System<SharedMapSystem>();
        _turf = _entities.System<TurfSystem>(); // SCM
        _occluders = _entities.System<OccluderSystem>();
        _sprites = _entities.System<SpriteSystem>();
    }

    public void SetEnabled(bool shadows, bool glow)
    {
        _frame = null;
        _shadows = shadows;
        _glow = glow;
        // SCM-start
        if (!shadows)
        {
            ShadowLayers.Clear();
            Silhouettes.Clear();
            Contacts.Clear();
        }
        // SCM-end
        if (!glow)
        {
            Emitters.Clear();
            Masks.Clear();
        }
    }

    private static bool ObjectLayer(int depth) =>
        depth >= (int) Depth.Objects && depth <= (int) Depth.Items && depth != (int) Depth.WallMountedItems;

    // SCM-start
    // Higher depths are drawn over the finished halo by Clyde itself.
    private bool CanCover(int depth) => _glow && depth >= (int) Depth.Objects && depth < (int) Depth.BelowMobs;

    private bool IsVehicle(EntityUid uid) =>
        _entities.HasComponent<GridVehicleMoverComponent>(uid) ||
        _entities.HasComponent<VehicleComponent>(uid) &&
        (!_entities.TryGetComponent(uid, out FoldableComponent? foldable) || !_foldable.IsFolded(uid, foldable));

    private Kind Classify(EntityUid uid, TransformComponent xform, bool regular, bool mountLayer)
    {
        if (xform.ParentUid != xform.GridUid && xform.ParentUid != xform.MapUid ||
            _entities.HasComponent<MobStateComponent>(uid) || _entities.HasComponent<ProjectileComponent>(uid))
            return Kind.Cover;

        var seat = _entities.HasComponent<StrapComponent>(uid);
        if (_shadows && seat && IsVehicle(uid))
            return Kind.Vehicle;
        if (!regular)
            return mountLayer && _entities.HasComponent<ShipGunTypeComponent>(uid) ? Kind.Furniture : Kind.Cover;
        if (_entities.HasComponent<ItemComponent>(uid))
            return Kind.Item;
        if (seat)
            return Kind.Seat;
        if (_entities.HasComponent<ClimbableComponent>(uid) || _entities.HasComponent<EntityStorageComponent>(uid) ||
            _entities.HasComponent<PlaceableSurfaceComponent>(uid) || _entities.HasComponent<VendingMachineComponent>(uid))
            return Kind.Furniture;

        return Kind.Cover;
    }

    private void Collect(MapId map, Box2 area, Angle eyeRotation)
    {
        // Query the same tree as Clyde after the frame's container and transform updates.
        _stacks.Clear();
        _pileLights.Clear();
        var stacked = false;
        _spriteTree.QueryAabb(_nearby, map, area);
        foreach (var (uid, sprite, xform) in _nearby)
        {
            // Vehicles change draw depth to put the driver in front of or behind the hull.
            var depth = sprite.DrawDepth;
            var regular = ObjectLayer(depth);
            var mountLayer = depth == (int) Depth.OverMobs || depth == (int) Depth.Overdoors;
            var canCast = _shadows &&
                          (regular || mountLayer || depth == (int) Depth.Doors || depth == (int) Depth.WallMountedItems);
            if (!canCast && !CanCover(depth))
                continue;

            if (!sprite.AddToTree || sprite.Color.A <= 0f || xform.MapID != map ||
                _entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled)
                continue;

            var (position, rotation) = _transforms.GetWorldPositionRotation(xform);
            var kind = area.Contains(position) ? Classify(uid, xform, regular, mountLayer) : Kind.Cover;
            if (kind == Kind.Cover && !CanCover(depth))
                continue;

            var bottom = CanCover(depth) || kind == Kind.Item ? Bottom(uid, sprite, position, rotation, eyeRotation) : 0f;
            var source = new Candidate(uid, sprite, xform, kind, position, rotation,
                Vector2.DistanceSquared(position, area.Center), bottom);
            if (kind == Kind.Item && TryStack(source))
            {
                stacked = true;
                continue;
            }

            _objects.Add(source);
        }

        _nearby.Clear();
        if (_glow || stacked)
        {
            // A pile must stay contiguous even when several piles are equidistant from the eye.
            _objects.Sort(static (a, b) =>
            {
                var distance = a.Distance.CompareTo(b.Distance);
                if (distance != 0)
                    return distance;
                return a.Pile != b.Pile ? a.Pile.CompareTo(b.Pile) : CompareFront(a, b);
            });
        }
    }

    private bool TryStack(in Candidate item)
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

            // Merge silhouettes later, without dropping the visible ends of a larger bottom item.
            var previous = _objects[stack.Index];
            _objects[stack.Index] = previous with { Pile = stack.Index };
            _objects.Add(item with { Distance = previous.Distance, Pile = stack.Index });
            return true;
        }

        _stacks.Add((parent, cell), (_objects.Count, pos));
        return false;
    }

    // Clyde draws lower screen edges last. Cache that edge once per sprite.
    private static int CompareFront(in Candidate a, in Candidate b)
    {
        if (a.Sprite.DrawDepth != b.Sprite.DrawDepth)
            return b.Sprite.DrawDepth.CompareTo(a.Sprite.DrawDepth);
        if (a.Sprite.RenderOrder != b.Sprite.RenderOrder)
            return b.Sprite.RenderOrder.CompareTo(a.Sprite.RenderOrder);
        return a.Bottom != b.Bottom ? a.Bottom.CompareTo(b.Bottom) : b.Uid.CompareTo(a.Uid);
    }

    private float Bottom(EntityUid uid, SpriteComponent sprite, Vector2 position, Angle worldRotation, Angle eyeRotation)
    {
        var rotation = sprite.NoRotation ? Angle.Zero : worldRotation + eyeRotation;
        var box = _sprites.GetLocalBounds((uid, sprite));
        return eyeRotation.RotateVec(position).Y + rotation.RotateVec(sprite.Offset).Y +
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
        ShadowLayers.Clear(); // SCM
        Silhouettes.Clear(); // SCM
        Emitters.Clear();
        Masks.Clear();
        Collect(args.MapId, args.WorldAABB.Enlarged(1f), eye.Rotation);

        var lastPile = -1;
        var pileBasis = Matrix3x2.Identity;
        for (var owner = 0; owner < _objects.Count; owner++)
        {
            var (uid, sprite, xform, kind, position, rotation, _, _, pile) = _objects[owner];
            var cast = _shadows && kind != Kind.Cover &&
                       xform.GridUid is { } gridId &&
                       _entities.TryGetComponent(gridId, out MapGridComponent? grid) &&
                       _maps.TryGetTileRef(gridId, grid, position, out var tile) && !tile.Tile.IsEmpty && !_turf.IsSpace(tile); // SCM
            // A hover chassis already has a separate shadow which follows the suspension.
            if (cast && kind == Kind.Vehicle && _sprites.TryGetLayer((uid, sprite), "shadow", out var shadow, false) && shadow.Visible)
                cast = false;
            var regular = ObjectLayer(sprite.DrawDepth);
            var pileLights = !_glow || pile < 0 ? 0 : _pileLights.GetValueOrDefault(pile);
            // Apply the budget between objects, never halfway through a multi-layer emitter.
            var emit = _glow && kind != Kind.Cover && regular && pileLights < MaxPileLights &&
                       Emitters.Count < ItemGlowOverlay.MaxEmitters;
            var mask = CanCover(sprite.DrawDepth);
            if (!cast && !mask)
                continue;

            var angle = (rotation + eye.Rotation).Reduced().FlipPositive();
            var transform = sprite.LocalMatrix * Matrix3Helpers.CreateTransform(position,
                sprite.NoRotation ? -eye.Rotation : sprite.SnapCardinals ? rotation - angle.RoundToCardinalAngle() : rotation);
            var silhouette = cast && kind is Kind.Item or Kind.Vehicle;
            var firstLayer = ShadowLayers.Count;
            var merge = pile >= 0 && pile == lastPile;
            var mounted = cast && kind == Kind.Furniture && (!regular || _entities.HasComponent<ShipGunTypeComponent>(uid));
            var basis = merge ? pileBasis : Matrix3x2.Identity;
            var toWorld = Matrix3x2.Identity;
            var bounds = default(Box2);
            var alpha = 0f;
            var checkedSource = false;
            for (var i = 0; _sprites.TryGetLayer((uid, sprite), i, out var layer, false); i++)
            {
                if (!layer.Visible || layer.Blank || layer.Color.A <= 0f || layer.CopyToShaderParameters != null)
                    continue;

                var unshaded = layer.ShaderPrototype == SpriteSystem.UnshadedId;
                if (!mask && unshaded)
                    continue;

                // Match SpriteSystem.RenderLayer, including the direction used before an override.
                var state = layer.ActualState;
                var dir = state == null ? RsiDirection.South : SpriteComponent.Layer.GetDirection(state.RsiDirections, angle);
                layer.GetLayerDrawMatrix(dir, out var local);
                if (state != null && sprite.EnableDirectionOverride)
                    dir = sprite.DirectionOverride.Convert(state.RsiDirections);
                dir = dir.OffsetRsiDir(layer.DirOffset);
                var texture = state?.GetFrame(dir, layer.AnimationFrame) ?? layer.Texture;
                if (texture == null)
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

                var mountFrame = mounted && !unshaded;
                var hullFrame = kind == Kind.Vehicle && !unshaded;
                var limit = mountFrame || hullFrame ? MaxMountSize : MaxFrameSize;
                var referenceFrame = mountFrame && state != null && dir != RsiDirection.South &&
                                     !sprite.NoRotation && !sprite.SnapCardinals && !sprite.EnableDirectionOverride &&
                                     layer.DirOffset == default && layer.RenderingStrategy == LayerRenderingStrategy.UseSpriteStrategy;
                if (mask && (referenceFrame || texture.Width > limit || texture.Height > limit))
                {
                    // Large and directional sprites still cover lights with their displayed frame.
                    var size = (Vector2) texture.Size / EyeManager.PixelsPerMeter;
                    var displayed = local * matrix;
                    var area = displayed.TransformBox(Box2.CenteredAround(Vector2.Zero, size));
                    _covers.Add((owner, i, area, texture, displayed, layer.Color.A * sprite.Color.A));
                }

                // Only the contact footprint uses a fixed frame when the camera switches directions.
                if (referenceFrame)
                {
                    dir = RsiDirection.South;
                    texture = state!.GetFrame(dir, layer.AnimationFrame);
                    layer.GetLayerDrawMatrix(dir, out local);
                }

                if (texture.Width > limit || texture.Height > limit)
                    continue;

                matrix = local * matrix;
                var tint = layer.Color * sprite.Color;
                // Stacks are visited front first. Identical opaque copies need one mask and atlas slot.
                if (pile >= 0 && tint.A >= 1f && !_itemFrames.Add((pile, i, texture, matrix)))
                    continue;

                // Compose the actual visible layers once, including stocks, barrels and attachments.
                // Keep rotation out of the atlas so a turn cannot change the rasterized silhouette.
                if (silhouette && !unshaded)
                {
                    if (!merge && firstLayer == ShadowLayers.Count)
                    {
                        var axis = Vector2.TransformNormal(Vector2.UnitX, matrix);
                        if (axis.LengthSquared() < 0.000001f)
                            continue;

                        axis = Vector2.Normalize(axis);
                        toWorld = new Matrix3x2(axis.X, axis.Y, -axis.Y, axis.X, position.X, position.Y);
                        Matrix3x2.Invert(toWorld, out basis);
                        var drop = kind == Kind.Vehicle ? 3f : 1.45f;
                        toWorld.Translation += (rotation - xform.LocalRotation).RotateVec(new Vector2(0f, -drop / EyeManager.PixelsPerMeter));
                    }

                    var localFrame = matrix * basis;
                    var size = (Vector2) texture.Size / EyeManager.PixelsPerMeter;
                    var area = localFrame.TransformBox(Box2.CenteredAround(Vector2.Zero, size));
                    bounds = firstLayer == ShadowLayers.Count ? area : bounds.Union(area);
                    ShadowLayers.Add((texture, localFrame, pile >= 0 ? tint.A : layer.Color.A));
                    if (!mask)
                        continue;
                }

                if (!_bounds.TryGetValue((texture, mountFrame), out var pixels))
                {
                    if (_bounds.Count >= 4096)
                        _bounds.Clear();
                    var rows = _rowCoverage.AsSpan(0, texture.Height);
                    var frame = _clickMaps.GetOpaqueFrame(texture, layer.ActualRsi, layer.State, dir, layer.AnimationFrame, rows);
                    pixels = (frame.Bounds, SupportBounds(frame.Bounds, frame.Outline, rows, mountFrame), frame.Outline);
                    _bounds.Add((texture, mountFrame), pixels);
                }

                var pixelToWorld = Matrix3x2.CreateScale(1f / EyeManager.PixelsPerMeter) * matrix;
                if (mask && !referenceFrame)
                {
                    // A missing click map must not make a visible sprite transparent to the halo.
                    var frameBounds = pixels.Outline.Length == 0
                        ? Box2.CenteredAround(Vector2.Zero, (Vector2) texture.Size)
                        : pixels.Bounds;
                    _covers.Add((owner, i, pixelToWorld.TransformBox(frameBounds), texture, matrix, tint.A));

                    if (unshaded && emit && texture.Width >= 2 && texture.Height >= 2)
                    {
                        if (!checkedSource && eye.DrawFov &&
                            !_occluders.InRangeUnoccluded(eye.Position, new MapCoordinates(position, args.MapId), 0f, true))
                            emit = false;
                        else
                        {
                            if (pile >= 0 && !checkedSource)
                                _pileLights[pile] = pileLights + 1;
                            checkedSource = true;
                            var pad = ItemGlowOverlay.GlowPadding(texture);
                            var halo = pixelToWorld.TransformBox(new Box2(frameBounds.BottomLeft - pad, frameBounds.TopRight + pad));
                            _lights.Add((owner, i, Emitters.Count, halo));
                            Emitters.Add((texture, matrix, tint));
                        }
                    }
                }

                if (unshaded || !cast || silhouette || pixels.Outline.Length == 0)
                    continue;

                if (alpha == 0f)
                {
                    // Measure every layer in the first solid layer's frame. For an upright machine
                    // this includes the residual rotation after the engine snaps to a cardinal.
                    var axis = Vector2.TransformNormal(Vector2.UnitX, matrix);
                    if (axis.LengthSquared() < 0.000001f)
                        continue;

                    // A horizontal flip must not move the base to the top of the sprite.
                    if (matrix.GetDeterminant() < 0f)
                        axis = -axis;

                    axis = Vector2.Normalize(axis);
                    basis = new Matrix3x2(axis.X, -axis.Y, axis.Y, axis.X, 0f, 0f);
                    toWorld = new Matrix3x2(axis.X, axis.Y, -axis.Y, axis.X, 0f, 0f);
                }

                var projection = pixelToWorld * basis;
                var footprint = kind == Kind.Furniture && pixels.Support != pixels.Bounds
                    ? projection.TransformBox(pixels.Support)
                    : Project(pixels.Bounds, pixels.Outline, projection);
                bounds = alpha == 0f ? footprint : bounds.Union(footprint);
                alpha = MathF.Max(alpha, layer.Color.A);
            }

            if (merge && firstLayer < ShadowLayers.Count)
            {
                var previous = Silhouettes[^1];
                Silhouettes[^1] = (previous.Start, ShadowLayers.Count, previous.Bounds.Union(bounds), previous.ToWorld, previous.Alpha);
            }
            else if (firstLayer < ShadowLayers.Count)
            {
                var opacity = kind == Kind.Vehicle ? 0.46f : 0.49f;
                Silhouettes.Add((firstLayer, ShadowLayers.Count, bounds, toWorld, pile >= 0 ? opacity : opacity * sprite.Color.A));
                lastPile = pile;
                pileBasis = basis;
            }
            else if (alpha > 0f)
            {
                AddContact(bounds, kind, alpha * sprite.Color.A, toWorld);
            }
        }

        // Only overlapping foreground layers need a draw into the source atlas.
        // Each light has one contiguous run of masks, so it only needs one scissor.
        if (_lights.Count > 0)
        {
            _covers.Sort(static (a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
            _lights.Sort(static (a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
        }

        var first = 0;
        foreach (var light in _lights)
        {
            while (first < _covers.Count && _covers[first].Bounds.Right < light.Bounds.Left)
                first++;

            for (var i = first; i < _covers.Count; i++)
            {
                var cover = _covers[i];
                if (cover.Bounds.Left > light.Bounds.Right)
                    break;
                if (!light.Bounds.Intersects(cover.Bounds))
                    continue;

                // Later layers of this very sprite can cover its unshaded layer too.
                var above = light.Owner == cover.Owner
                    ? cover.Layer > light.Layer
                    : CompareFront(_objects[cover.Owner], _objects[light.Owner]) < 0;
                if (!above)
                    continue;

                Masks.Add((light.Emitter, cover.Texture, cover.Transform, cover.Alpha));
            }
        }

        _itemFrames.Clear();
        _lights.Clear();
        _covers.Clear();
        _objects.Clear();
        return true;
    }

    // SCM-end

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
