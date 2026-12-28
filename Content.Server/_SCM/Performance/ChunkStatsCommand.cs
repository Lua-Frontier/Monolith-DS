using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Content.Server.Administration;
using Content.Server.Cargo.Components; // SCM
using Content.Shared.Administration;
using Content.Shared.NPC;
using Content.Shared.Weapons.Ranged.Components; // SCM
using Robust.Shared.Console;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server._SCM.Performance;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class ChunkStatsCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;

    public string Command => "scm_chunkstats";
    public string Description => "Ищет чанки, которые нагружают сервер: что там лежит и куда телепортироваться.";
    public string Help => "scm_chunkstats [active|moving|npc|pile|total] [top=10]\n"
        + "scm_chunkstats tile <net-grid> <x> <y> - один тайл по локальным координатам грида\n" // SCM
        + "  active — не спящие физические тела (по умолчанию, главная нагрузка физики)\n"
        + "  moving — тела, которые сейчас движутся\n"
        + "  npc    — активные NPC (HTN-планировщик и поиск пути)\n"
        + "  pile   — самые большие кучи незакреплённых предметов на одном тайле\n"
        + "  total  — просто число сущностей (память и PVS, а не тики)";

    private enum Mode : byte
    {
        Active,
        Moving,
        Npc,
        Pile,
        Total,
    }

    private struct Counts
    {
        public int Total;
        public int Loose;
        public int Awake;
        public int Moving;
        public int Contacts;
        public int Npc;
    }

    private sealed class Chunk
    {
        public Counts Sum;
        public Vector2i HotTile;
        public int HotValue = -1;
        public int HotTotal;
        public readonly Dictionary<string, int> Protos = new();
    }

    private readonly record struct Frame(Matrix3x2 Inverse, float TileSize);

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var timer = Stopwatch.StartNew();
        var transform = _entities.System<SharedTransformSystem>();
        var bodies = _entities.GetEntityQuery<PhysicsComponent>();
        var grids = _entities.GetEntityQuery<MapGridComponent>();
        var npcs = _entities.GetEntityQuery<ActiveNPCComponent>();
        var frames = new Dictionary<EntityUid, Frame>();
        // SCM-start
        if (args.Length > 0 && args[0].Equals("tile", StringComparison.OrdinalIgnoreCase))
        {
            ReportTile();
            return;
        }

        if (!TryParseArgs(args, out var mode, out var top))
        {
            shell.WriteError(Help);
            return;
        }
        // SCM-end

        var tiles = new Dictionary<(EntityUid Root, Vector2i Tile), Counts>();
        var world = new Counts();

        // Первый проход: счётчики по тайлам. EntityQueryEnumerator пропускает паузнутые сущности,
        // поэтому слои планет, превью и прочие спящие карты в нагрузку не попадают.
        var query = _entities.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var xform, out var meta))
        {
            if (!TryGetTile(uid, xform, meta, out var root, out var tile))
                continue;

            ref var counts = ref CollectionsMarshal.GetValueRefOrAddDefault(tiles, (root, tile), out _);
            var entity = Classify(uid, xform);
            Add(ref counts, entity);
            Add(ref world, entity);
        }

        var chunks = new Dictionary<(EntityUid Root, Vector2i Index), Chunk>();
        foreach (var ((root, tile), counts) in tiles)
        {
            var index = ChunkOf(tile);
            if (!chunks.TryGetValue((root, index), out var chunk))
                chunks.Add((root, index), chunk = new Chunk());

            Add(ref chunk.Sum, counts);
            var value = Metric(counts, mode);
            if (value > chunk.HotValue || value == chunk.HotValue && counts.Total > chunk.HotTotal)
            {
                chunk.HotValue = value;
                chunk.HotTotal = counts.Total;
                chunk.HotTile = tile;
            }
        }

        var ranked = chunks
            .Where(pair => ChunkMetric(pair.Value, mode) > 0)
            .OrderByDescending(pair => ChunkMetric(pair.Value, mode))
            .ThenByDescending(pair => pair.Value.Sum.Awake)
            .ThenByDescending(pair => pair.Value.Sum.Total)
            .Take(top)
            .ToArray();

        // Второй проход только по выбранным чанкам: какие прототипы дают выбранную метрику.
        var selected = ranked.ToDictionary(pair => pair.Key, pair => pair.Value);
        var selectedRoots = selected.Keys.Select(key => key.Root).ToHashSet();
        query = _entities.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var xform, out var meta))
        {
            if ((xform.GridUid ?? xform.MapUid) is not { } owner || !selectedRoots.Contains(owner)
                || !TryGetTile(uid, xform, meta, out var root, out var tile)
                || !selected.TryGetValue((root, ChunkOf(tile)), out var chunk))
                continue;

            if (mode == Mode.Pile && tile != chunk.HotTile)
                continue;

            if (Metric(Classify(uid, xform), mode) == 0)
                continue;

            var proto = meta.EntityPrototype?.ID ?? "<без прототипа>";
            chunk.Protos[proto] = chunk.Protos.GetValueOrDefault(proto) + 1;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Режим {mode.ToString().ToLowerInvariant()}: {ModeTitle(mode)}. Чанк = {ChunkSize}×{ChunkSize} тайлов, "
            + "паузнутые карты не считаются.");
        sb.AppendLine($"Во всём мире: сущностей {world.Total}, не спят {world.Awake}, движутся {world.Moving}, "
            + $"NPC {world.Npc}. Чанков {chunks.Count}, проход {timer.Elapsed.TotalMilliseconds:F0} мс.");

        if (ranked.Length == 0)
        {
            sb.Append("Ничего не найдено.");
            shell.WriteLine(sb.ToString());
            return;
        }

        var worldValue = Metric(world, mode);
        if (worldValue > 0 && mode != Mode.Pile)
        {
            var shown = ranked.Sum(pair => ChunkMetric(pair.Value, mode));
            sb.AppendLine($"Показанные {ranked.Length} чанков — {100f * shown / worldValue:F0}% от «{ModeColumn(mode)}» во всём мире.");
        }

        for (var i = 0; i < ranked.Length; i++)
        {
            var ((root, index), chunk) = ranked[i];
            var sum = chunk.Sum;
            var frame = frames[root];
            var hotLocal = (chunk.HotTile + new Vector2(0.5f)) * frame.TileSize;
            var hotWorld = Vector2.Transform(hotLocal, transform.GetWorldMatrix(root));
            var inner = chunk.HotTile - index * ChunkSize;

            sb.AppendLine();
            sb.AppendLine($"#{i + 1}  {ModeColumn(mode)}: {ChunkMetric(chunk, mode)}   |   не спят {sum.Awake}, движутся {sum.Moving}, "
                + $"контактов {sum.Contacts}, NPC {sum.Npc}, всего {sum.Total}");
            sb.AppendLine($"    где: {DescribeRoot(root)}, мир ({hotWorld.X:F0}, {hotWorld.Y:F0})");
            sb.AppendLine($"    горячий тайл: {HotTileText(chunk, mode)}");
            sb.AppendLine($"    {(mode == Mode.Pile ? "в куче" : "что это")}: {TopProtos(chunk.Protos)}");
            sb.Append($"    scm_tpchunk {_entities.GetNetEntity(root)} {index.X} {index.Y} {inner.X} {inner.Y}");
        }

        shell.WriteLine(sb.ToString());

        // SCM-start
        void ReportTile()
        {
            if (args.Length != 4 || !NetEntity.TryParse(args[1], out var netGrid)
                || !int.TryParse(args[2], out var x) || !int.TryParse(args[3], out var y))
            {
                shell.WriteError(Help);
                return;
            }

            if (!_entities.TryGetEntity(netGrid, out var owner)
                || !grids.TryComp(owner.Value, out var grid)
                || !_entities.TryGetComponent<MetaDataComponent>(owner, out var gridMeta)
                || gridMeta.EntityPaused || gridMeta.EntityLifeStage >= EntityLifeStage.Terminating)
            {
                shell.WriteError("Укажите сетевой ID активного грида из scm_chunkstats.");
                return;
            }

            var target = new Vector2i(x, y);
            var lookup = _entities.System<EntityLookupSystem>();
            // Use the grid's local spatial index, including sleeping items. Reject adjacent origins below.
            var candidates = lookup.GetLocalEntitiesIntersecting(owner.Value, target, enlargement: 0f,
                flags: LookupFlags.Uncontained | LookupFlags.Approximate, gridComp: grid);
            var pallets = _entities.GetEntityQuery<CargoPalletComponent>();
            var ammo = _entities.GetEntityQuery<BallisticAmmoProviderComponent>();
            var guns = _entities.GetEntityQuery<GunComponent>();
            var protos = new Dictionary<string, int>();
            var counts = new Counts();
            var sell = 0;
            var buy = 0;
            var empty = 0;
            var loaded = 0;
            var infinite = 0;
            foreach (var uid in candidates)
            {
                if (!_entities.TryGetComponent<MetaDataComponent>(uid, out var meta) || meta.EntityPaused
                    || !_entities.TryGetComponent(uid, out TransformComponent? xform)
                    || !TryGetTile(uid, xform, meta, out var root, out var tile)
                    || root != owner.Value || tile != target)
                    continue;

                Add(ref counts, Classify(uid, xform));
                var proto = meta.EntityPrototype?.ID ?? "<без прототипа>";
                protos[proto] = protos.GetValueOrDefault(proto) + 1;
                if (xform.Anchored && pallets.TryComp(uid, out var pallet))
                {
                    if ((pallet.PalletType & BuySellType.Sell) != 0)
                        sell++;
                    if ((pallet.PalletType & BuySellType.Buy) != 0)
                        buy++;
                }

                if (!ammo.TryComp(uid, out var provider) || guns.HasComp(uid))
                    continue;

                if (provider.InfiniteUnspawned)
                    infinite++;
                else if (provider.UnspawnedCount > 0 || provider.Entities.Count > 0)
                    loaded++;
                else
                    empty++;
            }

            shell.WriteLine($"Грид {netGrid}, тайл ({x}, {y}). Всего {counts.Total}, незакреплённых {counts.Loose}, " +
                $"не спят {counts.Awake}, движутся {counts.Moving}, контактов {counts.Contacts}. Поиск {timer.Elapsed.TotalMilliseconds:F1} мс.\n" +
                $"Закреплённые паллеты: продажа {sell}, покупка {buy}. Прототипы: {TopProtos(protos)}.\n" +
                $"Коробки и магазины: пустых {empty}, с содержимым {loaded}, бесконечных {infinite}. " +
                "Оценка по счётчикам, включая гильзы, без расчёта цены. " +
                "Только объекты в пространственном индексе грида, без вложенных и приостановленных.");
        }
        // SCM-end

        bool TryGetTile(EntityUid uid, TransformComponent xform, MetaDataComponent meta, out EntityUid root, out Vector2i tile)
        {
            tile = default;
            root = default;
            if ((meta.Flags & (MetaDataFlags.InContainer | MetaDataFlags.Detached)) != 0
                || meta.EntityLifeStage >= EntityLifeStage.Terminating
                || (xform.GridUid ?? xform.MapUid) is not { } owner || uid == owner)
                return false;

            root = owner;
            if (!frames.TryGetValue(root, out var frame))
            {
                frame = new Frame(transform.GetInvWorldMatrix(root), grids.CompOrNull(root)?.TileSize ?? 1f);
                frames.Add(root, frame);
            }

            var local = xform.ParentUid == root
                ? xform.LocalPosition
                : Vector2.Transform(transform.GetWorldPosition(xform), frame.Inverse);
            tile = (local / frame.TileSize).Floored();
            return true;
        }

        Counts Classify(EntityUid uid, TransformComponent xform)
        {
            var counts = new Counts { Total = 1 };
            if (npcs.HasComp(uid))
                counts.Npc = 1;

            if (!xform.Anchored)
                counts.Loose = 1;

            if (xform.Anchored || !bodies.TryComp(uid, out var body) || !body.Awake || !body.CanCollide
                || body.BodyType == BodyType.Static)
                return counts;

            counts.Awake = 1;
            counts.Contacts = body.ContactCount;
            if (body.LinearVelocity.LengthSquared() > 0.01f || MathF.Abs(body.AngularVelocity) > 0.1f)
                counts.Moving = 1;
            return counts;
        }
    }

    private const int ChunkSize = MapGridComponent.DefaultChunkSize;

    private static bool TryParseArgs(string[] args, out Mode mode, out int top)
    {
        mode = Mode.Active;
        top = 10;
        if (args.Length > 2)
            return false;

        var seenMode = false;
        var seenTop = false;
        foreach (var arg in args)
        {
            if (int.TryParse(arg, out var number))
            {
                if (seenTop || number is < 1 or > 100)
                    return false;
                top = number;
                seenTop = true;
                continue;
            }

            if (seenMode || !Enum.TryParse(arg, true, out mode) || !Enum.IsDefined(mode))
                return false;
            seenMode = true;
        }

        return true;
    }

    private static Vector2i ChunkOf(Vector2i tile) =>
        new((int) Math.Floor(tile.X / (double) ChunkSize), (int) Math.Floor(tile.Y / (double) ChunkSize));

    private static void Add(ref Counts sum, Counts add)
    {
        sum.Total += add.Total;
        sum.Loose += add.Loose;
        sum.Awake += add.Awake;
        sum.Moving += add.Moving;
        sum.Contacts += add.Contacts;
        sum.Npc += add.Npc;
    }

    private static int Metric(Counts counts, Mode mode) => mode switch
    {
        Mode.Active => counts.Awake,
        Mode.Moving => counts.Moving,
        Mode.Npc => counts.Npc,
        Mode.Pile => counts.Loose,
        _ => counts.Total,
    };

    private static int ChunkMetric(Chunk chunk, Mode mode) =>
        mode == Mode.Pile ? chunk.HotValue : Metric(chunk.Sum, mode);

    private static string ModeTitle(Mode mode) => mode switch
    {
        Mode.Active => "не спящие физические тела — физика считает их каждый тик",
        Mode.Moving => "тела, которые сейчас движутся — физика, broadphase и сетевые обновления",
        Mode.Npc => "активные NPC — планировщик HTN и поиск пути",
        Mode.Pile => "кучи незакреплённых предметов на одном тайле — тяжелы для PVS и взаимодействий",
        _ => "число сущностей — память и PVS, на тики почти не влияет",
    };

    private static string ModeColumn(Mode mode) => mode switch
    {
        Mode.Active => "не спят",
        Mode.Moving => "движутся",
        Mode.Npc => "NPC",
        Mode.Pile => "в куче",
        _ => "сущностей",
    };

    private static string HotTileText(Chunk chunk, Mode mode)
    {
        var text = $"{chunk.HotTile.X}, {chunk.HotTile.Y}";
        return mode == Mode.Total
            ? $"{text} — {chunk.HotTotal} сущностей"
            : $"{text} — {ModeColumn(mode)} {chunk.HotValue} из {chunk.HotTotal} сущностей";
    }

    private static string TopProtos(Dictionary<string, int> protos)
    {
        if (protos.Count == 0)
            return "—";

        var total = protos.Values.Sum();
        var top = protos.OrderByDescending(pair => pair.Value).Take(5).ToArray();
        var text = string.Join(", ", top.Select(pair => $"{pair.Key} ×{pair.Value}"));
        var rest = total - top.Sum(pair => pair.Value);
        return rest > 0 ? $"{text}, прочие ×{rest}" : text;
    }

    private string DescribeRoot(EntityUid root)
    {
        var name = _entities.GetComponent<MetaDataComponent>(root).EntityName;
        var id = _entities.GetNetEntity(root);
        if (_entities.HasComponent<MapComponent>(root))
        {
            return _entities.HasComponent<MapGridComponent>(root)
                ? $"поверхность карты {name} ({id})"
                : $"космос карты {name} ({id})";
        }

        var map = _entities.GetComponent<TransformComponent>(root).MapUid is { } mapUid
            ? _entities.GetComponent<MetaDataComponent>(mapUid).EntityName
            : "?";
        return $"грид {name} ({id}) на карте {map}";
    }
}
