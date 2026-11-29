using System.Numerics;
using Content.Shared._Mono.Radar;
using Robust.Shared.Map;
using Robust.Shared.Map.Components; // LuaM
using Robust.Shared.Timing;
using System.Linq;

namespace Content.Client._Mono.Radar;

public sealed partial class RadarBlipsSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _xform = default!;

    private const double BlipStaleSeconds = 3.0;
    private TimeSpan _lastRequestTime = TimeSpan.Zero;
    private static readonly TimeSpan RequestThrottle = TimeSpan.FromMilliseconds(500);

    private TimeSpan _lastUpdatedTime;
    private List<BlipNetData> _blips = new();
    private List<MissileVectorNetData> _missiles = new();
    private List<HitscanNetData> _hitscans = new();
    private List<BlipConfig> _configPalette = new();

    // cached results to avoid allocating on every draw/frame
    private readonly List<BlipData> _cachedBlipData = new();
    private readonly List<MissileVectorData> _cachedMissileData = new();

    // LuaM-start
    private static readonly Color MissileLineColor = Color.FromHex("#00AACC");
    private static readonly Color MissileArcColor = Color.FromHex("#FF0040");
    private static readonly List<HitscanNetData> EmptyHitscans = new();

    /// <summary>
    /// Index of each blip in <see cref="_blips"/>, rebuilt after a new report or a removal.
    /// </summary>
    private readonly Dictionary<NetEntity, int> _blipIndex = new();
    private bool _blipIndexDirty = true;
    private uint _cachedBlipFrame = uint.MaxValue;
    private int _cachedBlipVersion = -1;
    private int _blipsVersion;

    private static readonly TimeSpan BlipGridLookupInterval = TimeSpan.FromSeconds(0.1);

    /// <summary>
    /// Grid under each blip in open space, by index in <see cref="_blips"/>.
    /// </summary>
    private EntityUid?[] _blipGrids = Array.Empty<EntityUid?>();
    private bool _blipGridsDirty = true;
    private TimeSpan _nextBlipGridLookup;
    private EntityQuery<MapGridComponent> _gridQuery;
    private EntityQuery<MapComponent> _mapQuery;
    // LuaM-end

    public override void Initialize()
    {
        base.Initialize();
        _gridQuery = GetEntityQuery<MapGridComponent>(); // LuaM
        _mapQuery = GetEntityQuery<MapComponent>(); // LuaM
        SubscribeNetworkEvent<GiveBlipsEvent>(HandleReceiveBlips);
        SubscribeNetworkEvent<BlipRemovalEvent>(RemoveBlip);
    }

    private void HandleReceiveBlips(GiveBlipsEvent ev, EntitySessionEventArgs args)
    {
        _configPalette = ev.ConfigPalette;
        _blips = ev.Blips;
        _missiles = ev.Missiles;
        _hitscans = ev.HitscanLines;
        _lastUpdatedTime = _timing.CurTime;
        _blipIndexDirty = true; // LuaM
        _blipGridsDirty = true; // LuaM
        _blipsVersion++; // LuaM
    }

    private void RemoveBlip(BlipRemovalEvent args)
    {
        // LuaM-start: removing default(BlipNetData) when the blip isn't there is pointless, and the index has to follow the list
        var idx = _blips.FindIndex(x => x.Uid == args.NetBlipUid);
        if (idx < 0)
            return;

        _blips.RemoveAt(idx);
        _blipIndexDirty = true;
        _blipGridsDirty = true;
        _blipsVersion++;
        // LuaM-end
    }

    public void RequestBlips(EntityUid console)
    {
        // Only request if we have a valid console
        if (!Exists(console))
            return;

        // Add request throttling to avoid network spam
        if (_timing.CurTime - _lastRequestTime < RequestThrottle)
            return;

        _lastRequestTime = _timing.CurTime;

        var netConsole = GetNetEntity(console);
        var ev = new RequestBlipsEvent(netConsole);
        RaiseNetworkEvent(ev);
    }

    /// <summary>
    /// Gets the current blips as world positions with their scale, color and shape.
    /// </summary>
    public List<BlipData> GetCurrentBlips()
    {
        // LuaM-start
        if (_cachedBlipFrame == _timing.CurFrame && _cachedBlipVersion == _blipsVersion)
            return _cachedBlipData;

        _cachedBlipFrame = _timing.CurFrame;
        _cachedBlipVersion = _blipsVersion;
        // LuaM-end

        // clear the cache and bail early if the data is stale
        _cachedBlipData.Clear();
        if (_timing.CurTime.TotalSeconds - _lastUpdatedTime.TotalSeconds > BlipStaleSeconds)
            return _cachedBlipData;

        // LuaM-start: grid lookups of blips in open space are refreshed 10 times a second, not on every frame
        var refreshGrids = _blipGridsDirty || _timing.RealTime >= _nextBlipGridLookup;
        if (refreshGrids)
        {
            _nextBlipGridLookup = _timing.RealTime + BlipGridLookupInterval;
            _blipGridsDirty = false;
            if (_blipGrids.Length < _blips.Count)
                Array.Resize(ref _blipGrids, Math.Max(_blips.Count, _blipGrids.Length * 2));
        }
        // LuaM-end

        // populate the cached list instead of allocating a new one each frame
//        foreach (var blip in _blips) // Commented by LuaM: by index for _blipGrids
        for (var i = 0; i < _blips.Count; i++) // LuaM
        {
            var blip = _blips[i]; // LuaM
            var coord = GetCoordinates(blip.Position);

            if (!coord.IsValid(EntityManager))
                continue;

            var predictedPos = new EntityCoordinates(coord.EntityId, coord.Position + blip.Vel * (float)(_timing.CurTime - _lastUpdatedTime).TotalSeconds);

            var predictedMap = _xform.ToMapCoordinates(predictedPos);

            var config = _configPalette[blip.ConfigIndex];
            var rotation = blip.Rotation;
            // hijack our shape if we're on a grid and we want to do that
//            if (_map.TryFindGridAt(predictedMap, out var grid, out _) && grid != EntityUid.Invalid) // Commented by LuaM
// LuaM-start: the server sends a blip on a grid relative to that grid, the tree of grids is only searched for blips in open space
            EntityUid? maybeGrid;
            if (_gridQuery.HasComp(coord.EntityId) && !_mapQuery.HasComp(coord.EntityId)) // a planet map is a grid too, grids over it are searched
            {
                maybeGrid = coord.EntityId;
            }
            else if (refreshGrids)
            {
                maybeGrid = _map.TryFindGridAt(predictedMap, out var foundGrid, out _) && foundGrid != EntityUid.Invalid
                    ? foundGrid
                    : null;
                _blipGrids[i] = maybeGrid;
            }
            else
            {
                maybeGrid = _blipGrids[i];
                if (maybeGrid is { } cachedGrid && !_gridQuery.HasComp(cachedGrid))
                    maybeGrid = null;
            }

            if (maybeGrid is { } grid)
// LuaM-end
            {
                if (blip.OnGridConfigIndex is { } gridIdx)
                    config = _configPalette[gridIdx];
                rotation += Transform(grid).LocalRotation;
            }
//            var maybeGrid = grid != EntityUid.Invalid ? grid : (EntityUid?)null; // Commented by LuaM

            _cachedBlipData.Add(new(blip.Uid, predictedPos, rotation, maybeGrid, config, predictedMap.Position)); // LuaM: map position
        }

        return _cachedBlipData;
    }

    /// <summary>
    /// Gets the missile vectors to be rendered on the radar
    /// </summary>
    public List<MissileVectorData> GetMissileLines()
    {
        // clear the cache and bail early if the data is stale
        _cachedMissileData.Clear();
        if (_timing.CurTime.TotalSeconds - _lastUpdatedTime.TotalSeconds > BlipStaleSeconds)
            return _cachedMissileData;

        // populate the cached list instead of allocating a new one each frame
        // LuaM-start: blips are looked up by index, not by scanning the whole list for every missile each frame
        if (_missiles.Count == 0)
            return _cachedMissileData;

        if (_blipIndexDirty)
        {
            _blipIndex.Clear();
            for (var i = 0; i < _blips.Count; i++)
            {
                _blipIndex.TryAdd(_blips[i].Uid, i);
            }

            _blipIndexDirty = false;
        }
        // LuaM-end

        foreach (var missile in _missiles)
        {
            // LuaM-start: a missile without its blip used to draw its lines from the map origin
            if (!_blipIndex.TryGetValue(missile.Uid, out var blipIdx))
                continue;

            var tiedBlip = _blips[blipIdx];
            var coord = tiedBlip.Position;
            var color = MissileLineColor;
            var colorArcs = MissileArcColor;
            // LuaM-end

            var predictedPosStart = new NetCoordinates(missile.Uid, coord.Position + tiedBlip.Vel * (float)(_timing.CurTime - _lastUpdatedTime).TotalSeconds);
            var posEnd = Vector2.Create(
                predictedPosStart.X + (missile.Range / 2) * (float)Math.Cos(tiedBlip.Rotation + Math.PI * -0.5),
                predictedPosStart.Y + (missile.Range / 2) * (float)Math.Sin(tiedBlip.Rotation + Math.PI * -0.5));
            var predictedPosEnd = new NetCoordinates(missile.Uid, posEnd);

            _cachedMissileData.Add(new(missile.Uid, predictedPosStart, predictedPosEnd, color));
            if (missile.ScanArc > 0)
            {
                var posEndLeft = Vector2.Create(
                    predictedPosStart.X + (missile.Range) * (float)Math.Cos(tiedBlip.Rotation + Math.PI * -0.5 - (missile.ScanArc * 0.5)),
                    predictedPosStart.Y + (missile.Range) * (float)Math.Sin(tiedBlip.Rotation + Math.PI * -0.5 - (missile.ScanArc * 0.5)));
                var posEndRight = Vector2.Create(
                    predictedPosStart.X + (missile.Range) * (float)Math.Cos(tiedBlip.Rotation + Math.PI * -0.5 + (missile.ScanArc * 0.5)),
                    predictedPosStart.Y + (missile.Range) * (float)Math.Sin(tiedBlip.Rotation + Math.PI * -0.5+ (missile.ScanArc * 0.5)));
                var predictedPosLeft = new NetCoordinates(missile.Uid, posEndLeft);
                var predictedPosRight = new NetCoordinates(missile.Uid, posEndRight);
                _cachedMissileData.Add(new(missile.Uid, predictedPosStart, predictedPosLeft, colorArcs));
                _cachedMissileData.Add(new(missile.Uid, predictedPosStart, predictedPosRight, colorArcs));
            }
        }

        return _cachedMissileData;
    }

    /// <summary>
    /// Gets the hitscan lines to be rendered on the radar
    /// </summary>
    public List<HitscanNetData> GetHitscanLines()
    {
        if (_timing.CurTime.TotalSeconds - _lastUpdatedTime.TotalSeconds > BlipStaleSeconds)
            return EmptyHitscans; // LuaM: no new list every frame

        return _hitscans;
    }
}

public record struct BlipData
(
    NetEntity NetUid,
    EntityCoordinates Position,
    Angle Rotation,
    EntityUid? GridUid,
    BlipConfig Config,
    Vector2 MapPosition // LuaM: computed anyway, the radar transformed the position to the map a second time
);

public record struct MissileVectorData
(
    NetEntity NetUid,
    NetCoordinates PositionStart,
    NetCoordinates PositionEnd,
    Color Color
);
