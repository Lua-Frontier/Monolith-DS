using System.Numerics;
using Content.Client.Atmos.Components;
using Content.Shared._LuaM.CCVar;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// -- Свет от живого огня: горящие тайлы рядом с камерой собираются в клетки 2x2, на каждую клетку — одна мягкая лампа без теней.
// -- Лампы клиентские и живут, пока в клетке что-то горит
public sealed partial class LuaMFireLightSystem : EntitySystem
{
    private const string LightPrototype = "LuaMFireTileLight";
    private const int CellTiles = 2;
    private const float ViewRange = 24f;
    private const int MaxLights = 96;
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromSeconds(0.2);

    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private SharedTransformSystem _transforms = default!;

    private readonly Dictionary<(EntityUid Grid, Vector2i Cell), EntityUid> _active = new();
    private readonly Dictionary<(EntityUid Grid, Vector2i Cell), int> _wanted = new();
    private readonly List<(EntityUid Grid, Vector2i Cell)> _gone = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private TimeSpan _nextUpdate;
    private FireEffects _effects;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, LuaMCVars.ShaderFire, _ => UpdateEffects());
        Subs.CVar(_cfg, LuaMCVars.PuddleFlames, _ => UpdateEffects(), true);
    }

    private void UpdateEffects()
    {
        _effects = FireEffects.Read(_cfg);
        _nextUpdate = TimeSpan.Zero;
        if (!_effects.Gas && !_effects.Puddles)
            Clear();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        Clear();
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if ((!_effects.Gas && !_effects.Puddles) || _timing.RealTime < _nextUpdate)
            return;

        _nextUpdate = _timing.RealTime + UpdateInterval;
        Collect();
        Apply();
    }

    private void Collect()
    {
        _wanted.Clear();
        var eye = _eye.CurrentEye.Position;
        if (eye.MapId == MapId.Nullspace)
            return;

        var view = Box2.CenteredAround(eye.Position, new Vector2(ViewRange * 2f));
        _grids.Clear();
        _maps.FindGridsIntersecting(eye.MapId, view, ref _grids);
        foreach (var grid in _grids)
        {
            if (!TryComp(grid.Owner, out GasTileOverlayComponent? gas))
                continue;

            var local = _transforms.GetInvWorldMatrix(grid.Owner).TransformBox(view);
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
                    if (data.FireState == 0 || !_effects.UsesShader(data.FireType))
                        continue;

                    var tile = chunk.Origin + new Vector2i(enumerator.X, enumerator.Y);
                    var cell = new Vector2i(
                        (int) MathF.Floor(tile.X / (float) CellTiles),
                        (int) MathF.Floor(tile.Y / (float) CellTiles));
                    var key = (grid.Owner, cell);
                    _wanted[key] = _wanted.GetValueOrDefault(key) + 1;
                }
            }
        }
    }

    private void Apply()
    {
        _gone.Clear();
        foreach (var (key, light) in _active)
        {
            if (!_wanted.ContainsKey(key) || Deleted(light))
                _gone.Add(key);
        }

        foreach (var key in _gone)
        {
            if (_active.Remove(key, out var light))
                QueueDel(light);
        }

        foreach (var (key, burning) in _wanted)
        {
            if (!_active.TryGetValue(key, out var light))
            {
                if (_active.Count >= MaxLights || !TryComp(key.Grid, out MapGridComponent? grid))
                    continue;

                var center = ((Vector2) key.Cell * CellTiles + new Vector2(CellTiles / 2f)) * grid.TileSize;
                light = Spawn(LightPrototype, new EntityCoordinates(key.Grid, center));
                _active[key] = light;
            }

            // -- Клетка с одним горящим тайлом светит скромно, полностью охваченная — шире
            _lights.SetRadius(light, 1.6f + 0.45f * Math.Min(burning, CellTiles * CellTiles));
        }
    }

    private void Clear()
    {
        foreach (var light in _active.Values)
        {
            QueueDel(light);
        }

        _active.Clear();
    }
}
