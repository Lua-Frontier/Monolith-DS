using Content.Server.Administration.Logs;
using Content.Shared.Database;
using Robust.Shared.Map;
using Robust.Shared.Map.Components; // SCM
using Robust.Shared.Placement;
using Robust.Shared.Player;

namespace Content.Server.Placement;

public sealed partial class PlacementLoggerSystem : EntitySystem
{
    [Dependency] private IAdminLogManager _adminLogger = default!;
    [Dependency] private ITileDefinitionManager _tileDefinitionManager = default!;
    [Dependency] private SharedMapSystem _maps = default!; // SCM
    [Dependency] private ISharedPlayerManager _player = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlacementEntityEvent>(OnEntityPlacement);
        SubscribeLocalEvent<PlacementTileEvent>(OnTilePlacement);
    }

    private void OnEntityPlacement(PlacementEntityEvent ev)
    {
        _player.TryGetSessionById(ev.PlacerNetUserId, out var actor);
        var actorEntity = actor?.AttachedEntity;

        var logType = ev.PlacementEventAction switch
        {
            PlacementEventAction.Create => LogType.EntitySpawn,
            PlacementEventAction.Erase => LogType.EntityDelete,
            _ => LogType.Action
        };

        // SCM-start
        var action = ev.PlacementEventAction.ToString().ToLowerInvariant();
        foreach (var (entity, coordinates) in ev.Entities)
        {
            if (actorEntity != null)
                _adminLogger.Add(logType, LogImpact.High,
                    $"{ToPrettyString(actorEntity.Value):actor} used placement system to {action} {ToPrettyString(entity):subject} at {coordinates}");
            else if (actor != null)
                _adminLogger.Add(logType, LogImpact.High,
                    $"{actor:actor} used placement system to {action} {ToPrettyString(entity):subject} at {coordinates}");
            else
                _adminLogger.Add(logType, LogImpact.High,
                    $"Placement system {action}d {ToPrettyString(entity):subject} at {coordinates}");
        }
        // SCM-end
    }

    private void OnTilePlacement(PlacementTileEvent ev)
    {
        _player.TryGetSessionById(ev.PlacerNetUserId, out var actor);
        var actorEntity = actor?.AttachedEntity;

        // SCM-start
        var tile = _tileDefinitionManager[ev.Tile.TypeId].Name;
        foreach (var (gridId, _, indices) in ev.Grids)
        {
            TryComp<MapGridComponent>(gridId, out var grid);
            foreach (var index in indices)
            {
                object location = grid == null
                    ? $"grid {gridId}, tile {index}"
                    : _maps.GridTileToLocal(gridId, grid, index);
                if (actorEntity != null)
                    _adminLogger.Add(LogType.Tile, LogImpact.High,
                        $"{ToPrettyString(actorEntity.Value):actor} used placement system to set tile {tile} at {location:coordinates}");
                else if (actor != null)
                    _adminLogger.Add(LogType.Tile, LogImpact.High,
                        $"{actor:actor} used placement system to set tile {tile} at {location:coordinates}");
                else
                    _adminLogger.Add(LogType.Tile, LogImpact.High,
                        $"Placement system set tile {tile} at {location:coordinates}");
            }
        }
        // SCM-end
    }
}
