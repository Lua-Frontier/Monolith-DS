using System.Numerics;
using Content.Server.Body.Components;
using Content.Server.Decals;
using Content.Shared._LuaM.Gore;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage;
using Content.Shared.Decals;
using Content.Shared.FixedPoint;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Gore;

// -- Брызги крови от ранящего удара (по мотивам Wolfgate G1): спрайт летит от раны вдоль линии удара,
// -- а где он упадёт — стена или пол — решается сразу, одной проходкой не дальше трёх тайлов
public sealed partial class LuaMBloodSpraySystem : EntitySystem
{
    private static readonly EntProtoId SprayProto = "LuaMBloodSpray";
    private static readonly EntProtoId WallSplatProto = "LuaMBloodSplatWall";
    private static readonly string[] SprayStates = { "hitsplatter1_free", "hitsplatter2_free", "hitsplatter3_free" };
    private static readonly string[] WallStates = { "splatter1", "splatter2", "splatter3", "splatter4", "splatter5", "splatter6" };
    private static readonly ProtoId<DecalPrototype>[] FloorDecals =
    {
        "LuaMBloodFloor1", "LuaMBloodFloor2", "LuaMBloodFloor3", "LuaMBloodFloor4", "LuaMBloodFloor5",
    };

    private const float MinWounding = 4f;
    private const float BluntShare = 0.4f;
    private const float Travel = 0.35f;
    private const float LandShare = 0.55f;
    private const float FloorAlpha = 0.5f;
    private const float WallAlpha = 0.75f;
    private const int SamplesPerTile = 4;
    private const int MaxPerTile = 3;
    private const int BurstBudget = 3;
    private static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);

    [Dependency] private DecalSystem _decals = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private TurfSystem _turf = default!;

    private readonly List<PendingSplat> _pending = new();
    private readonly Dictionary<EntityUid, Burst> _bursts = new();
    private readonly HashSet<Entity<LuaMBloodSplatComponent>> _splatsOnTile = new();
    private readonly List<EntityUid> _orphans = new();
    private TimeSpan _nextSweep;

    public override void Initialize()
    {
        base.Initialize();
        // -- Пара Bloodstream + DamageChanged уже занята BloodstreamSystem, поэтому слушаем Damageable
        SubscribeLocalEvent<DamageableComponent, DamageChangedEvent>(OnDamageChanged);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        if (now >= _nextSweep)
        {
            _nextSweep = now + SweepInterval;
            SweepOrphans();
        }

        if (_pending.Count == 0)
            return;

        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].At > now)
                continue;

            Place(_pending[i]);
            _pending.RemoveAt(i);
        }
    }

    private void OnDamageChanged(Entity<DamageableComponent> ent, ref DamageChangedEvent args)
    {
        if (!args.DamageIncreased || args.DamageDelta is not { } delta || !TryComp(ent, out BloodstreamComponent? bloodstream))
            return;

        var body = new Entity<BloodstreamComponent>(ent, bloodstream);

        var wounding = Damage(delta, "Slash") + Damage(delta, "Piercing") + Damage(delta, "Blunt") * BluntShare;
        if (wounding < MinWounding || !TakeBurst(body))
            return;

        if (GetBloodColor(body) is not { } color)
            return;

        var xform = Transform(body);
        if (xform.GridUid is not { } gridUid || !TryComp(gridUid, out MapGridComponent? grid) || xform.ParentUid != gridUid)
            return;

        var angle = GetHitAngle(body, args.Origin);
        var tiles = wounding >= 15f ? 3f : wounding >= 6f ? 2f : 1f;

        var reach = Queue((gridUid, grid), xform, angle, tiles, color);

        var spray = Spawn(SprayProto, _transform.GetMoverCoordinates(body, xform));
        var comp = EnsureComp<LuaMBloodSprayComponent>(spray);
        comp.Angle = (float) angle.Theta;
        comp.Distance = reach;
        comp.Color = color;
        comp.State = _random.Pick(SprayStates);
        comp.Travel = Travel;
        Dirty(spray, comp);
    }

    private static float Damage(DamageSpecifier delta, string type)
    {
        return delta.DamageDict.TryGetValue(type, out var value) && value > FixedPoint2.Zero ? value.Float() : 0f;
    }

    // -- Автоматический огонь не превращает тело в фонтан: не больше трёх брызг за полторы секунды
    private bool TakeBurst(EntityUid body)
    {
        var now = _timing.CurTime;
        if (_bursts.Count > 256)
        {
            foreach (var (uid, old) in _bursts)
            {
                if (now - old.Start > BurstWindow)
                    _bursts.Remove(uid);
            }
        }

        if (!_bursts.TryGetValue(body, out var burst) || now - burst.Start > BurstWindow)
            burst = new Burst(now, 0);

        if (burst.Count >= BurstBudget)
            return false;

        _bursts[body] = burst with { Count = burst.Count + 1 };
        return true;
    }

    private Color? GetBloodColor(Entity<BloodstreamComponent> body)
    {
        if (!_solutions.ResolveSolution(body.Owner, body.Comp.BloodSolutionName, ref body.Comp.BloodSolution, out var solution)
            || solution.Volume <= FixedPoint2.Zero)
        {
            return null;
        }

        return _prototypes.TryIndex(body.Comp.BloodReagent, out ReagentPrototype? reagent) ? reagent.SubstanceColor : null;
    }

    // -- Линия удара: от нападающего к телу; если её нет — случайное направление
    private Angle GetHitAngle(EntityUid body, EntityUid? origin)
    {
        if (origin is { } source && source != body && !TerminatingOrDeleted(source))
        {
            var from = _transform.GetMapCoordinates(source);
            var to = _transform.GetMapCoordinates(body);
            var away = to.Position - from.Position;
            if (from.MapId == to.MapId && away.LengthSquared() > 0.01f)
                return new Angle(away);
        }

        return _random.NextAngle();
    }

    private float Queue(Entity<MapGridComponent> grid, TransformComponent xform, Angle angle, float tiles, Color color)
    {
        var start = _maps.TileIndicesFor(grid.Owner, grid.Comp, _transform.GetMapCoordinates(xform));
        var step = (angle - _transform.GetWorldRotation(grid.Owner)).ToVec();
        var from = (Vector2) start + new Vector2(0.5f, 0.5f);
        var landing = start;
        var wall = false;
        var reach = tiles;
        var samples = (int) tiles * SamplesPerTile;
        for (var i = 1; i <= samples; i++)
        {
            var point = from + step * (i / (float) SamplesPerTile);
            var tile = new Vector2i((int) MathF.Floor(point.X), (int) MathF.Floor(point.Y));
            if (tile == landing)
                continue;

            landing = tile;
            if (_turf.IsTileBlocked(grid.Owner, tile, CollisionGroup.Impassable, grid.Comp))
            {
                wall = true;
                reach = Math.Max(0.5f, (i - 1) / (float) SamplesPerTile);
                break;
            }
        }

        // -- Пятно ставится раньше конца полёта: декаль ещё идёт по сети, и брызги шлёпаются прямо в неё
        _pending.Add(new PendingSplat(grid.Owner, landing, angle, wall, color, _timing.CurTime + TimeSpan.FromSeconds(Travel * LandShare)));
        return reach;
    }

    private void Place(PendingSplat splat)
    {
        if (!TryComp(splat.Grid, out MapGridComponent? grid))
            return;

        // -- Пока брызги летели, дверь могла открыться: тогда пятно ложится на пол
        if (splat.Wall && _turf.IsTileBlocked(splat.Grid, splat.Tile, CollisionGroup.Impassable, grid))
            PlaceWall(splat);
        else
            PlaceFloor(splat, grid);
    }

    private void PlaceWall(PendingSplat splat)
    {
        var centre = new EntityCoordinates(splat.Grid, (Vector2) splat.Tile + new Vector2(0.5f, 0.5f));
        Cap(centre);

        var entity = Spawn(WallSplatProto, centre);
        var comp = EnsureComp<LuaMBloodSplatComponent>(entity);
        comp.Color = splat.Color.WithAlpha(splat.Color.A * WallAlpha);
        comp.State = _random.Pick(WallStates);
        Dirty(entity, comp);

        // -- Пятно смотрит назад, туда, откуда прилетело; поворот привязан к осям грида, как стены
        var facing = splat.Angle + Math.PI + MathHelper.PiOver2 - _transform.GetWorldRotation(splat.Grid);
        var snapped = Math.Round(facing.Theta / MathHelper.PiOver4) * MathHelper.PiOver4;
        _transform.SetLocalRotation(entity, new Angle(snapped));
    }

    private void PlaceFloor(PendingSplat splat, MapGridComponent grid)
    {
        if (!_maps.TryGetTileRef(splat.Grid, grid, splat.Tile, out var tileRef) || _turf.IsSpace(tileRef))
            return;

        // -- Декаль стоит в углу своего тайла; рамка шире захватила бы углы соседей
        var bounds = Box2.CenteredAround((Vector2) splat.Tile, new Vector2(0.2f, 0.2f));
        var already = 0;
        foreach (var (_, decal) in _decals.GetDecalsIntersecting(splat.Grid, bounds))
        {
            if (decal.Cleanable && Array.IndexOf(FloorDecals, new ProtoId<DecalPrototype>(decal.Id)) >= 0)
                already++;
        }

        if (already >= MaxPerTile)
            return;

        _decals.TryAddDecal(_random.Pick(FloorDecals), new EntityCoordinates(splat.Grid, splat.Tile), out _,
            splat.Color.WithAlpha(splat.Color.A * FloorAlpha), Angle.FromDegrees(_random.Next(4) * 90), cleanable: true);
    }

    // -- Пятно держится, пока тайл непроходим: разобранная стена, разбитое окно или открытая дверь его убирают
    private void SweepOrphans()
    {
        _orphans.Clear();
        var query = EntityQueryEnumerator<LuaMBloodSplatComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid is not { } gridUid || !TryComp(gridUid, out MapGridComponent? grid))
            {
                _orphans.Add(uid);
                continue;
            }

            var tile = _maps.TileIndicesFor(gridUid, grid, xform.Coordinates);
            if (!_turf.IsTileBlocked(gridUid, tile, CollisionGroup.Impassable, grid))
                _orphans.Add(uid);
        }

        foreach (var uid in _orphans)
            QueueDel(uid);
    }

    // -- Не больше трёх пятен на тайл стены: старейшее уходит
    private void Cap(EntityCoordinates centre)
    {
        _splatsOnTile.Clear();
        _lookup.GetEntitiesInRange(centre, 0.45f, _splatsOnTile);

        var count = 0;
        var oldest = EntityUid.Invalid;
        foreach (var splat in _splatsOnTile)
        {
            if (TerminatingOrDeleted(splat.Owner))
                continue;

            count++;
            if (!oldest.IsValid() || splat.Owner.CompareTo(oldest) < 0)
                oldest = splat.Owner;
        }

        if (count >= MaxPerTile && oldest.IsValid())
            Del(oldest);
    }

    private readonly record struct Burst(TimeSpan Start, int Count);

    private readonly record struct PendingSplat(EntityUid Grid, Vector2i Tile, Angle Angle, bool Wall, Color Color, TimeSpan At);
}
