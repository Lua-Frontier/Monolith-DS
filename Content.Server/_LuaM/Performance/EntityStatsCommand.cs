/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using System.Text;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.Map.Components;

namespace Content.Server._LuaM.Performance;

[AdminCommand(AdminFlags.Debug)]
public sealed partial class EntityStatsCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private ILogManager _log = default!;

    public string Command => "luam_entstats";
    public string Description => "Сколько сущностей по прототипам, картам и гридам; пишет и в серверный лог.";
    public string Help => "luam_entstats [top=30]";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        var top = 30;
        if (args.Length > 0 && (!int.TryParse(args[0], out top) || top <= 0))
        {
            shell.WriteError(Help);
            return;
        }

        var byProto = new Dictionary<string, int>();
        var byMap = new Dictionary<EntityUid, int>();
        var byGrid = new Dictionary<EntityUid, int>();
        var total = 0;
        var nullspace = 0;
        var paused = 0;
        var noProto = new Dictionary<string, int>();
        var noProtoKinds = new Dictionary<(long, int, bool), string>();
        var names = new List<string>();

        var query = _entManager.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var meta, out var xform))
        {
            total++;
            var proto = meta.EntityPrototype?.ID ?? "<no prototype>";
            byProto[proto] = byProto.GetValueOrDefault(proto) + 1;

            if (meta.EntityPrototype == null)
            {
                var kind = DescribeNoProto(uid, xform, noProtoKinds, names);
                noProto[kind] = noProto.GetValueOrDefault(kind) + 1;
            }

            if (meta.EntityPaused)
                paused++;

            if (xform.MapUid is { } map)
                byMap[map] = byMap.GetValueOrDefault(map) + 1;
            else
                nullspace++;

            if (xform.GridUid is { } grid)
                byGrid[grid] = byGrid.GetValueOrDefault(grid) + 1;
        }

        var grids = 0;
        var gridQuery = _entManager.AllEntityQueryEnumerator<MapGridComponent>();
        while (gridQuery.MoveNext(out _, out _))
            grids++;

        var sb = new StringBuilder();
        sb.Append($"Entities {total}, paused {paused}, nullspace {nullspace}, maps {byMap.Count}, grids {grids}, heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");

        sb.Append("\nBy map:");
        foreach (var (uid, count) in byMap.OrderByDescending(p => p.Value).Take(top))
            sb.Append($"\n  {count,8}  {_entManager.ToPrettyString(uid)}{(_entManager.GetComponent<MetaDataComponent>(uid).EntityPaused ? " [paused]" : "")}");

        sb.Append("\nBy grid:");
        foreach (var (uid, count) in byGrid.OrderByDescending(p => p.Value).Take(top))
            sb.Append($"\n  {count,8}  {_entManager.ToPrettyString(uid)} map {_entManager.GetComponent<TransformComponent>(uid).MapID}");

        sb.Append("\nBy prototype:");
        foreach (var (proto, count) in byProto.OrderByDescending(p => p.Value).Take(top))
            sb.Append($"\n  {count,8}  {proto}");

        sb.Append("\n<no prototype> by components:");
        foreach (var (kind, count) in noProto.OrderByDescending(p => p.Value).Take(top))
            sb.Append($"\n  {count,8}  {kind}");

        var text = sb.ToString();
        shell.WriteLine(text);
        _log.GetSawmill("luam.entstats").Info(text);
    }

    private string DescribeNoProto(EntityUid uid, TransformComponent xform, Dictionary<(long, int, bool), string> cache, List<string> names)
    {
        var sum = 0L;
        var count = 0;
        foreach (var comp in _entManager.GetComponents(uid))
        {
            if (comp is MetaDataComponent or TransformComponent)
                continue;

            sum += comp.GetType().GetHashCode();
            count++;
        }

        // -- Описание собирается один раз на набор компонентов: таких сущностей на проде десятки тысяч
        var key = (sum, count, xform.MapUid == null);
        if (cache.TryGetValue(key, out var kind))
            return kind;

        names.Clear();
        foreach (var comp in _entManager.GetComponents(uid))
        {
            if (comp is MetaDataComponent or TransformComponent)
                continue;

            names.Add(_entManager.ComponentFactory.GetComponentName(comp.GetType()));
        }

        names.Sort(StringComparer.Ordinal);
        kind = names.Count == 0 ? "(no components)" : string.Join(", ", names);
        if (key.Item3)
            kind += " [nullspace]";
        cache[key] = kind;
        return kind;
    }
}
