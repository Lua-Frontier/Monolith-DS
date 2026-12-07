using System.Numerics;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._LuaM.Performance;

[AdminCommand(AdminFlags.Admin)]
public sealed partial class ChunkTeleportCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;

    public string Command => "luam_tpchunk";
    public string Description => "Телепортирует вас в чанк карты или грида: в центр или на тайл внутри него.";
    public string Help => "luam_tpchunk <net-id карты или грида> <чанк X> <чанк Y> [тайл X] [тайл Y]\n"
        + "  тайл — 0..15 внутри чанка, его печатает luam_chunkstats; без него — центр чанка.";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var inner = new Vector2(MapGridComponent.DefaultChunkSize / 2f);
        if (args.Length is not (3 or 5) || !NetEntity.TryParse(args[0], out var netRoot)
            || !int.TryParse(args[1], out var x) || !int.TryParse(args[2], out var y)
            || args.Length == 5 && !TryParseInner(args[3], args[4], out inner))
        {
            shell.WriteError(Help);
            return;
        }

        if (shell.Player is not { Status: SessionStatus.InGame, AttachedEntity: { Valid: true } player })
        {
            shell.WriteError("Для телепорта нужен персонаж или призрак в игре.");
            return;
        }

        if (!_entities.TryGetEntity(netRoot, out var root)
            || !_entities.TryGetComponent<MetaDataComponent>(root, out var meta)
            || meta.EntityLifeStage >= EntityLifeStage.Terminating
            || !_entities.TryGetComponent<TransformComponent>(root, out var transform)
            || transform.MapUid == null)
        {
            shell.WriteError("Карта или грид больше не существуют в мире.");
            return;
        }

        if (!_entities.TryGetComponent<MapGridComponent>(root, out var grid)
            && !_entities.HasComponent<MapComponent>(root))
        {
            shell.WriteError("Укажи сетевой ID карты или грида из вывода luam_chunkstats.");
            return;
        }

        var tileSize = grid?.TileSize ?? 1f;
        var target = (new Vector2(x, y) * MapGridComponent.DefaultChunkSize + inner) * tileSize;
        _entities.System<SharedTransformSystem>().SetCoordinates(player, new EntityCoordinates(root.Value, target));
        shell.WriteLine($"Чанк ({x}, {y}), тайл ({MathF.Floor(target.X / tileSize)}, {MathF.Floor(target.Y / tileSize)}) "
            + $"на {_entities.ToPrettyString(root.Value)}.");
    }

    private static bool TryParseInner(string xArg, string yArg, out Vector2 inner)
    {
        inner = default;
        if (!int.TryParse(xArg, out var x) || !int.TryParse(yArg, out var y)
            || x is < 0 or >= MapGridComponent.DefaultChunkSize || y is < 0 or >= MapGridComponent.DefaultChunkSize)
            return false;

        inner = new Vector2(x + 0.5f, y + 0.5f);
        return true;
    }
}
