using System.Numerics;
using Content.Shared.CCVar;
using Content.Shared.Maps;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using Robust.Shared.Map.Components;

namespace Content.Client.Light;

/// <summary>
/// Applies ambient-occlusion to the viewport.
/// </summary>
public sealed partial class AmbientOcclusionOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> UnshadedShader = "unshaded";
    private static readonly ProtoId<ShaderPrototype> StencilMaskShader = "StencilMask";
    private static readonly ProtoId<ShaderPrototype> StencilEqualDrawShader = "StencilEqualDraw";
    private static readonly ProtoId<ShaderPrototype> StencilClearShader = "StencilClear";

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IConfigurationManager _cfgManager = default!;
    [Dependency] private IEntityManager _entManager = default!;
    private SharedMapSystem _mapManager => _entManager.System<SharedMapSystem>();
    [Dependency] private IPrototypeManager _proto = default!;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;

    // SCM-start
    private readonly List<Entity<OccluderComponent, TransformComponent>> _occluders = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private Vector2[] _polygonVertices = Array.Empty<Vector2>();
    [Dependency] private Robust.Shared.Profiling.ProfManager _prof = default!;
    // SCM-end

    private IRenderTexture? _aoTarget;

    // Couldn't figure out a way to avoid this so if you can then please do.
    private IRenderTexture? _aoStencilTarget;

    public AmbientOcclusionOverlay()
    {
        IoCManager.InjectDependencies(this);
        ZIndex = AfterLightTargetOverlay.ContentZIndex + 1;
    }

    // SCM-start
    protected override void Draw(in OverlayDrawArgs args)
    {
        _occluders.Clear();
        _grids.Clear();
        _entManager.System<OccluderSystem>().QueryAabb(_occluders, args.MapId, args.WorldBounds);
        if (_occluders.Count != 0)
            DrawOcclusion(args);

        // The stencil must be cleared even when the occlusion mask would be empty.
        var worldHandle = args.WorldHandle;
        worldHandle.UseShader(_proto.Index<ShaderPrototype>(StencilClearShader).Instance());
        worldHandle.DrawRect(args.WorldBounds, Color.White);
        worldHandle.SetTransform(Matrix3x2.Identity);
        worldHandle.UseShader(null);
    }
    // SCM-end

    private void DrawOcclusion(in OverlayDrawArgs args) // SCM
    {
        /*
         * tl;dr
         * - we draw a black square on each "ambient occlusion" entity.
         * - we blur this.
         * - We apply it to the viewport.
         *
         * We do this while ignoring lighting because it will wash out the actual effect.
         * In 3D ambient occlusion is more complicated due top having to calculate normals but in 2D
         * we don't have a concept of depth / corners necessarily.
         */

        var viewport = args.Viewport;
        var mapId = args.MapId;
        var worldBounds = args.WorldBounds;
        var worldHandle = args.WorldHandle;
        var color = Color.FromHex(_cfgManager.GetCVar(CCVars.AmbientOcclusionColor));
        var distance = _cfgManager.GetCVar(CCVars.AmbientOcclusionDistance);
        //var color = Color.Red;
        var target = viewport.RenderTarget;
        var lightScale = target.Size / (Vector2) viewport.Size;
        var scale = viewport.RenderScale / (Vector2.One / lightScale);
        var maps = _entManager.System<SharedMapSystem>();
        var xformSystem = _entManager.System<SharedTransformSystem>();
        var turfSystem = _entManager.System<TurfSystem>();
        var invMatrix = args.Viewport.GetWorldToLocalMatrix();

        if (_aoTarget?.Texture.Size != target.Size)
        {
            _aoTarget?.Dispose();
            _aoTarget = _clyde.CreateRenderTarget(target.Size, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb), name: "ambient-occlusion-target");
        }

        if (_aoStencilTarget?.Texture.Size != target.Size)
        {
            _aoStencilTarget?.Dispose();
            _aoStencilTarget = _clyde.CreateRenderTarget(target.Size, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb), name: "ambient-occlusion-stencil-target");
        }

        // Draw the texture data to the texture.
        args.WorldHandle.RenderInRenderTarget(_aoTarget,
            () =>
            {
                worldHandle.UseShader(_proto.Index<ShaderPrototype>(UnshadedShader).Instance());
                var invMatrix = _aoTarget.GetWorldToLocalMatrix(viewport.Eye!, scale);

                foreach (var (_, occluder, transform) in _occluders) // SCM
                {
                    // SCM-start
                    DebugTools.Assert(occluder.Enabled);
                    var matrix = xformSystem.GetWorldMatrix(transform);
                    // SCM-end
                    var localMatrix = Matrix3x2.Multiply(matrix, invMatrix);

                    worldHandle.SetTransform(localMatrix);
                    // 4 pixels
                    // SCM start: non-square occluders (diagonal walls) don't shade their empty part
                    var polygon = occluder.Polygon; // SCM
                    if (polygon.Length == 4)
                    {
                        worldHandle.DrawRect(Box2.UnitCentered.Enlarged(distance / EyeManager.PixelsPerMeter), Color.White);
                        continue;
                    }

                    var center = Vector2.Zero;
                    foreach (var vertex in polygon)
                    {
                        center += vertex;
                    }
                    center /= polygon.Length;

                    // SCM-start
                    if (_polygonVertices.Length < polygon.Length)
                        _polygonVertices = new Vector2[polygon.Length];
                    var vertices = _polygonVertices.AsSpan(0, polygon.Length);
                    // SCM-end
                    for (var i = 0; i < polygon.Length; i++)
                    {
                        vertices[i] = polygon[i] + Vector2.Normalize(polygon[i] - center) * MathF.Sqrt(2f) * distance / EyeManager.PixelsPerMeter;
                    }

                    worldHandle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, vertices, Color.White);
                    // SCM end
                }
            }, Color.Transparent);

        // SCM-start
        // The floor mask is cleared below. Reuse its target to avoid sampling the active colour attachment.
        using (_prof.Group("AO blur submission"))
            _clyde.BlurRenderTarget(viewport, _aoTarget, _aoStencilTarget, viewport.Eye!, 14f);
        // SCM-end

        // Need to do stencilling after blur as it will nuke it.
        // Draw stencil for the grid so we don't draw in space.
        args.WorldHandle.RenderInRenderTarget(_aoStencilTarget,
            () =>
            {
                // Don't want lighting affecting it.
                worldHandle.UseShader(_proto.Index<ShaderPrototype>(UnshadedShader).Instance());

                // SCM-start: TilesEnumerator advances Y first and skips empty tiles.
                using var mask = _prof.Group("AO floor mask");
                _mapManager.FindGridsIntersecting(mapId, worldBounds, ref _grids);
                foreach (var grid in _grids)
                {
                    var transform = xformSystem.GetWorldMatrix(grid.Owner);
                    var worldToTextureMatrix = Matrix3x2.Multiply(transform, invMatrix);
                    var tiles = maps.GetTilesIntersecting(grid.Owner, grid, worldBounds);
                    worldHandle.SetTransform(worldToTextureMatrix);
                    var tileSize = grid.Comp.TileSize;
                    Vector2i? first = null;
                    var last = Vector2i.Zero;
                    while (tiles.MoveNext(out var tileRef))
                    {
                        if (turfSystem.IsSpace(tileRef))
                            continue;

                        var cell = tileRef.GridIndices;
                        if (first is { } start && (cell.X != last.X || cell.Y != last.Y + 1))
                        {
                            worldHandle.DrawRect(new Box2(start * tileSize, (last + 1) * tileSize), Color.White);
                            first = null;
                        }

                        first ??= cell;
                        last = cell;
                    }

                    if (first is { } tail)
                        worldHandle.DrawRect(new Box2(tail * tileSize, (last + 1) * tileSize), Color.White);
                }
                // SCM-end
            }, Color.Transparent);

        // Draw the stencil texture to depth buffer.
        worldHandle.UseShader(_proto.Index<ShaderPrototype>(StencilMaskShader).Instance());
        worldHandle.DrawTextureRect(_aoStencilTarget!.Texture, worldBounds);

        // Draw the Blurred AO texture finally.
        worldHandle.UseShader(_proto.Index<ShaderPrototype>(StencilEqualDrawShader).Instance());
        worldHandle.DrawTextureRect(_aoTarget!.Texture, worldBounds, color);
    }

    // SCM-start
    protected override void DisposeBehavior()
    {
        _aoTarget?.Dispose();
        _aoStencilTarget?.Dispose();
        base.DisposeBehavior();
    }
    // SCM-end
}
