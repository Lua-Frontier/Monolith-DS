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

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ILightManager _light = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly ShaderInstance _shader;
    private readonly SharedMapSystem _maps;
    private readonly SharedTransformSystem _transforms;
    private List<Entity<MapGridComponent>> _grids = new();
    private ScreenWorldMapping _mapping;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public DustMotesOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypes.Index(Shader).InstanceUnique();
        _maps = _entities.System<SharedMapSystem>();
        _transforms = _entities.System<SharedTransformSystem>();
        ZIndex = 999;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { DrawLight: true } eye || eye != _eye.CurrentEye || !_light.Enabled)
            return false;

        if (_entities.TryGetComponent(args.MapUid, out MapComponent? map) && !map.LightingEnabled)
            return false;

        _mapping = ScreenWorldMapping.From(args.Viewport);
        return _mapping.PixelsPerMeter >= MinPixelsPerMeter;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        _shader.SetParameter("lightTexture", args.Viewport.LightRenderTarget.Texture);
        _shader.SetParameter("pixelsPerMeter", _mapping.PixelsPerMeter);
        var seconds = _timing.RealTime.TotalSeconds;
        _shader.SetParameter("time", (float) (seconds % TimePeriod));
        _shader.SetParameter("epoch", (float) Math.Floor(seconds / TimePeriod));
        var ambient = Color.FromSrgb(_clyde.GetClearColor(args.MapUid));
        _shader.SetParameter("ambient", 0.2126f * ambient.R + 0.7152f * ambient.G + 0.0722f * ambient.B);
        // -- Пыль только над полом гридов: в космосе карта освещения светлая, и полноэкранный проход сыпал пыль в пустоту
        var world = args.WorldHandle;
        world.UseShader(_shader);
        _grids.Clear();
        _maps.FindGridsIntersecting(args.MapId, args.WorldAABB, ref _grids);
        foreach (var grid in _grids)
        {
            var (_, _, matrix, inverse) = _transforms.GetWorldPositionRotationMatrixWithInv(grid.Owner);
            var local = inverse.TransformBox(args.WorldBounds);
            var tileSize = grid.Comp.TileSize;
            world.SetTransform(matrix);
            // -- Соседние плитки склеиваются в полосы: на порядок меньше квадов при дальнем зуме
            var tiles = _maps.GetLocalTilesIntersecting(grid.Owner, grid.Comp, local);
            var run = false;
            Vector2i start = default, end = default;
            while (tiles.MoveNext(out var tile))
            {
                var index = tile.GridIndices;
                if (run && start.Y == end.Y && index.Y == end.Y && index.X == end.X + 1)
                {
                    end = index;
                    continue;
                }

                if (run && start.X == end.X && index.X == end.X && index.Y == end.Y + 1)
                {
                    end = index;
                    continue;
                }

                if (run)
                    DrawRun(world, start, end, tileSize);

                run = true;
                start = end = index;
            }

            if (run)
                DrawRun(world, start, end, tileSize);
        }

        world.SetTransform(System.Numerics.Matrix3x2.Identity);
        world.UseShader(null);
    }

    // -- В UV кладём координаты грида: пыль висит в воздухе шаттла и не плывёт по салону, когда он летит или поворачивает
    private static void DrawRun(DrawingHandleWorld world, Vector2i start, Vector2i end, ushort tileSize)
    {
        var quad = new Box2(start.X * tileSize, start.Y * tileSize, (end.X + 1) * tileSize, (end.Y + 1) * tileSize);
        var region = new UIBox2(quad.Left, 1f - quad.Top, quad.Right, 1f - quad.Bottom);
        world.DrawTextureRectRegion(Texture.White, quad, Color.White, region);
    }

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        base.DisposeBehavior();
    }
}
