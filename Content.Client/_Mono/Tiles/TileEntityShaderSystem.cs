using System.Numerics;
using Content.Client.Graphics; // SCM
using Content.Client._SCM.Liquids; // SCM
using Content.Shared._WG.Liquids; // SCM
using Content.Shared.Maps;
using Content.Shared._Mono.Tiles;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Tiles;

/// <summary>
/// Applies <see cref="ContentTileDefinition.EntityShader"/> to entities standing on a tile that declares one.
/// </summary>
public sealed partial class TileEntityShaderSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private TurfSystem _turf = default!;

    // SCM-start: support ocean and flooded decks (Wolfgate #1207).
    [Dependency] private WGLiquidSystem _liquids = default!;
    [Dependency] private WGLiquidVisualsSystem _visuals = default!;
    private const int MaskSize = 12;
    private readonly int[] _wetRows = new int[MaskSize];
    private const string OceanShader = "SCMOceanSubmerged";
    private const string TileShaderId = "TileEntityShader";
    // SCM-end

    private readonly Dictionary<EntityUid, (string Id, ShaderInstance Instance)> _instances = new();

    /// <summary>
    /// Shader ids already reported as missing. If this ever has a single entry, laugh at the coder who faulted that hard on their shader.
    /// Seriously, it's a single prototype ID.
    /// </summary>
    private readonly HashSet<string> _missing = new();

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(WGLiquidVisualsSystem)); // SCM: resolve contact once before assigning child shaders.

        SubscribeLocalEvent<TileShaderTargetComponent, BeforePostShaderRenderEvent>(OnBeforeRender);
        SubscribeLocalEvent<TileShaderTargetComponent, ComponentShutdown>(OnWaterExit); // SCM
    }

    private void OnBeforeRender(Entity<TileShaderTargetComponent> ent, ref BeforePostShaderRenderEvent args)
    {
        if (!_instances.TryGetValue(ent.Owner, out var owned) || args.Id != TileShaderId || args.Shader != owned.Instance)
            return;

        var shader = owned.Instance;

        var xform = Transform(ent.Owner);

        if (xform.GridUid is not { } gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        var tileSize = grid.TileSize;

        // SCM-start
        if (owned.Id == OceanShader)
        {
            var source = WaterlineOwner(ent, xform);
            var layer = _visuals.VehicleLayer(source, ent.Owner);
            shader.SetParameter("WG_VEHICLE", layer);
            if (layer > 0f)
            {
                shader.SetParameter("WG_RAIN", _visuals.Rain(gridUid));
                shader.SetParameter("WG_FOAM", source == ent.Owner ? _visuals.HullFoam(source) : 0f);
            }
            var anchor = _xform.GetWorldPosition(source);
            var (position, rotation) = _xform.GetWorldPositionRotation(xform);
            SetOceanMask(shader, (ent.Owner, args.Sprite), args.Viewport, (gridUid, grid), position, rotation, anchor,
                vehicle: layer > 0f);
            var cell = (Vector2.Transform(anchor, _xform.GetInvWorldMatrix(gridUid)) / tileSize).Floored();
            _map.TryGetTile(grid, cell, out var surface);
            var parameters = new TileShaderParametersEvent(shader, _turf.GetContentTileDefinition(surface));
            RaiseLocalEvent(source, ref parameters);
            return;
        }
        // SCM-end

        var local = Vector2.Transform(_xform.GetWorldPosition(xform), _xform.GetInvWorldMatrix(gridUid));
        var tile = new Vector2i(
            (int) MathF.Floor(local.X / tileSize),
            (int) MathF.Floor(local.Y / tileSize));

        if (!_map.TryGetTile(grid, tile, out var ownTile))
            return;

        var shaderId = owned.Id; // SCM: a flooded tile overrides its dry shader.

        // Everything below is in tiles measured from the entity itself, expressed in the viewport's
        // frame. Nothing here refers to the post-shader render target: it is shared and grown to fit
        // the largest post-shaded sprite in the frame, placed on an integer pixel, and sized from
        // sprite bounds that change whenever a layer is added. Anchoring to it moves the waterline
        // when a neighbour gets outlined, when the sprite gains a typing indicator, and by a pixel or
        // so every step you take.
        var bounds = _sprite.GetLocalBounds((ent.Owner, args.Sprite));
        var center = bounds.Center;
        var world = _xform.GetWorldPosition(xform);

        // Pixels per world unit, measured off the viewport rather than assumed, so zoom is accounted
        // for. Only a scale: the frame of reference is the sprite itself, via UV.
        // SCM-start: the Y projection alone vanishes after a quarter turn.
        var pixelsPerUnit = Vector2.Distance(
            args.Viewport.WorldToLocal(world + Vector2.UnitY), args.Viewport.WorldToLocal(world));
        // SCM-end

        if (pixelsPerUnit <= 0f)
            return;

        // The tile region. Mostly for shader effects.
        var left = (Matching(gridUid, grid, tile + new Vector2i(-1, 0), shaderId) ? tile.X - 1 : tile.X) * tileSize;
        var right = (Matching(gridUid, grid, tile + new Vector2i(1, 0), shaderId) ? tile.X + 2 : tile.X + 1) * tileSize;
        var bottom = (Matching(gridUid, grid, tile + new Vector2i(0, -1), shaderId) ? tile.Y - 1 : tile.Y) * tileSize;
        var top = (Matching(gridUid, grid, tile + new Vector2i(0, 1), shaderId) ? tile.Y + 2 : tile.Y + 1) * tileSize;

        var rect = new Vector4(
            (left - local.X - center.X) / tileSize,
            (bottom - local.Y - center.Y) / tileSize,
            (right - local.X - center.X) / tileSize,
            (top - local.Y - center.Y) / tileSize);

        shader.SetParameter("TILE_RECT", rect);
        shader.SetParameter("PIXELS_PER_TILE", pixelsPerUnit * tileSize);
        shader.SetParameter("GROUND", (bounds.Bottom - center.Y) / tileSize);

        // Also allow any other system to listen to this event and tweak the incoming shader as needed.
        var ev = new TileShaderParametersEvent(shader, _turf.GetContentTileDefinition(ownTile));
        RaiseLocalEvent(ent.Owner, ref ev);
    }


    /// <summary>
    /// Whether the neighbouring tile carries the same shader.
    /// </summary>
    private bool Matching(EntityUid gridUid, MapGridComponent grid, Vector2i indices, string? shaderId) // SCM
    {
        if (!_map.TryGetTile(grid, indices, out var tile))
            return false;

        return _turf.GetContentTileDefinition(tile).EntityShader == shaderId;
    }

    // SCM-start
    private EntityUid WaterlineOwner(EntityUid uid, TransformComponent xf) =>
        xf.ParentUid != xf.GridUid && _visuals.IsVehiclePart(xf.ParentUid, uid, xf) ? xf.ParentUid : uid;

    /// <summary>Two bits per cell. Each 12-cell row fits in the exact integer range of a highp float.</summary>
    internal bool SetOceanMask(ShaderInstance shader, Entity<SpriteComponent> sprite, IClydeViewport viewport,
        Entity<MapGridComponent> grid, Vector2 position, Angle rotation, Vector2 anchor, MapGridComponent? seabed = null,
        bool vehicle = false)
    {
        var view = viewport.GetWorldToLocalMatrix();
        var eye = viewport.Eye?.Rotation ?? Angle.Zero;
        var screen = view.TransformBox(_sprite.CalculateBounds(sprite, position, rotation, eye));
        var gridToScreen = _xform.GetWorldMatrix(grid.Owner) * view;
        if (!Matrix3x2.Invert(gridToScreen, out var inverse))
            return false;

        var size = grid.Comp.TileSize;
        var pixels = Vector2.TransformNormal(Vector2.UnitY, gridToScreen).Length() * size;
        if (!float.IsFinite(pixels) || pixels <= 0f)
            return false;

        // Clyde centres the pooled render target on the integer pixel at the centre of the rotated bounds.
        var centre = (Vector2) (Vector2i) screen.Center;
        var local = Vector2.Transform(centre, inverse) / size;
        var first = local.Floored() - new Vector2i(MaskSize / 2, MaskSize / 2);
        // Vehicle surf reads neighbouring depths even when those cells lie just outside the artwork.
        var limits = inverse.TransformBox(screen.Enlarged(vehicle ? pixels * 0.6f + 1f : 1f));
        var min = (limits.BottomLeft / size).Floored() - first;
        var max = (limits.TopRight / size).Floored() - first;
        Array.Clear(_wetRows);
        var any = false;
        for (var y = Math.Max(0, min.Y); y <= Math.Min(MaskSize - 1, max.Y); y++)
        for (var x = Math.Max(0, min.X); x <= Math.Min(MaskSize - 1, max.X); x++)
        {
            var cell = first + new Vector2i(x, y);
            var depth = seabed == null
                ? _liquids.WaterAt(grid.Owner, cell).Depth
                : _liquids.SubmergedRoof(seabed, cell) ? 0f : _liquids.SeabedViewDepth(grid, cell);
            if (depth <= 0f)
                continue;

            var band = depth < 0.35f ? 1 : depth < WGSwimming.MinimumDepth ? 2 : 3;
            _wetRows[y] |= band << (x * 2);
            any = true;
        }

        var shift = (centre - Vector2.Transform(anchor, view)) / pixels;
        var origin = local - (Vector2) first;
        var axes = new Vector4(inverse.M11, inverse.M12, -inverse.M21, -inverse.M22) * (pixels / size);
        shader.SetParameter("PIXELS_PER_TILE", pixels);
        shader.SetParameter("WG_ORIGIN", new Vector4(origin, shift.X, -shift.Y));
        if (vehicle)
            shader.SetParameter("WG_MASK_BASE", (Vector2) first);
        shader.SetParameter("WG_AXES", axes);
        shader.SetParameter("WG_SEABED", seabed == null ? 0f : 1f);
        shader.SetParameter("WG_ROWS_A", Rows(0));
        shader.SetParameter("WG_ROWS_B", Rows(4));
        shader.SetParameter("WG_ROWS_C", Rows(8));
        return any;

        Vector4 Rows(int i) => new(_wetRows[i], _wetRows[i + 1], _wetRows[i + 2], _wetRows[i + 3]);
    }
    // SCM-end

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        // This really shouldn't be an EQE but what can you do; there's a whole host of potential edge cases if it's eventbased.
        var query = EntityQueryEnumerator<TileShaderTargetComponent, SpriteComponent, TransformComponent>();

        while (query.MoveNext(out var uid, out _, out var sprite, out var xform))
        {
            var wanted = GetTileShader(uid, xform); // SCM
            var owned = _instances.TryGetValue(uid, out var existing) ? existing : default;

            if (owned.Instance != null && wanted != owned.Id)
            {
                Release(uid, sprite, owned.Instance);
                owned = default;
            }

            if (wanted == null)
                continue;

            if (!_proto.HasIndex<ShaderPrototype>(wanted))
            {
                if (_missing.Add(wanted))
                    Log.Error($"Tile shader '{wanted}' does not exist."); // Fix your fucking prototype

                continue;
            }

            // SCM-start: permit the ocean pass under outlines and stealth.
            if (_sprite.HasPostShader(sprite, TileShaderId) ||
                wanted != OceanShader && _sprite.GetPostShaders(sprite).Count != 0)
                continue;
            // SCM-end

            var instance = owned.Instance ?? _proto.Index<ShaderPrototype>(wanted).InstanceUnique();
            _instances[uid] = (wanted, instance);

            // SCM-start
            _sprite.SetPostShader(sprite, new SpriteComponent.PostShaderArgs(TileShaderId, instance)
            {
                RaiseShaderEvent = true,
                Before = [ContentPostShaderIds.Stealth, .. ContentPostShaderIds.BeforeOutlines],
            });
        }
    }

    private void OnWaterExit(Entity<TileShaderTargetComponent> ent, ref ComponentShutdown args)
    {
        if (!_instances.TryGetValue(ent.Owner, out var owned))
            return;

        if (TryComp<SpriteComponent>(ent, out var sprite))
            Release(ent.Owner, sprite, owned.Instance);
        else
        {
            _instances.Remove(ent.Owner);
            owned.Instance.Dispose();
        }
    }
    // SCM-end

    private void Release(EntityUid uid, SpriteComponent sprite, ShaderInstance instance)
    {
        // SCM: release only the entry installed by this system.
        if (_sprite.TryGetPostShader(sprite, TileShaderId, out var entry) && entry.Shader == instance)
            _sprite.RemovePostShader(sprite, TileShaderId);

        _instances.Remove(uid);
        instance.Dispose();
    }

    private string? GetTileShader(EntityUid uid, TransformComponent xform) // SCM
    {
        // SCM-start: sample the actual deck, including under overlapping hulls.
        var source = WaterlineOwner(uid, xform);
        if (_visuals.TryVehicleWater(source, out _))
            return OceanShader;
        if (source != uid)
            return null;

        if (xform.GridUid is not { } grid || !TryComp<MapGridComponent>(grid, out var gridComp) ||
            !_map.TryGetTileRef(grid, gridComp, xform.Coordinates, out var tile))
            return null;

        var def = _turf.GetContentTileDefinition(tile);
        if (def.WGLiquidDepth > 0f || HasComp<WGLiquidSurfaceComponent>(tile.GridUid))
        {
            if (_liquids.Contact(uid).Depth > 0f)
                return OceanShader;
            if (def.EntityShader == OceanShader)
                return null;
        }
        return def.EntityShader;
        // SCM-end
    }

}
