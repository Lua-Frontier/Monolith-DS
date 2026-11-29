using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server._LuaM.Performance;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class ChunkStatsCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;

    public string Command => "luam_chunkstats";
    public string Description => "Показывает чанки с наибольшим количеством сущностей или активных тел.";
    public string Help => "luam_chunkstats [top=15] [total|active]";

    private struct ChunkCounts
    {
        public int Total;
        public int Awake;
        public int Moving;
    }

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var top = 15;
        var mode = args.Length == 2 ? args[1] : "total";
        if (args.Length > 2 || args.Length > 0 && (!int.TryParse(args[0], out top) || top is < 1 or > 100)
            || mode is not ("total" or "active"))
        {
            shell.WriteError(Help);
            return;
        }

        var timer = Stopwatch.StartNew();
        var transform = _entities.System<SharedTransformSystem>();
        var bodies = _entities.GetEntityQuery<PhysicsComponent>();
        var grids = _entities.GetEntityQuery<MapGridComponent>();
        var chunks = new Dictionary<(EntityUid Root, Vector2i Index), ChunkCounts>();
        var frames = new Dictionary<EntityUid, (Matrix3x2 Inverse, float Span)>();

        var query = _entities.EntityQueryEnumerator<TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var xform, out var meta))
        {
            if ((meta.Flags & (MetaDataFlags.InContainer | MetaDataFlags.Detached)) != 0
                || meta.EntityLifeStage >= EntityLifeStage.Terminating
                || (xform.GridUid ?? xform.MapUid) is not { } root || uid == root)
                continue;

            if (!frames.TryGetValue(root, out var frame))
            {
                frame = (transform.GetInvWorldMatrix(root),
                    ChunkTeleportCommand.ChunkSpan(grids.CompOrNull(root)));
                frames.Add(root, frame);
            }

            var local = xform.ParentUid == root
                ? xform.LocalPosition
                : Vector2.Transform(transform.GetWorldPosition(xform), frame.Inverse);
            var index = (local / frame.Span).Floored();

            ref var counts = ref CollectionsMarshal.GetValueRefOrAddDefault(chunks, (root, index), out _);
            counts.Total++;
            if (xform.Anchored || !bodies.TryComp(uid, out var body) || !body.Awake || !body.CanCollide
                || body.BodyType == BodyType.Static)
                continue;

            counts.Awake++;
            if (body.LinearVelocity.LengthSquared() > 0.01f || MathF.Abs(body.AngularVelocity) > 0.1f)
                counts.Moving++;
        }

        var ranked = mode == "active"
            ? chunks.OrderByDescending(pair => pair.Value.Awake).ThenByDescending(pair => pair.Value.Moving)
                .ThenByDescending(pair => pair.Value.Total)
            : chunks.OrderByDescending(pair => pair.Value.Total).ThenByDescending(pair => pair.Value.Awake);

        var result = ranked.Take(top).ToArray();
        shell.WriteLine($"Чанков: {chunks.Count}, обход и сортировка: {timer.Elapsed.TotalMilliseconds:F1} мс.");
        foreach (var ((root, index), counts) in result)
        {
            var id = _entities.GetNetEntity(root);
            shell.WriteLine($"Всего {counts.Total}, активных {counts.Awake}, движутся {counts.Moving} | "
                + $"{_entities.ToPrettyString(root)} | luam_tpchunk {id} {index.X} {index.Y}");
        }
    }
}
