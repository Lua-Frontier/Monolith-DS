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
    public string Description => "Телепортирует вас в центр чанка карты или грида.";
    public string Help => "luam_tpchunk <net-id карты или грида> <чанк X> <чанк Y>";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 3 || !NetEntity.TryParse(args[0], out var netRoot)
            || !int.TryParse(args[1], out var x) || !int.TryParse(args[2], out var y))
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

        var center = (new Vector2(x, y) + new Vector2(0.5f)) * ChunkSpan(grid);
        _entities.System<SharedTransformSystem>().SetCoordinates(player, new EntityCoordinates(root.Value, center));
        shell.WriteLine($"Чанк ({x}, {y}) на {_entities.ToPrettyString(root.Value)}.");
    }

    internal static float ChunkSpan(MapGridComponent? grid) =>
        MapGridComponent.DefaultChunkSize * (grid?.TileSize ?? 1f);
}
