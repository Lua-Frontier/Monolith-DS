// SCM-start: ocean rendering adapted from Wolfgate #1207 (810f086f60), Happyowl93 and pepe.
using Content.Client._SCM.Liquids;
using Content.Client._Mono.Tiles;
using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Content.Client.Graphics;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.GroundCover;
using Content.Shared._WG.Liquids;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared.Utility;
// SCM-end
using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared.Maps;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Water;

/// <summary>
/// Draws the animated surface for <c>FloorWater</c> tiles.
/// </summary>
public sealed partial class WaterOverlay : GridOverlay
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    // SCM-start
    private readonly WGLiquidSystem _wgWater;
    private readonly TurfSystem _wgTiles;
    private readonly ShaderInstance _oceanShader;
    private static readonly ProtoId<ShaderPrototype> OceanShader = "SCMOceanWater";
    private float _wgDepth;
    private readonly Vector4[] _wgSamples = new Vector4[9];
    private Vector2i _wgCentre;
    private readonly Dictionary<Vector2i, (bool Known, WGLiquidColumn Water)> _wgNeighbours = new();
    private bool _ocean;
    // SCM-end
    private readonly SharedMapSystem _mapSystem;
    private readonly SharedTransformSystem _xformSystem;
    private readonly EntityLookupSystem _lookup;

    private readonly ShaderInstance _shader;
    private readonly Texture _white;
    private const int MaxTilesPerBatch = 4096;

    private readonly List<DrawVertexUV2DColor> _vertices = new();
    private readonly List<ushort> _indices = new();

    /// <summary>
    /// Runtime tile id for <see cref="WaterTile"/>. Assigned by the tile definition manager at init
    /// and stable for the session, so it is resolved once on first draw.
    /// </summary>
    private ushort? _waterTileId;

    private static readonly ProtoId<ContentTileDefinition> WaterTile = "FloorWater";

    private static readonly ProtoId<ShaderPrototype> WaterShader = "MonoWater";

    public WaterOverlay()
    {
        IoCManager.InjectDependencies(this);

        _mapSystem = _entManager.System<SharedMapSystem>();
        _xformSystem = _entManager.System<SharedTransformSystem>();
        _lookup = _entManager.System<EntityLookupSystem>();

        _shader = _proto.Index(WaterShader).InstanceUnique();
        _white = Texture.White;
        // SCM-start
        _wgWater = _entManager.System<WGLiquidSystem>();
        _wgTiles = _entManager.System<TurfSystem>();
        _oceanShader = _proto.Index(OceanShader).InstanceUnique();
        // SCM-end
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        _waterTileId ??= _proto.Index(WaterTile).TileId;

        var grid = Grid;

        if (!_entManager.EntityExists(grid.Owner))
            return;

        var handle = args.WorldHandle;
        var tileSize = grid.Comp.TileSize;

        // SCM-start: retain the original pass for FloorWater on ordinary maps and mixed grids.
        var drew = false;
        var drewOcean = false;
        _vertices.Clear();
        _indices.Clear();
        _wgNeighbours.Clear();
        _ocean = false;
        if (WGLiquidNetworkSystem.HasOcean(_entManager, grid.Owner))
        {
            foreach (var bounds in WgVisibleWater(grid, args.WorldBounds))
            foreach (var tile in _mapSystem.GetLocalTilesIntersecting(grid.Owner, grid.Comp, bounds))
            {
                var ocean = tile.Tile.TypeId != _waterTileId.Value;
                if (ocean && !PrepareOceanTile(tile))
                    continue;

                if (_ocean != ocean)
                {
                    Flush(handle, grid.Owner, ref drew);
                    _ocean = ocean;
                }
                drewOcean |= ocean;
                AddTile(grid, tile, _lookup.GetLocalBounds(tile, tileSize), tileSize);
                if (_vertices.Count >= MaxTilesPerBatch * 4)
                    Flush(handle, grid.Owner, ref drew);
            }
        }
        else
        {
            var enumerator = _mapSystem.GetTilesIntersecting(grid.Owner, grid.Comp, args.WorldBounds);
            while (enumerator.MoveNext(out var tile))
            {
                if (tile.Tile.TypeId != _waterTileId.Value)
                    continue;

                AddTile(grid, tile, _lookup.GetLocalBounds(tile, tileSize), tileSize);
                if (_vertices.Count >= MaxTilesPerBatch * 4)
                    Flush(handle, grid.Owner, ref drew);
            }
        }

        Flush(handle, grid.Owner, ref drew);
        if (!drew)
            return;

        handle.UseShader(null);
        if (drewOcean)
        {
            WgDrawFlora(args);
            WgDrawSeabedEntities(handle, args.WorldAABB, args.Viewport.Eye?.Rotation ?? Angle.Zero, args.Viewport);
        }
        handle.SetTransform(Matrix3x2.Identity);
        RequiresFlush = true;
    }

    private bool PrepareOceanTile(TileRef tile)
    {
        var column = _wgWater.At(tile.GridUid, tile.GridIndices, tile.Tile);
        if (column.Frozen)
            return false;

        _wgDepth = column.Depth;
        if (_wgDepth <= 0f)
        {
            var terrain = _wgTiles.GetContentTileDefinition(tile);
            _wgDepth = -terrain.WGBedDepth;
            if (_wgDepth == 0f && terrain.ID != "WGBeachSand")
                return false;
        }

        _wgCentre = tile.GridIndices;
        WgCollectFlora(tile);
        _wgSamples[4] = new Vector4(column.Tint.R, column.Tint.G, column.Tint.B, _wgDepth);
        return true;
    }
    // SCM-end

    private void AddTile(Entity<MapGridComponent> grid, TileRef tileRef, Box2 local, ushort tileSize)
    {
        var offset = (ushort) _vertices.Count;
        // SCM-start: the high bit selects natural surf instead of a raised rim.
        var mask = _ocean && _wgDepth < 0f ? 0f : SideMask(grid, tileRef.GridIndices);
        if (_ocean && (_wgDepth == 0f || _wgDepth > 0f && _wgTiles.GetContentTileDefinition(tileRef).WGSeabedTile != null))
            mask += 256f;
        // SCM-end

        _vertices.Add(Vertex(local.BottomLeft, tileSize, mask));
        _vertices.Add(Vertex(local.BottomRight, tileSize, mask));
        _vertices.Add(Vertex(local.TopRight, tileSize, mask));
        _vertices.Add(Vertex(local.TopLeft, tileSize, mask));

        _indices.Add(offset);
        _indices.Add((ushort) (offset + 1));
        _indices.Add((ushort) (offset + 2));
        _indices.Add(offset);
        _indices.Add((ushort) (offset + 2));
        _indices.Add((ushort) (offset + 3));
    }

    /// <summary>
    /// Which of the tile's neighbours are something other than water.
    /// </summary>
    private float SideMask(Entity<MapGridComponent> grid, Vector2i indices)
    {
        var mask = 0f;

        if (IsCoast(grid, indices + new Vector2i(-1, 0)))
            mask += 1f;

        if (IsCoast(grid, indices + new Vector2i(1, 0)))
            mask += 2f;

        if (IsCoast(grid, indices + new Vector2i(0, -1)))
            mask += 4f;

        if (IsCoast(grid, indices + new Vector2i(0, 1)))
            mask += 8f;

        if (IsCoast(grid, indices + new Vector2i(-1, -1)))
            mask += 16f;

        if (IsCoast(grid, indices + new Vector2i(1, -1)))
            mask += 32f;

        if (IsCoast(grid, indices + new Vector2i(-1, 1)))
            mask += 64f;

        if (IsCoast(grid, indices + new Vector2i(1, 1)))
            mask += 128f;

        return mask;
    }

    /// <summary>
    /// Whether the tile at these indices is known to be something other than water. Mostly here so we arent spamming the same TryGetTile check 200 times.
    /// </summary>
    private bool IsCoast(Entity<MapGridComponent> grid, Vector2i indices)
    {
        // SCM-start
        if (!_ocean)
            return _mapSystem.TryGetTile(grid.Comp, indices, out var ordinary) && ordinary.TypeId != _waterTileId!.Value;

        var offset = indices - _wgCentre;
        var index = 4 + offset.X + 3 * offset.Y;
        if (!_wgNeighbours.TryGetValue(indices, out var sample))
        {
            var found = _mapSystem.TryGetTile(grid.Comp, indices, out var tile);
            sample = (found, found ? _wgWater.At(grid.Owner, indices, tile) : default);
            _wgNeighbours[indices] = sample;
        }
        var (known, other) = sample;
        if (other.Frozen)
            other = default;
        // Zero depth reverses the mask so the wash reaches inland only on natural sand.
        if (_wgDepth == 0f)
        {
            if (!other.Infinite || other.Depth <= 0f)
                return false;

            _wgSamples[4] = new Vector4(other.Tint.R, other.Tint.G, other.Tint.B, 0f);
            return true;
        }

        _wgSamples[index] = other.Depth > 0f
            ? new Vector4(other.Tint.R, other.Tint.G, other.Tint.B, other.Depth)
            : _wgSamples[4];
        return known && other.Depth <= 0f;
    }

    private DrawVertexUV2DColor Vertex(Vector2 local, ushort tileSize, float mask)
    {
        if (!_ocean)
        {
            return new DrawVertexUV2DColor(local, Color.White)
            {
                UV = new Vector2(mask, 0f),
                UV2 = local / tileSize,
            };
        }

        var sample = _wgSamples[4];
        if (_wgDepth > 0f)
        {
            var x = local.X > _wgCentre.X * tileSize ? 1 : -1;
            var y = local.Y > _wgCentre.Y * tileSize ? 3 : -3;
            sample = (sample + _wgSamples[4 + x] + _wgSamples[4 + y] + _wgSamples[4 + x + y]) * 0.25f;
        }
        return new DrawVertexUV2DColor(local, new Color(sample.X, sample.Y, sample.Z))
        {
            UV = new Vector2(mask, sample.W),
            UV2 = local / tileSize,
        };
    }

    // SCM-end

    private void Flush(DrawingHandleWorld handle, EntityUid gridUid, ref bool drew)
    {
        if (_vertices.Count == 0)
            return;

        if (!drew)
        {
            handle.SetTransform(_xformSystem.GetWorldMatrix(gridUid));
            drew = true;
        }

        handle.UseShader(_ocean ? _oceanShader : _shader); // SCM
        handle.DrawPrimitives(
            DrawPrimitiveTopology.TriangleList,
            _white,
            CollectionsMarshal.AsSpan(_indices),
            CollectionsMarshal.AsSpan(_vertices)); // I have no idea how this isn't triggering a sandbox exception. I'm horrified.

        _vertices.Clear();
        _indices.Clear();
    }

    // SCM-start: combine Wolfgate's flora and seabed passes with this grid's water batch.
    private WGLiquidNetworkSystem? _wgSurfaces;
    private readonly List<Box2> _wgWetBounds = new();

    /// <summary>Clip wet chunks to the local viewport so dry stations skip the per-tile water pass.</summary>
    private List<Box2> WgVisibleWater(Entity<MapGridComponent> grid, Box2Rotated world)
    {
        _wgWetBounds.Clear();
        _oceanShader.SetParameter("WG_RAIN", _entManager.System<WGLiquidVisualsSystem>().Rain(grid.Owner));
        _wgSurfaces ??= _entManager.System<WGLiquidNetworkSystem>();
        var local = _xformSystem.GetInvWorldMatrix(grid.Owner).TransformBox(world);
        // Planet maps have no grid fixtures, so their collision bounds can be empty.
        var bounds = _entManager.HasComponent<MapComponent>(grid.Owner) ? local : local.Intersect(grid.Comp.LocalAABB);
        var min = bounds.BottomLeft;
        var max = bounds.TopRight;
        if (min.X >= max.X || min.Y >= max.Y)
            return _wgWetBounds;
        var first = WGSnowCover.ChunkOf(min.Floored());
        var last = WGSnowCover.ChunkOf(max.Floored());
        for (var x = first.X; x <= last.X; x++)
        for (var y = first.Y; y <= last.Y; y++)
        {
            var index = new Vector2i(x, y);
            var point = (Vector2) index * WGSnowCover.ChunkSize;
            if (point.X >= max.X || point.Y >= max.Y || !_wgSurfaces.HasSurface(grid, index))
                continue;
            _wgWetBounds.Add(new Box2(Vector2.Max(point, min), Vector2.Min(point + new Vector2(WGSnowCover.ChunkSize), max)));
        }
        return _wgWetBounds;
    }

    private static readonly ResPath Flora = new("/Textures/_WG/DecorImport/Objects/Decoration/Flora/flora_water_plants.rsi");
    private readonly List<(Box2 Bounds, Texture Sprite, Color Tint)> _wgFlora = new();
    private static readonly ResPath BedArt = new("/Textures/_SCM/Liquids/seabed.rsi");
    private readonly Dictionary<string, Texture> _bedSprites = new();

    /// <summary>Identical local coordinates select the same colony above and below the waterline.</summary>
    private void WgCollectFlora(TileRef tile)
    {
        if (_wgDepth == 0f)
            return;
        var def = _wgTiles.GetContentTileDefinition(tile);
        var bed = def.WGSeabedTile?.Id ?? def.ID;
        var at = tile.GridIndices;
        var state = WGSeabed.Select(bed, at, out var seed);
        if (state == null || _entManager.TryGetComponent<WGHarvestedBedComponent>(tile.GridUid, out var bedState) &&
            bedState.Picked.Contains(at))
            return;

        if (!_bedSprites.TryGetValue(state, out var sprite))
        {
            var path = state is "coral" or "seaweed1" or "longseaweed" ? Flora : BedArt;
            sprite = _entManager.System<SpriteSystem>().Frame0(new SpriteSpecifier.Rsi(path, state));
            _bedSprites.Add(state, sprite);
        }

        var jitter = new Vector2((seed >> 13) & 15, (seed >> 17) & 15) / 32f;
        var centre = (Vector2) at + new Vector2(0.27f) + jitter;
        var size = 0.65f + ((seed >> 21) & 7) * 0.06f;
        var opacity = _wgDepth < 0f ? 0.92f : Math.Clamp(0.72f - _wgDepth * 0.1f, 0.16f, 0.66f);
        var tint = new Color(0.76f + ((seed >> 24) & 7) * 0.034f, 0.94f, 1f, opacity);
        _wgFlora.Add((Box2.CenteredAround(centre, new Vector2(size)), sprite, tint));
    }

    /// <summary>Reuse the water pass's visible tiles and grid transform.</summary>
    private void WgDrawFlora(in OverlayDrawArgs args)
    {
        if (_wgFlora.Count == 0)
            return;

        var upright = -(args.Viewport.Eye?.Rotation ?? Angle.Zero) - _xformSystem.GetWorldRotation(Grid.Owner);
        foreach (var plant in _wgFlora)
        {
            var bounds = new Box2Rotated(plant.Bounds, upright, plant.Bounds.Center);
            args.WorldHandle.DrawTextureRect(plant.Sprite, bounds, plant.Tint);
        }
        _wgFlora.Clear();
    }

    [Dependency] private IResourceCache _wgResources = default!;
    private static readonly ProtoId<ShaderPrototype> DiverShader = "SCMOceanSubmerged";
    private List<Entity<MapGridComponent>> _wgHulls = new();
    private Texture? _wgHull;
    private Texture? _wgRoofing;
    private readonly HashSet<EntityUid> _wgBelow = new();
    private readonly List<(Entity<SpriteComponent> Sprite, Vector2 Position, Angle Rotation, Vector2 Anchor, Tile Tile,
        float Depth, float Falling)> _wgVisible = new();
    private readonly List<Vector2i> _wgFootprint = new();
    private readonly Dictionary<int, SpriteComponent.PostShaderEntry[]> _wgDiverShaders = new();

    /// <summary>Draw live sprites in the surface grid pass so decks and characters naturally cover them.</summary>
    private void WgDrawSeabedEntities(DrawingHandleWorld handle, Box2 bounds, Angle eye, IClydeViewport viewport)
    {
        if (!_entManager.HasComponent<MapComponent>(Grid.Owner) ||
            !_entManager.System<CESharedZLevelsSystem>().TryMapDown(Grid.Owner, out var bed) ||
            !_entManager.HasComponent<WGSwimBelowComponent>(bed.Owner) ||
            !_entManager.TryGetComponent<MapGridComponent>(bed.Owner, out var bottom))
            return;

        WgDrawHulls(handle, bounds, bed.Owner);
        var sprites = _entManager.System<SpriteSystem>();
        var visuals = _entManager.System<WGLiquidVisualsSystem>();
        var masks = _entManager.System<TileEntityShaderSystem>();
        _wgBelow.Clear();
        _wgVisible.Clear();
        _lookup.GetEntitiesIntersecting(bed.Owner, bounds.Enlarged(4f), _wgBelow, LookupFlags.Uncontained | LookupFlags.Approximate);
        foreach (var uid in _wgBelow)
        {
            if (!_entManager.TryGetComponent<SpriteComponent>(uid, out var sprite) || !sprite.AddToTree || !sprite.Visible ||
                !_entManager.TryGetComponent<TransformComponent>(uid, out var xf) || xf.ParentUid != bed.Owner ||
                sprites.HasPostShader(sprite, ContentPostShaderIds.Stealth))
                continue;

            var vehicle = _entManager.HasComponent<GridVehicleMoverComponent>(uid);
            if (!vehicle && !bounds.Contains(xf.LocalPosition))
                continue;

            var cell = xf.LocalPosition.Floored();
            var depth = VisibleDepth(cell);
            if (depth <= 0f && vehicle &&
                _entManager.System<GridVehicleMoverSystem>().TryGetVehicleFootprint(uid, Grid.Owner, _wgFootprint))
            {
                foreach (var other in _wgFootprint)
                {
                    if ((depth = VisibleDepth(other)) <= 0f)
                        continue;
                    cell = other;
                    break;
                }
            }
            if (depth <= 0f || !_mapSystem.TryGetTile(Grid.Comp, cell, out var tile))
                continue;

            var falling = visuals.Descending(uid);
            _wgVisible.Add(((uid, sprite), xf.LocalPosition, xf.LocalRotation, xf.LocalPosition, tile, depth, falling));
            if (!vehicle)
                continue;

            // Only project the visible bodywork and exposed riders. Never enumerate storage contents as cargo.
            var children = xf.ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                if (!_entManager.TryGetComponent<TransformComponent>(child, out var part) ||
                    !visuals.IsVehiclePart(uid, child, part) ||
                    !_entManager.TryGetComponent<SpriteComponent>(child, out var layer) || !layer.Visible || !layer.AddToTree ||
                    sprites.HasPostShader(layer, ContentPostShaderIds.Stealth))
                    continue;

                var at = xf.LocalPosition + xf.LocalRotation.RotateVec(part.LocalPosition);
                _wgVisible.Add(((child, layer), at, xf.LocalRotation + part.LocalRotation, xf.LocalPosition, tile, depth, falling));
            }
        }
        if (_wgVisible.Count == 0)
            return;

        _wgVisible.Sort(static (a, b) =>
        {
            var order = a.Sprite.Comp.DrawDepth.CompareTo(b.Sprite.Comp.DrawDepth);
            return order != 0 ? order : b.Position.Y.CompareTo(a.Position.Y);
        });
        foreach (var (sprite, at, rotation, anchor, tile, depth, falling) in _wgVisible)
        {
            var visibility = Math.Clamp(1f - depth * 0.075f, 0.38f, 0.92f);
            var clarity = visibility + (1f - visibility) * falling;
            var shift = (-eye).RotateVec(Vector2.UnitY) * (0.18f * falling * falling);
            var position = at + shift;
            var passes = WgDiverPass(tile, clarity);
            if (!masks.SetOceanMask(passes[0].Shader, sprite, viewport, Grid, position, rotation, anchor + shift, bottom))
                continue;

            if (_entManager.TryGetComponent<PointLightComponent>(sprite.Owner, out var light) && light.AddToTree)
            {
                // RenderSprite leaves its last layer transform on the drawing handle.
                handle.SetTransform(Matrix3x2.Identity);
                var radius = Math.Clamp(light.Radius * 0.18f, 0.18f, 1.15f);
                var glow = light.Color;
                for (var i = 1; i <= 6; i++)
                    handle.DrawCircle(position, radius * i / 6f, glow.WithAlpha(0.08f * clarity));
                passes[0].Shader.SetParameter("SUBMERGED_ALPHA", 0.66f + clarity * 0.32f);
            }

            handle.SetTransform(Matrix3x2.Identity);
            sprites.RenderSprite(sprite, handle, eye, rotation, position, passes);
        }
        _wgVisible.Clear();

        float VisibleDepth(Vector2i cell) =>
            _wgWater.SubmergedRoof(bottom, cell) ? 0f : _wgWater.SeabedViewDepth(Grid, cell);
    }

    /// <summary>One full-immersion pass per ocean tile type, independent of the diver's own view.</summary>
    private SpriteComponent.PostShaderEntry[] WgDiverPass(Tile tile, float clarity)
    {
        if (!_wgDiverShaders.TryGetValue(tile.TypeId, out var passes))
        {
            var shader = _proto.Index(DiverShader).InstanceUnique();
            shader.SetParameter("GROUND", 0f);
            shader.SetParameter("SUBMERGE_HEIGHT", 32f);
            shader.SetParameter("TINT", _wgTiles.GetContentTileDefinition(tile).WGWaterColor);
            shader.SetParameter("TINT_STRENGTH", 0.48f);
            shader.SetParameter("WAVE_AMPLITUDE", 0.017f);
            passes = new[] { new SpriteComponent.PostShaderEntry("WGSeabedDiver", shader) };
            _wgDiverShaders.Add(tile.TypeId, passes);
        }

        passes[0].Shader.SetParameter("SUBMERGED_ALPHA", clarity);
        return passes;
    }

    protected override void DisposeBehavior()
    {
        foreach (var passes in _wgDiverShaders.Values)
            passes[0].Shader.Dispose();
        _wgDiverShaders.Clear();
        _shader.Dispose();
        _oceanShader.Dispose();
        base.DisposeBehavior();
    }

    /// <summary>Draw seabed buildings and separate hulls through open water, clipped to the viewport.</summary>
    private void WgDrawHulls(DrawingHandleWorld handle, Box2 bounds, EntityUid bed)
    {
        _wgHulls.Clear();
        var map = _entManager.GetComponent<TransformComponent>(bed).MapID;
        _mapSystem.FindGridsIntersecting(map, bounds, ref _wgHulls, approx: true, includeMap: true);
        if (_wgHulls.Count == 0)
            return;

        foreach (var grid in _wgHulls)
        {
            var roof = grid.Owner == bed
                ? _wgRoofing ??= _wgResources.GetResource<TextureResource>("/Textures/Tiles/plating.png").Texture
                : _wgHull ??= _wgResources.GetResource<TextureResource>("/Textures/Tiles/hull.png").Texture;
            var matrix = _xformSystem.GetWorldMatrix(grid.Owner);
            var size = grid.Comp.TileSize;
            handle.SetTransform(matrix);
            var tiles = _mapSystem.GetTilesIntersecting(grid, grid.Comp, bounds, ignoreEmpty: true);
            while (tiles.MoveNext(out var tile))
            {
                if (!_wgWater.SubmergedRoof(tile.Tile))
                    continue;

                var at = tile.GridIndices;
                var box = new Box2(at * size, (at + Vector2i.One) * size);
                var cell = Vector2.Transform(box.Center, matrix).Floored();
                var depth = _wgWater.SeabedViewDepth(Grid, cell);
                if (depth <= 0f)
                    continue;

                var clarity = Math.Clamp(1f - 0.075f * depth, 0.38f, 0.92f);
                var shade = new Color(0.52f + 0.38f * clarity, 0.9f, 1f, clarity);
                handle.DrawTextureRect(roof, box, shade);

                // Keep a narrow shaded rim at the hull edge and around breaches.
                var rim = new Color(0.04f, 0.15f, 0.22f, clarity);
                const float edge = 0.12f;
                if (Open(at + Vector2i.Left))
                    handle.DrawRect(new Box2(box.Left, box.Bottom, box.Left + edge, box.Top), rim);
                if (Open(at + Vector2i.Right))
                    handle.DrawRect(new Box2(box.Right - edge, box.Bottom, box.Right, box.Top), rim);
                if (Open(at + Vector2i.Down))
                    handle.DrawRect(new Box2(box.Left, box.Bottom, box.Right, box.Bottom + edge), rim);
                if (Open(at + Vector2i.Up))
                    handle.DrawRect(new Box2(box.Left, box.Top - edge, box.Right, box.Top), rim);
            }

            bool Open(Vector2i at) => !_wgWater.SubmergedRoof(grid.Comp, at);
        }
        handle.SetTransform(Matrix3x2.Identity);
    }
    // SCM-end
}
