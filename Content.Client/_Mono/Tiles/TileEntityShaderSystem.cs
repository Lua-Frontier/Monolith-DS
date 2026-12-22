using System.Numerics;
using Content.Client.Graphics; // LuaM
using Content.Shared._WG.Liquids; // LuaM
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

    // LuaM-start: support ocean and flooded decks (Wolfgate #1207).
    [Dependency] private WGLiquidSystem _liquids = default!;
    private const string OceanShader = "LuaMOceanSubmerged";
    private const string TileShaderId = "TileEntityShader";
    // LuaM-end

    private readonly Dictionary<EntityUid, (string Id, ShaderInstance Instance)> _instances = new();

    /// <summary>
    /// Shader ids already reported as missing. If this ever has a single entry, laugh at the coder who faulted that hard on their shader.
    /// Seriously, it's a single prototype ID.
    /// </summary>
    private readonly HashSet<string> _missing = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<TileShaderTargetComponent, BeforePostShaderRenderEvent>(OnBeforeRender);
        SubscribeLocalEvent<TileShaderTargetComponent, ComponentShutdown>(OnWaterExit); // LuaM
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

        var local = Vector2.Transform(_xform.GetWorldPosition(xform), _xform.GetInvWorldMatrix(gridUid));
        var tile = new Vector2i(
            (int) MathF.Floor(local.X / tileSize),
            (int) MathF.Floor(local.Y / tileSize));

        if (!_map.TryGetTile(grid, tile, out var ownTile))
            return;

        var shaderId = owned.Id; // LuaM: a flooded tile overrides its dry shader.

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
        // LuaM-start: the Y projection alone vanishes after a quarter turn.
        var pixelsPerUnit = Vector2.Distance(
            args.Viewport.WorldToLocal(world + Vector2.UnitY), args.Viewport.WorldToLocal(world));
        // LuaM-end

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
    private bool Matching(EntityUid gridUid, MapGridComponent grid, Vector2i indices, string? shaderId) // LuaM
    {
        if (!_map.TryGetTile(grid, indices, out var tile))
            return false;

        // LuaM-start
        if (shaderId == OceanShader)
            return _liquids.At(gridUid, indices, tile) is { Depth: > 0f, Frozen: false };
        return _turf.GetContentTileDefinition(tile).EntityShader == shaderId;
        // LuaM-end
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        // This really shouldn't be an EQE but what can you do; there's a whole host of potential edge cases if it's eventbased.
        var query = EntityQueryEnumerator<TileShaderTargetComponent, SpriteComponent, TransformComponent>();

        while (query.MoveNext(out var uid, out _, out var sprite, out var xform))
        {
            var wanted = GetTileShader(uid, xform); // LuaM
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

            // LuaM-start: permit the ocean pass under outlines and stealth.
            if (_sprite.HasPostShader(sprite, TileShaderId) ||
                wanted != OceanShader && _sprite.GetPostShaders(sprite).Count != 0)
                continue;
            // LuaM-end

            var instance = owned.Instance ?? _proto.Index<ShaderPrototype>(wanted).InstanceUnique();
            _instances[uid] = (wanted, instance);

            // LuaM-start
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
    // LuaM-end

    private void Release(EntityUid uid, SpriteComponent sprite, ShaderInstance instance)
    {
        // LuaM: release only the entry installed by this system.
        if (_sprite.TryGetPostShader(sprite, TileShaderId, out var entry) && entry.Shader == instance)
            _sprite.RemovePostShader(sprite, TileShaderId);

        _instances.Remove(uid);
        instance.Dispose();
    }

    private string? GetTileShader(EntityUid uid, TransformComponent xform) // LuaM
    {
        // LuaM-start: sample the actual deck, including under overlapping hulls.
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
        // LuaM-end
    }

}
