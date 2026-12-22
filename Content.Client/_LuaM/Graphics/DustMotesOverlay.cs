using System.Numerics;
using Content.Client.Light;
using Robust.Client.ComponentTrees;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// -- Пылинки в ярком свете ламп; на дальнем зуме они меньше пикселя и не рисуются
public sealed partial class DustMotesOverlay : Overlay
{
    private const float TimePeriod = 600f;
    private const float MinPixelsPerMeter = 14f;
    private static readonly ProtoId<ShaderPrototype> Shader = "LuaMDustMotes";

    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ILightManager _light = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly ShaderInstance _shader;
    private readonly SharedMapSystem _maps;
    private readonly SharedTransformSystem _transforms;
    private readonly LightTreeSystem _lightTree;
    private readonly HashSet<Entity<SharedPointLightComponent, TransformComponent>> _lights = new();
    private readonly List<(Vector2 Position, float Radius)> _sources = new();
    private readonly Dictionary<Vector2i, Vector4> _tiles = new();
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[6 * 256];
    private List<Entity<MapGridComponent>> _grids = new();
    private ScreenWorldMapping _mapping;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public DustMotesOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypes.Index(Shader).InstanceUnique();
        _maps = _entities.System<SharedMapSystem>();
        _lightTree = _entities.System<LightTreeSystem>();
        _transforms = _entities.System<SharedTransformSystem>();
        ZIndex = 999;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { DrawLight: true } eye || eye != _eye.CurrentEye ||
            !_light.Enabled || !_light.DrawLighting)
            return false;

        if (!_entities.TryGetComponent(args.MapUid, out MapComponent? map) || !map.LightingEnabled)
            return false;

        _mapping = ScreenWorldMapping.From(args.Viewport);
        return _mapping.PixelsPerMeter >= MinPixelsPerMeter;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (!_overlays.TryGetOverlay<BeforeLightTargetOverlay>(out var before))
            return;

        _sources.Clear();
        _lightTree.QueryAabb(_lights, args.MapId, args.WorldAABB);
        foreach (var (_, light, transform) in _lights)
        {
            if (!light.Enabled || light.ContainerOccluded || light.Energy <= 0f || light.Radius <= 1f)
                continue;

            var (position, rotation) = _transforms.GetWorldPositionRotation(transform);
            // Long headlight beams should only pick up nearby dust.
            _sources.Add((position + rotation.RotateVec(light.Offset), MathF.Min(3f, light.Radius * 0.65f)));
        }
        _lights.Clear();
        if (_sources.Count == 0)
            return;

        // Sample the same central crop as AfterLightTargetOverlay, before point lights were added.
        var lighting = args.Viewport.LightRenderTarget;
        var background = before.GetCachedForViewport(args.Viewport).EnlargedLightTarget;
        _shader.SetParameter("lightTexture", lighting.Texture);
        _shader.SetParameter("backgroundTexture", background.Texture);
        _shader.SetParameter("backgroundScale", (Vector2) lighting.Size / (Vector2) background.Size);
        _shader.SetParameter("pixelsPerMeter", _mapping.PixelsPerMeter);
        var seconds = _timing.RealTime.TotalSeconds;
        _shader.SetParameter("time", (float) (seconds % TimePeriod));
        _shader.SetParameter("epoch", (float) Math.Floor(seconds / TimePeriod));

        var world = args.WorldHandle;
        world.UseShader(_shader);
        _grids.Clear();
        _maps.FindGridsIntersecting(args.MapId, args.WorldAABB, ref _grids);
        foreach (var grid in _grids)
        {
            var (_, _, matrix, inverse) = _transforms.GetWorldPositionRotationMatrixWithInv(grid.Owner);
            var view = inverse.TransformBox(args.WorldBounds);
            var tileSize = grid.Comp.TileSize;
            _tiles.Clear();
            foreach (var (position, radius) in _sources)
                CoverTiles(Vector2.Transform(position, inverse), radius, tileSize, view);

            world.SetTransform(matrix);
            var count = 0;
            foreach (var (index, weights) in _tiles)
            {
                if (!_maps.TryGetTileRef(grid.Owner, grid.Comp, index, out var tile) || tile.Tile.IsEmpty)
                    continue;

                var p = (Vector2) index * tileSize;
                var a = Vertex(p, weights.X);
                var b = Vertex(p + new Vector2(tileSize, 0), weights.Y);
                var c = Vertex(p + new Vector2(tileSize), weights.Z);
                var d = Vertex(p + new Vector2(0, tileSize), weights.W);
                _vertices[count++] = a;
                _vertices[count++] = b;
                _vertices[count++] = c;
                _vertices[count++] = a;
                _vertices[count++] = c;
                _vertices[count++] = d;
                if (count == _vertices.Length)
                {
                    world.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, _vertices.AsSpan());
                    count = 0;
                }
            }

            if (count > 0)
                world.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, _vertices.AsSpan(0, count));
        }

        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    // Merge the four corner weights before drawing. Overlapping lamps never draw a tile twice.
    private void CoverTiles(Vector2 center, float radius, float tileSize, Box2 view)
    {
        var left = (int) MathF.Floor(MathF.Max(view.Left, center.X - radius) / tileSize);
        var bottom = (int) MathF.Floor(MathF.Max(view.Bottom, center.Y - radius) / tileSize);
        var right = (int) MathF.Floor(MathF.Min(view.Right, center.X + radius) / tileSize);
        var top = (int) MathF.Floor(MathF.Min(view.Top, center.Y + radius) / tileSize);
        for (var y = bottom; y <= top; y++)
        for (var x = left; x <= right; x++)
        {
            var dx = x * tileSize - center.X;
            var dy = y * tileSize - center.Y;
            var u = new Vector4(dx, dx + tileSize, dx + tileSize, dx);
            var v = new Vector4(dy, dy, dy + tileSize, dy + tileSize);
            var weights = Vector4.One - (u * u + v * v) / (radius * radius);
            var index = new Vector2i(x, y);
            if (Vector4.Max(weights, Vector4.Zero) == Vector4.Zero)
                continue;

            _tiles.TryGetValue(index, out var previous);
            _tiles[index] = Vector4.Max(previous, weights);
        }
    }

    // Grid-space UVs keep particles fixed relative to a moving ship.
    private static DrawVertexUV2DColor Vertex(Vector2 position, float weight)
        => new(position, position, Color.White.WithAlpha(weight));

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        base.DisposeBehavior();
    }
}
