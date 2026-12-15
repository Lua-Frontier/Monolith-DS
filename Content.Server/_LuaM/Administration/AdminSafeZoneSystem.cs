using System.Numerics;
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

public sealed partial class AdminSafeZoneSystem : EntitySystem
{
    private const string Marker = "LuaMAdminSafeZone";

    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private PvsOverrideSystem _pvs = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<AdminSafeZoneRequest>(OnRequest);
        SubscribeNetworkEvent<AdminSafeZoneChange>(OnChange);
    }

    private void OnRequest(AdminSafeZoneRequest ev, EntitySessionEventArgs args)
    {
        if (_admins.HasAdminFlag(args.SenderSession, AdminFlags.Admin))
            SendState(args.SenderSession);
    }

    private void OnChange(AdminSafeZoneChange ev, EntitySessionEventArgs args)
    {
        var player = args.SenderSession;
        if (!_admins.HasAdminFlag(player, AdminFlags.Admin))
            return;

        NetEntity? selected = null;
        var success = ev.Map == _ticker.DefaultMap && TryApply(player.Name, ev, out selected);
        SendState(player, selected, !success);
    }

    internal bool TryApply(string adminName, AdminSafeZoneChange ev, out NetEntity? selected)
    {
        selected = null;
        if (ev.Map == MapId.Nullspace ||
            !_maps.TryGetMap(ev.Map, out var map) ||
            !float.IsFinite(ev.Center.LengthSquared()) ||
            ev.Radius is < AdminSafeZoneChange.MinRadius or > AdminSafeZoneChange.MaxRadius)
            return false;

        EntityUid uid;
        var coords = new EntityCoordinates(map.Value, ev.Center);
        if (ev.Zone is { } zone)
        {
            // The station uses the same ring style. Only standalone admin markers can be edited.
            if (!TryGetEntity(zone, out var existing) || TerminatingOrDeleted(existing) ||
                MetaData(existing.Value).EntityPrototype?.ID != Marker ||
                Transform(existing.Value).MapID != ev.Map || !HasComp<MapRadiusIndicatorComponent>(existing.Value))
                return false;

            uid = existing.Value;
            if (ev.Delete)
            {
                _logs.Add(LogType.Action, LogImpact.Medium,
                    $"{adminName} removed safe zone {ToPrettyString(uid)} at {_transform.GetMapCoordinates(uid)}");
                Del(uid);
                return true;
            }

            _transform.SetCoordinates(uid, coords);
        }
        else
        {
            if (ev.Delete)
                return false;

            uid = Spawn(Marker, coords);
            _pvs.AddGlobalOverride(uid);
        }

        var circle = Comp<MapRadiusIndicatorComponent>(uid);
        circle.Center = ev.Center;
        circle.Radius = ev.Radius;
        Dirty(uid, circle);
        _logs.Add(LogType.Action, LogImpact.Medium,
            $"{adminName} set safe zone {ToPrettyString(uid)} at {ev.Center} with radius {ev.Radius} m");
        selected = GetNetEntity(uid);
        return true;
    }

    private void SendState(ICommonSession player, NetEntity? selected = null, bool failed = false)
    {
        var map = _ticker.DefaultMap;
        var entries = new List<AdminSafeZoneEntry>();
        var query = EntityQueryEnumerator<MapRadiusIndicatorComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var circle, out var xform))
        {
            if (xform.MapID == map && MetaData(uid).EntityPrototype?.ID == Marker)
                entries.Add(new(GetNetEntity(uid), circle.Center ?? _transform.GetWorldPosition(xform), (int) circle.Radius));
        }

        RaiseNetworkEvent(new AdminSafeZoneState(map, entries, selected, failed), player);
    }
}
