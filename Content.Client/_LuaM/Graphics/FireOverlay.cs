using System.Numerics;
using Content.Client.Atmos.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// -- Живой огонь вместо текстуры fire.rsi: горящие тайлы пишутся мягкими пятнами в маску (сила и температура),
// -- затем один проход шейдера рисует по маске языки пламени в мировых координатах — соседние тайлы сливаются в один пожар
public sealed partial class FireOverlay : Overlay
{
    private const int MaxTiles = 2048;
    private const float TimePeriod = 600f;
    private const float BlobRadius = 0.95f;
    private const float CoolKelvin = 500f;
    private const float HotKelvin = 3500f;
    private static readonly ProtoId<ShaderPrototype> SourceShader = "LuaMHeatHazeSource";
    private static readonly ProtoId<ShaderPrototype> FireShader = "LuaMFire";

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly SharedMapSystem _maps;
    private readonly ShaderInstance _source;
    private readonly ShaderInstance _fire;
    private readonly List<FireTile> _tiles = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private IRenderTexture? _mask;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public FireOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _maps = _entities.System<SharedMapSystem>();
        _source = _prototypes.Index(SourceShader).InstanceUnique();
        _fire = _prototypes.Index(FireShader).InstanceUnique();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        _tiles.Clear();
        if (args.Viewport.Eye == null || args.Viewport.Eye != _eye.CurrentEye)
            return false;

        Collect(args.MapId, args.WorldBounds, args.WorldAABB.Enlarged(2f));
        return _tiles.Count > 0;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        var maskSize = Vector2i.ComponentMax(viewport.Size / 2, Vector2i.One);
        if (_mask == null || _mask.Size != maskSize)
        {
            _mask?.Dispose();
            _mask = _clyde.CreateRenderTarget(maskSize,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
                new TextureSampleParameters { Filter = true },
                "luam-fire-mask");
        }

        // -- Красный канал — сила огня, зелёный — сила, умноженная на жар: шейдер делит одно на другое и получает средний жар
        var worldToMask = viewport.GetWorldToLocalMatrix() * Matrix3x2.CreateScale(0.5f);
        var world = args.WorldHandle;
        var tiles = _tiles;
        var source = _source;
        world.RenderInRenderTarget(_mask, () =>
        {
            world.SetTransform(worldToMask);
            world.UseShader(source);
            foreach (var tile in tiles)
            {
                world.DrawTextureRect(Texture.White,
                    Box2.CenteredAround(tile.Center, new Vector2(tile.Size * BlobRadius * 2f)),
                    new Color(tile.Strength, tile.Strength * tile.Heat, 0f));
            }
            world.UseShader(null);
            world.SetTransform(Matrix3x2.Identity);
        }, Color.Black);

        var mapping = ScreenWorldMapping.From(viewport);
        _fire.SetParameter("maskTexture", _mask.Texture);
        mapping.Apply(_fire);
        _fire.SetParameter("time", (float) (_timing.RealTime.TotalSeconds % TimePeriod));
        world.UseShader(_fire);
        world.DrawRect(args.WorldBounds, Color.White);
        world.UseShader(null);
    }

    private void Collect(MapId mapId, Box2Rotated worldBounds, Box2 bounds)
    {
        _grids.Clear();
        _maps.FindGridsIntersecting(mapId, bounds, ref _grids);
        foreach (var grid in _grids)
        {
            if (!_entities.TryGetComponent(grid.Owner, out GasTileOverlayComponent? gas))
                continue;

            var matrix = _transforms.GetWorldMatrix(grid.Owner);
            var local = _transforms.GetInvWorldMatrix(grid.Owner).TransformBox(worldBounds).Enlarged(2f);
            var tileSize = grid.Comp.TileSize;
            var chunkSpan = SharedGasTileOverlaySystem.ChunkSize * tileSize;
            foreach (var chunk in gas.Chunks.Values)
            {
                var chunkOrigin = (Vector2) chunk.Origin * tileSize;
                if (!local.Intersects(new Box2(chunkOrigin, chunkOrigin + new Vector2(chunkSpan))))
                    continue;

                var enumerator = new GasChunkEnumerator(chunk);
                while (enumerator.MoveNext(out var data))
                {
                    if (data.FireState == 0 || _tiles.Count >= MaxTiles)
                        continue;

                    var center = chunkOrigin + (new Vector2(enumerator.X, enumerator.Y) + new Vector2(0.5f)) * tileSize;
                    _tiles.Add(new FireTile(Vector2.Transform(center, matrix), tileSize,
                        0.45f + 0.18f * data.FireState, Heat(data)));
                }
            }
        }
    }

    // -- Жар 0..1 по температуре газа: от оранжевого пламени до бело-голубого у раскалённой плазмы
    private static float Heat(in SharedGasTileOverlaySystem.GasOverlayData data)
    {
        var temperature = data.ByteGasTemperature.Value;
        if (temperature > ThermalByte.TempResolution)
            return 0.3f;

        var kelvin = temperature * ThermalByte.TempDegreeResolution;
        return Math.Clamp((kelvin - CoolKelvin) / (HotKelvin - CoolKelvin), 0f, 1f);
    }

    protected override void DisposeBehavior()
    {
        _mask?.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct FireTile(Vector2 Center, float Size, float Strength, float Heat);
}
