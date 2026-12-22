using System.Numerics;
using Content.Client.Atmos.Components;
using Content.Shared._LuaM.CCVar;
using Robust.Shared.Configuration;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

internal readonly record struct FireEffects(bool Gas, bool Puddles)
{
    internal const byte Puddle = 1; // HotspotType.Puddle on the server.

    public static FireEffects Read(IConfigurationManager cfg) =>
        new(cfg.GetCVar(LuaMCVars.ShaderFire), cfg.GetCVar(LuaMCVars.PuddleFlames));

    public bool UsesShader(byte type) => type == Puddle ? Puddles : Gas;
}

// -- Pixel flames and a low glow for both gas fires and burning liquids.
// -- Шум считается в координатах грида, поэтому соседние тайлы сливаются в один пожар и узор не ползёт вместе с кораблём
public sealed partial class FireOverlay : Overlay
{
    private const int MaxTiles = 4096;
    private const float TimePeriod = 600f;
    private const float CoolKelvin = 500f;
    private const float HotKelvin = ThermalByte.TempMaximum;
    // -- Насколько свечение выходит за край тайла, в долях тайла. Должно совпадать с Spread в fire.swsl
    private const float Spread = 0.3f;
    // -- Тайл загорается вспышкой: яркость за IgniteSeconds доходит до пика с запасом FlareBoost и оседает,
    // -- погасший тайл тускнеет за FadeSeconds
    private const float IgniteSeconds = 0.12f;
    private const float FlareBoost = 0.6f;
    private const float FlareSeconds = 0.25f;
    private const float FadeSeconds = 0.35f;
    private const double ForgetGridSeconds = 10;
    // -- Учёт тайлов ведётся с этим запасом вокруг вида: въехавший в кадр тайл уже знаком и не вспыхивает заново
    private const float TrackMargin = 16f;
    private static readonly ProtoId<ShaderPrototype> FireShader = "LuaMFire";
    private static readonly ProtoId<ShaderPrototype> PuddleShader = "LuaMPuddleFire";

    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly SharedTransformSystem _transforms;
    private readonly SharedMapSystem _maps;
    private readonly ShaderInstance _fire;
    private readonly ShaderInstance _puddle;
    internal FireEffects Effects { get; set; }
    private readonly Dictionary<EntityUid, GridFire> _fires = new();
    private readonly List<EntityUid> _staleGrids = new();
    private readonly List<Vector2i> _outTiles = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private int _frame;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public FireOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transforms = _entities.System<SharedTransformSystem>();
        _maps = _entities.System<SharedMapSystem>();
        _fire = _prototypes.Index(FireShader).InstanceUnique();
        _puddle = _prototypes.Index(PuddleShader).InstanceUnique();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        _frame++;
        var now = _timing.RealTime.TotalSeconds;
        ForgetStaleGrids(now);

        _grids.Clear();
        _maps.FindGridsIntersecting(args.MapId, args.WorldAABB.Enlarged(1f), ref _grids);
        if (_grids.Count == 0)
            return;

        var world = args.WorldHandle;
        var drawn = 0;
        var time = (float) (now % TimePeriod);
        if (Effects.Gas)
            _fire.SetParameter("time", time);
        if (Effects.Puddles)
            _puddle.SetParameter("time", time);
        ShaderInstance? active = null;
        foreach (var grid in _grids)
        {
            if (!_entities.TryGetComponent(grid.Owner, out GasTileOverlayComponent? gas))
                continue;

            if (!_fires.TryGetValue(grid.Owner, out var fires))
            {
                fires = new GridFire();
                _fires[grid.Owner] = fires;
            }

            fires.Seen = now;
            var local = _transforms.GetInvWorldMatrix(grid.Owner).TransformBox(args.WorldBounds).Enlarged(1f);
            var tileSize = grid.Comp.TileSize;
            var tracked = local.Enlarged(TrackMargin * tileSize);
            var chunkSpan = SharedGasTileOverlaySystem.ChunkSize * tileSize;
            world.SetTransform(_transforms.GetWorldMatrix(grid.Owner));

            foreach (var chunk in gas.Chunks.Values)
            {
                var chunkOrigin = (Vector2) chunk.Origin * tileSize;
                if (!tracked.Intersects(new Box2(chunkOrigin, chunkOrigin + new Vector2(chunkSpan))))
                    continue;

                var enumerator = new GasChunkEnumerator(chunk);
                while (enumerator.MoveNext(out var data))
                {
                    if (data.FireState == 0)
                        continue;

                    var tile = chunk.Origin + new Vector2i(enumerator.X, enumerator.Y);
                    if (!tracked.Contains(((Vector2) tile + new Vector2(0.5f)) * tileSize))
                        continue;

                    if (!Effects.UsesShader(data.FireType))
                    {
                        // This tile is drawn by the RSI overlay, including a change of fuel mid-fire.
                        fires.Tiles.Remove(tile);
                        continue;
                    }

                    if (!fires.Tiles.TryGetValue(tile, out var fire))
                    {
                        fire = new FireTile { Ignited = now, Out = -1, Flare = true };
                        fires.Tiles[tile] = fire;
                    }
                    else if (fire.Out >= 0)
                    {
                        // -- Тайл снова загорелся, пока гас: разгораемся с текущей яркости без новой вспышки,
                        // -- иначе края пожара, где атмос то гасит, то зажигает тайлы, мигали бы
                        fire.Start = MathF.Min(Brightness(fire, now), 1f);
                        fire.Ignited = now;
                        fire.Out = -1;
                        fire.Flare = false;
                    }

                    fire.Frame = _frame;
                    fire.Strength = 0.55f + 0.15f * data.FireState;
                    fire.Heat = Heat(data);
                    fire.Type = data.FireType;
                }
            }

            _outTiles.Clear();
            foreach (var (tile, fire) in fires.Tiles)
            {
                // Запаса в 16 тайлов хватает для плавного входа в кадр. За ним запись устаревает.
                if (!Effects.UsesShader(fire.Type) ||
                    fire.Frame != _frame && !tracked.Contains(((Vector2) tile + new Vector2(0.5f)) * tileSize))
                {
                    _outTiles.Add(tile);
                    continue;
                }

                if (fire.Frame != _frame && fire.Out < 0)
                    fire.Out = now;

                var brightness = Brightness(fire, now);
                if (brightness <= 0f)
                {
                    _outTiles.Add(tile);
                    continue;
                }

                if (drawn >= MaxTiles)
                    continue;

                if (DrawTile(world, tile, tileSize, local, fire, brightness, ref active))
                    drawn++;
            }

            foreach (var tile in _outTiles)
                fires.Tiles.Remove(tile);
        }

        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    private bool DrawTile(DrawingHandleWorld world, Vector2i tile, float tileSize, Box2 local, FireTile fire, float brightness,
        ref ShaderInstance? active)
    {
        var left = tile.X - Spread;
        var bottom = tile.Y - Spread;
        var right = tile.X + 1 + Spread;
        var top = tile.Y + 1 + Spread;
        var quad = new Box2(left * tileSize, bottom * tileSize, right * tileSize, top * tileSize);
        if (!local.Intersects(quad))
            return false;

        // -- Текстура белая 1x1, поэтому "регион" в пикселях становится UV шейдера напрямую:
        // -- UV пробегает по координатам грида в тайлах, и шум непрерывен между соседними тайлами.
        // -- Движок пишет в UV (left, 1 - region.Bottom) .. (right, 1 - region.Top), отсюда перевёрнутые верх и низ.
        // -- Сила, жар и яркость вспышки едут в цвете вершины; движок переводит его из sRGB, поэтому кладём уже переведённым обратно
        var region = new UIBox2(left, 1 - top, right, 1 - bottom);
        var shader = fire.Type == FireEffects.Puddle ? _puddle : _fire;
        if (active != shader)
        {
            world.UseShader(shader);
            active = shader;
        }

        var payload = Color.ToSrgb(new Color(fire.Strength, fire.Heat, brightness / (1f + FlareBoost), 1f));
        world.DrawTextureRectRegion(Texture.White, quad, payload, region);
        return true;
    }

    // -- Быстрый подъём до пика с запасом, затем оседание к 1; после погасания — плавный спад к 0
    private static float Brightness(FireTile fire, double now)
    {
        if (fire.Out >= 0)
        {
            var fade = 1f - (float) (now - fire.Out) / FadeSeconds;
            return fade <= 0f ? 0f : fade * fade * Lit(fire, fire.Out);
        }

        return Lit(fire, now);
    }

    private static float Lit(FireTile fire, double now)
    {
        var age = (float) (now - fire.Ignited);
        var rise = Math.Clamp(age / IgniteSeconds, 0f, 1f);
        rise = rise * rise * (3f - 2f * rise);
        if (!fire.Flare)
            return fire.Start + (1f - fire.Start) * rise;

        if (age < IgniteSeconds)
            return MathF.Max(0.02f, rise) * (1f + FlareBoost);

        return 1f + FlareBoost * MathF.Exp(-(age - IgniteSeconds) / FlareSeconds);
    }

    private void ForgetStaleGrids(double now)
    {
        _staleGrids.Clear();
        foreach (var (uid, fires) in _fires)
        {
            if (now - fires.Seen > ForgetGridSeconds)
                _staleGrids.Add(uid);
        }

        foreach (var uid in _staleGrids)
            _fires.Remove(uid);
    }

    // The atmosphere stream saturates at 1000 K, even for hotter fires.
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
        _fire.Dispose();
        _puddle.Dispose();
        base.DisposeBehavior();
    }

    private sealed class GridFire
    {
        public readonly Dictionary<Vector2i, FireTile> Tiles = new();
        public double Seen;
    }

    private sealed class FireTile
    {
        public double Ignited;
        public double Out;
        public int Frame;
        // -- Вспышка только у свежего огня; повторно загоревшийся тайл разгорается со Start
        public bool Flare;
        public float Start;
        public float Strength;
        public float Heat;
        public byte Type;
    }
}
