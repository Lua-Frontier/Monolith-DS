using System.Numerics;
using Content.Client.Shuttles.UI;
using Content.Client.UserInterface.Controls;
using Content.Shared._LuaM.Administration;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Administration.UI;

public sealed partial class AdminSafeZoneWindow : FancyWindow
{
    private readonly MapScreen _map = new();
    private readonly OptionButton _zones = new() { HorizontalExpand = true };
    private readonly LineEdit _radius = new() { Text = "250", MinWidth = 68 };
    private readonly Label _position = new() { HorizontalExpand = true };
    private readonly Label _status = new();
    private readonly Button _save = new() { Disabled = true };
    private readonly Button _delete = new() { Text = Loc.GetString("admin-safe-zone-delete"), Disabled = true };
    private readonly IEntityManager _entities;
    private readonly Action<AdminSafeZoneChange> _send;
    private List<AdminSafeZoneEntry> _entries = new();
    private MapId _sector;
    private NetEntity? _selected;
    private bool _pending = true;

    public AdminSafeZoneWindow(IEntityManager entities, Action request, Action<AdminSafeZoneChange> send)
    {
        _entities = entities;
        _send = send;
        Title = Loc.GetString("admin-safe-zone-title");
        MinSize = new Vector2(700, 540);
        var body = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 6 };
        ContentsContainer.AddChild(body);
        var top = new BoxContainer { SeparationOverride = 6 };
        body.AddChild(top);
        top.AddChild(_zones);
        var refresh = new Button { Text = Loc.GetString("admin-safe-zone-refresh") };
        top.AddChild(refresh);
        refresh.OnPressed += _ => request();
        _zones.OnItemSelected += args => SelectZone(args.Id);
        body.AddChild(_map);
        body.AddChild(_status);
        var row = new BoxContainer { SeparationOverride = 6 };
        body.AddChild(row);
        row.AddChild(_position);
        row.AddChild(new Label { Text = Loc.GetString("admin-safe-zone-radius") });
        row.AddChild(_radius);
        row.AddChild(_save);
        row.AddChild(_delete);
        _save.OnPressed += _ => Submit(false);
        _delete.OnPressed += _ => Submit(true);
    }

    public void SetState(AdminSafeZoneState state)
    {
        _pending = false;
        _sector = state.Map;
        _entries = state.Zones;
        _zones.Clear();
        _zones.AddItem(Loc.GetString("admin-safe-zone-new"), 0);
        var selected = 0;
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            _zones.AddItem(Loc.GetString("admin-safe-zone-entry", ("index", i + 1),
                ("x", (int) entry.Center.X), ("y", (int) entry.Center.Y), ("radius", entry.Radius)), i + 1);
            if (entry.Zone == state.Selected)
                selected = i + 1;
        }

        if (!_map.Visible || _map.ZoneCenter.MapId != _sector)
        {
            _map.Visible = false;
            var query = _entities.EntityQueryEnumerator<SectorLandmarkComponent, MapGridComponent, TransformComponent>();
            while (query.MoveNext(out var grid, out _, out _, out var xform))
            {
                if (xform.MapID != _sector || _sector == MapId.Nullspace)
                    continue;

                _map.SetupZoneMap(null, grid, new MapCoordinates(Vector2.Zero, _sector));
                break;
            }
        }

        SelectZone(selected);
        _status.Text = Loc.GetString(!_map.Visible ? "admin-safe-zone-unavailable" :
            state.Failed ? "admin-safe-zone-failed" : "admin-safe-zone-help");
    }

    private void SelectZone(int id)
    {
        _zones.SelectId(id);
        _selected = null;
        if (id > 0)
        {
            var entry = _entries[id - 1];
            _selected = entry.Zone;
            _radius.Text = entry.Radius.ToString();
            _map.SetMap(_sector, entry.Center);
        }

        _save.Text = Loc.GetString(id == 0 ? "admin-safe-zone-create" : "admin-safe-zone-update");
    }

    private bool ValidRadius(out int value) => int.TryParse(_radius.Text, out value)
        && value is >= AdminSafeZoneChange.MinRadius and <= AdminSafeZoneChange.MaxRadius;

    private void Submit(bool delete)
    {
        if (_pending || !_map.Visible || _map.ZoneCenter.MapId != _sector)
            return;

        if (delete && _selected == null || !ValidRadius(out var radius) && !delete)
            return;

        _pending = true;
        _send(new AdminSafeZoneChange(_sector, _selected, _map.ZoneCenter.Position,
            delete ? AdminSafeZoneChange.MinRadius : radius, delete));
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        var ready = !_pending && _map.Visible && _map.ZoneCenter.MapId == _sector;
        var valid = ValidRadius(out var radius);
        _map.SetSafeZonePreview(ready && valid ? radius : null);
        _save.Disabled = !ready || !valid;
        _delete.Disabled = !ready || _selected == null;
        if (!_map.Visible)
            return;

        var center = _map.ZoneCenter.Position;
        _position.Text = Loc.GetString("no-fly-center", ("x", (int) center.X), ("y", (int) center.Y));
    }
}
