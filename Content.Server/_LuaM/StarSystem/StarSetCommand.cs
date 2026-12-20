/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Linq;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server._FarHorizons.StarSystem;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Robust.Shared.Console;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._LuaM.StarSystem;

/// <summary>Lists stellar variants or selects one live without recreating a sector.</summary>
[AdminCommand(AdminFlags.Debug)]
public sealed partial class StarSetCommand : LocalizedEntityCommands
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private StarSystemMapSystem _stars = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    public override string Command => "starset";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var maps = new List<(EntityUid Uid, StarSystemMapComponent Star, MapId Id)>();
        var query = EntityManager.EntityQueryEnumerator<StarSystemMapComponent, MapComponent>();
        while (query.MoveNext(out var uid, out var starMap, out var map))
        {
            if (starMap.System != null && starMap.StarSystem != null)
                maps.Add((uid, starMap, map.MapId));
        }

        if (args.Length == 0)
        {
            shell.WriteLine(Help);
            foreach (var prototype in _prototypes.EnumeratePrototypes<StarTypePrototype>().OrderBy(p => p.ID))
                shell.WriteLine($"  {prototype.ID}: {prototype.Name}");
            PrintMaps(shell, maps);
            return;
        }
        if (args.Length > 2 || !_prototypes.TryIndex<StarTypePrototype>(args[0], out var selected))
        {
            shell.WriteError(Help);
            return;
        }

        var candidates = maps;
        if (args.Length == 2)
        {
            if (!int.TryParse(args[1], out var id))
            {
                shell.WriteError(Help);
                return;
            }
            candidates = maps.Where(map => map.Id == new MapId(id)).ToList();
        }
        else if (shell.Player?.AttachedEntity is { } player &&
                 EntityManager.TryGetComponent<TransformComponent>(player, out var transform) &&
                 maps.Any(map => map.Uid == transform.MapUid))
        {
            candidates = maps.Where(map => map.Uid == transform.MapUid).ToList();
        }

        if (candidates.Count != 1)
        {
            shell.WriteError(Loc.GetString("cmd-starset-choose-map"));
            PrintMaps(shell, maps);
            return;
        }

        var target = candidates[0];
        if (!_stars.SetStar((target.Uid, target.Star), selected.ID))
        {
            shell.WriteError(Loc.GetString("cmd-starset-failed"));
            return;
        }
        _adminLog.Add(LogType.Action, LogImpact.Low,
            $"{shell.Player?.Name ?? "Server"} set the star on map {target.Id} to {selected.ID}");
        shell.WriteLine(Loc.GetString("cmd-starset-done", ("name", selected.Name), ("map", target.Id.ToString())));
    }

    private void PrintMaps(IConsoleShell shell,
        List<(EntityUid Uid, StarSystemMapComponent Star, MapId Id)> maps)
    {
        shell.WriteLine(Loc.GetString("cmd-starset-maps"));
        foreach (var map in maps)
            shell.WriteLine($"  {map.Id}: {map.Star.StarSystem?.Star.Name}");
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1
            ? CompletionResult.FromHintOptions(_prototypes.EnumeratePrototypes<StarTypePrototype>()
                .Select(p => p.ID).OrderBy(id => id).ToArray(), Loc.GetString("cmd-starset-hint"))
            : CompletionResult.Empty;
    }
}
