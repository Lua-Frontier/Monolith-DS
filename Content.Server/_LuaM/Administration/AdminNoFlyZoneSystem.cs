/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server._LuaM.Shuttles;
using Robust.Shared.Timing;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.GameTicking;
using Content.Shared._LuaM.Administration;
using Content.Shared._LuaM.Shuttles;
using Content.Shared.Administration;
using Content.Shared.Database;
using Robust.Server.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server._LuaM.Administration;

public sealed partial class AdminNoFlyZoneSystem : EntitySystem
{
    private const string Marker = "LuaMNoFlyZone";

    [Dependency] private NoFlyZoneSystem _zones = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private PvsOverrideSystem _pvs = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<AdminNoFlyZoneRequest>(OnRequest);
        SubscribeNetworkEvent<AdminNoFlyZoneChange>(OnChange);
    }

    private void OnRequest(AdminNoFlyZoneRequest ev, EntitySessionEventArgs args)
    {
        if (_admins.HasAdminFlag(args.SenderSession, AdminFlags.Admin))
            SendState(args.SenderSession);
    }

    private void OnChange(AdminNoFlyZoneChange ev, EntitySessionEventArgs args)
    {
        var player = args.SenderSession;
        if (!_admins.HasAdminFlag(player, AdminFlags.Admin))
            return;

        NetEntity? selected = null;
        var success = ev.Map == _ticker.DefaultMap && TryApply(player.Name, ev, out selected);
        SendState(player, selected, !success);
    }

    internal bool TryApply(string adminName, AdminNoFlyZoneChange ev, out NetEntity? selected)
    {
        selected = null;
        if (ev.Map == MapId.Nullspace ||
            !_maps.TryGetMap(ev.Map, out var map) ||
            !ev.Delete && (!float.IsFinite(ev.Center.LengthSquared()) || ev.Minutes <= 0 ||
            !AdminNoFlyZoneChange.ValidCaption(ev.Caption) ||
            ev.Radius is < AdminNoFlyZoneChange.MinRadius or > AdminNoFlyZoneChange.MaxRadius))
            return false;

        EntityUid uid;
        var coords = new EntityCoordinates(map.Value, ev.Center);
        if (ev.Zone is { } zone)
        {
            if (!TryGetEntity(zone, out var existing) || TerminatingOrDeleted(existing) ||
                MetaData(existing.Value).EntityPrototype?.ID != Marker ||
                Transform(existing.Value).MapID != ev.Map || !HasComp<MapRadiusIndicatorComponent>(existing.Value) ||
                !TryComp<NoFlyZoneComponent>(existing.Value, out var current) || current.EndsAt <= _timing.CurTime)
                return false;

            uid = existing.Value;
            if (ev.Delete)
            {
                if (!_zones.Cancel(uid, current))
                    return false;

                _logs.Add(LogType.Action, LogImpact.Medium,
                    $"{adminName} removed no-fly zone {ToPrettyString(uid)} at {_transform.GetMapCoordinates(uid)}");
                return true;
            }

            if (current.Faction != NoFlyFaction.Admin)
                return false;

            _transform.SetCoordinates(uid, coords);
        }
        else
        {
            if (ev.Delete)
                return false;

            uid = Spawn(Marker, coords);
            _pvs.AddGlobalOverride(uid);
        }

        var marker = Comp<NoFlyZoneComponent>(uid);
        marker.Faction = NoFlyFaction.Admin;
        marker.Caption = ev.Caption.Trim();
        marker.EndsAt = _timing.CurTime + TimeSpan.FromMinutes(ev.Minutes);
        Dirty(uid, marker);
        var circle = Comp<MapRadiusIndicatorComponent>(uid);
        circle.Color = ev.Color.WithAlpha(1f);
        circle.Center = ev.Center;
        circle.Radius = ev.Radius;
        Dirty(uid, circle);
        _zones.AnnounceCustom(marker.Caption, ev.Center, ev.Minutes, ev.Radius);
        _logs.Add(LogType.Action, LogImpact.Medium,
            $"{adminName} set no-fly zone {ToPrettyString(uid)} at {ev.Center} with radius {ev.Radius} m for {ev.Minutes} min ({marker.Caption})");
        selected = GetNetEntity(uid);
        return true;
    }

    private void SendState(ICommonSession player, NetEntity? selected = null, bool failed = false)
    {
        var map = _ticker.DefaultMap;
        var entries = new List<AdminNoFlyZoneEntry>();
        var query = EntityQueryEnumerator<NoFlyZoneComponent, MapRadiusIndicatorComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var marker, out var circle, out var xform))
        {
            if (marker.EndsAt > _timing.CurTime && xform.MapID == map && MetaData(uid).EntityPrototype?.ID == Marker)
                entries.Add(new(GetNetEntity(uid), circle.Center ?? _transform.GetWorldPosition(xform), (int) circle.Radius,
                    marker.Faction, marker.Caption, circle.Color, marker.EndsAt));
        }

        RaiseNetworkEvent(new AdminNoFlyZoneState(map, entries, selected, failed), player);
    }
}
