using System.Numerics;
using Content.Client.Light;
using Content.Shared.Maps; // SCM
using Robust.Client.ComponentTrees;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Graphics;

// -- Пылинки в ярком свете ламп; на дальнем зуме они меньше пикселя и не рисуются
public sealed partial class DustMotesOverlay : Overlay
{
    private const float TimePeriod = 600f;
    private const float MinPixelsPerMeter = 14f;
    private static readonly ProtoId<ShaderPrototype> Shader = "SCMDustMotes";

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
    // SCM-start
    private readonly TurfSystem _turf;
    private readonly Dictionary<Vector2i, (Vector4 Air, Vector4 Metal)> _tiles = new();
    private readonly List<(Vector2 Position, Vector4 Air, Vector4 Metal)> _visible = new();
    private readonly List<(Matrix3x2 Transform, float Size, int End)> _batches = new();
    // SCM-end
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[6 * 256];
    private List<Entity<MapGridComponent>> _grids = new();
    private ScreenWorldMapping _mapping;

    // SCM-start
    public bool Motes;
    public bool Scattering;
    public bool MetalSheen;

    public override OverlaySpace Space =>
        (MetalSheen ? OverlaySpace.WorldSpaceBelowEntities : 0) |
        (Motes || Scattering ? OverlaySpace.WorldSpaceBelowFOV : 0);
    // SCM-end

    public DustMotesOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypes.Index(Shader).InstanceUnique();
        _maps = _entities.System<SharedMapSystem>();
        _turf = _entities.System<TurfSystem>(); // SCM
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

        // SCM-start
        // Clyde draws the floor first, then sprites, then the air in the same viewport.
        var floor = args.Space == OverlaySpace.WorldSpaceBelowEntities;
        if (floor || !MetalSheen)
            GatherTiles(args);
        if (_visible.Count == 0)
            return;

        var lighting = args.Viewport.LightRenderTarget;
        var background = before.GetCachedForViewport(args.Viewport).EnlargedLightTarget;
        _shader.SetParameter("lightTexture", lighting.Texture);
        _shader.SetParameter("backgroundTexture", background.Texture);
        _shader.SetParameter("backgroundScale", (Vector2) lighting.Size / (Vector2) background.Size);
        _shader.SetParameter("pixelsPerMeter", _mapping.PixelsPerMeter);
        _shader.SetParameter("metalPass", floor ? 1f : 0f);
        _shader.SetParameter("scatter", Scattering ? 1f : 0f);
        _shader.SetParameter("motes", Motes ? 1f : 0f);
        if (!floor && Motes)
        {
            var seconds = _timing.RealTime.TotalSeconds;
            _shader.SetParameter("time", (float) (seconds % TimePeriod));
            _shader.SetParameter("epoch", (float) Math.Floor(seconds / TimePeriod));
        }

        var world = args.WorldHandle;
        world.UseShader(_shader);
        var i = 0;
        foreach (var (matrix, tileSize, end) in _batches)
        {
            world.SetTransform(matrix);
            var count = 0;
            for (; i < end; i++)
            {
                var (p, air, metal) = _visible[i];
                var weights = floor ? metal : air;
                if (weights == Vector4.Zero)
                    continue;
                // SCM-end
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

    // SCM-start
    private void GatherTiles(in OverlayDrawArgs args)
    {
        _visible.Clear();
        _batches.Clear();
        // SCM-end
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

            // SCM-start
            var start = _visible.Count;
            foreach (var (index, weights) in _tiles)
            {
                if (!_maps.TryGetTileRef(grid.Owner, grid.Comp, index, out var tile) || tile.Tile.IsEmpty)
                    continue;

                var metal = weights.Metal;
                if (metal != Vector4.Zero && !IsMetal(_turf.GetContentTileDefinition(tile)))
                    metal = Vector4.Zero;
                if (metal != Vector4.Zero || (Motes || Scattering) && weights.Air != Vector4.Zero)
                    _visible.Add(((Vector2) index * tileSize, weights.Air, metal));
            }

            if (_visible.Count != start)
                _batches.Add((matrix, tileSize, _visible.Count));
        }
    }

    private static bool IsMetal(ContentTileDefinition tile)
    {
        if (tile.Transparent || tile.MapAtmosphere)
            return false;

        var id = tile.ID;
        return id.StartsWith("FloorSteel", StringComparison.Ordinal) ||
               id.StartsWith("FloorShuttle", StringComparison.Ordinal) ||
               id is "FloorReinforced" or "FloorReinforcedHardened" or "FloorMetalDiamond" or
                   "FloorHull" or "FloorHullReinforced" or "FloorGold" or "FloorSilver" or "Plating" or "PlatingBrass";
    }
    // SCM-end

    // Merge the four corner weights before drawing. Overlapping lamps never draw a tile twice.
    private void CoverTiles(Vector2 center, float radius, float tileSize, Box2 view)
    {
        // SCM-start
        // Sampled only at tile corners. A narrow sheen can miss all four under a small lamp.
        // Keep a minimum footprint for metal only. The light texture still limits its reach.
        var radiusSq = radius * radius;
        var extent = MetalSheen ? MathF.Max(radius, 1.25f * tileSize) : radius;
        var metalX = 1f / MathF.Max(radiusSq / 3.8f, tileSize * tileSize);
        var metalY = 1f / (extent * extent);
        var left = (int) MathF.Floor(MathF.Max(view.Left, center.X - extent) / tileSize);
        var bottom = (int) MathF.Floor(MathF.Max(view.Bottom, center.Y - extent) / tileSize);
        var right = (int) MathF.Floor(MathF.Min(view.Right, center.X + extent) / tileSize);
        var top = (int) MathF.Floor(MathF.Min(view.Top, center.Y + extent) / tileSize);
        for (var y = bottom; y <= top; y++)
        for (var x = left; x <= right; x++)
        {
            var dx = x * tileSize - center.X;
            var dy = y * tileSize - center.Y;
            var u = new Vector4(dx, dx + tileSize, dx + tileSize, dx);
            var v = new Vector4(dy, dy, dy + tileSize, dy + tileSize);
            var xx = u * u;
            var yy = v * v;
            var air = Vector4.Max(Vector4.Zero, Vector4.One - (xx + yy) / radiusSq);
            var metal = MetalSheen
                ? Vector4.Max(Vector4.Zero, Vector4.One - xx * metalX - yy * metalY)
                : Vector4.Zero;
            if (air == Vector4.Zero && metal == Vector4.Zero)
                continue;

            var index = new Vector2i(x, y);
            _tiles.TryGetValue(index, out var previous);
            _tiles[index] = (Vector4.Max(previous.Air, air), Vector4.Max(previous.Metal, metal));
        }
        // SCM-end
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
