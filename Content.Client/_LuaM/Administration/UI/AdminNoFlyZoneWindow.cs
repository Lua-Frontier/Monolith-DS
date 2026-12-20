/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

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

public sealed partial class AdminNoFlyZoneWindow : FancyWindow
{
    private readonly MapScreen _map = new();
    private readonly OptionButton _zones = new() { HorizontalExpand = true };
    private readonly LineEdit _radius = new() { Text = "250", MinWidth = 68 };
    private readonly LineEdit _minutes = new() { Text = "30", MinWidth = 75 };
    private readonly LineEdit _color = new() { Text = "#FF4050", MinWidth = 106 };
    private readonly LineEdit _caption = new() { Text = Loc.GetString("no-fly-perimeter"), HorizontalExpand = true };
    private bool _editable = true;
    private readonly Label _position = new() { HorizontalExpand = true };
    private readonly Label _status = new();
    private readonly Button _save = new() { Disabled = true };
    private readonly Button _delete = new() { Text = Loc.GetString("admin-safe-zone-delete"), Disabled = true };
    private readonly IEntityManager _entities;
    private readonly Action<AdminNoFlyZoneChange> _send;
    private List<AdminNoFlyZoneEntry> _entries = new();
    private MapId _sector;
    private NetEntity? _selected;
    private bool _pending = true;

    public AdminNoFlyZoneWindow(IEntityManager entities, Action request, Action<AdminNoFlyZoneChange> send)
    {
        _entities = entities;
        _send = send;
        Title = Loc.GetString("admin-no-fly-zone-title");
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
        var settings = new BoxContainer { SeparationOverride = 6 };
        body.AddChild(settings);
        settings.AddChild(new Label { Text = Loc.GetString("admin-no-fly-caption") });
        settings.AddChild(_caption);
        settings.AddChild(new Label { Text = Loc.GetString("admin-no-fly-color") });
        settings.AddChild(_color);
        settings.AddChild(new Label { Text = Loc.GetString("admin-no-fly-minutes") });
        settings.AddChild(_minutes);
        var row = new BoxContainer { SeparationOverride = 6 };
        body.AddChild(row);
        row.AddChild(_position);
        row.AddChild(new Label { Text = Loc.GetString("admin-no-fly-zone-radius") });
        row.AddChild(_radius);
        row.AddChild(_save);
        row.AddChild(_delete);
        _save.OnPressed += _ => Submit(false);
        _delete.OnPressed += _ => Submit(true);
    }

    public void SetState(AdminNoFlyZoneState state)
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
            var name = entry.Caption ?? Loc.GetString(entry.Faction == NoFlyFaction.Tsf
                ? "admin-no-fly-tsf" : "admin-no-fly-vanguard");
            _zones.AddItem(name + " · " + Loc.GetString("admin-safe-zone-entry", ("index", i + 1),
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
            state.Failed ? "admin-safe-zone-failed" : "admin-no-fly-zone-help");
    }

    private void SelectZone(int id)
    {
        _zones.SelectId(id);
        _selected = null;
        _editable = id == 0 || _entries[id - 1].Faction == NoFlyFaction.Admin;
        _minutes.Editable = _caption.Editable = _color.Editable = _radius.Editable = _editable;
        _save.Visible = _editable;
        _status.Text = Loc.GetString(!_map.Visible ? "admin-safe-zone-unavailable" :
            _editable ? "admin-no-fly-zone-help" : "admin-no-fly-remove-only");
        if (id > 0)
        {
            var entry = _entries[id - 1];
            _selected = entry.Zone;
            _radius.Text = entry.Radius.ToString();
            var remaining = entry.EndsAt - IoCManager.Resolve<IGameTiming>().CurTime;
            _minutes.Text = Math.Max(1, Math.Ceiling(remaining.TotalMinutes)).ToString();
            _caption.Text = entry.Caption ?? Loc.GetString("no-fly-perimeter");
            _color.Text = entry.Color.ToHexNoAlpha();
            if (_map.Visible)
                _map.SetMap(_sector, entry.Center);
        }

        _save.Text = Loc.GetString(id == 0 ? "admin-safe-zone-create" : "admin-safe-zone-update");
    }

    private bool ValidateInputs(out int radius, out int minutes, out Color color)
    {
        var validRadius = int.TryParse(_radius.Text, out radius) &&
            radius is >= AdminNoFlyZoneChange.MinRadius and <= AdminNoFlyZoneChange.MaxRadius;
        var validTime = int.TryParse(_minutes.Text, out minutes) && minutes > 0;
        var validColor = Color.TryFromHex(_color.Text, out color);
        return _editable && validRadius && validTime && validColor && _color.Text.Length == 7 &&
            _color.Text.StartsWith('#') && AdminNoFlyZoneChange.ValidCaption(_caption.Text);
    }

    private void Submit(bool delete)
    {
        if (_pending || !delete && (!_map.Visible || _map.ZoneCenter.MapId != _sector))
            return;

        var valid = ValidateInputs(out var radius, out var minutes, out var color);
        if (delete ? _selected == null : !valid)
            return;

        _pending = true;
        _send(new AdminNoFlyZoneChange(_sector, _selected, _map.ZoneCenter.Position,
            radius, delete, minutes, delete ? string.Empty : _caption.Text, color));
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        var ready = !_pending && _map.Visible && _map.ZoneCenter.MapId == _sector;
        var valid = ValidateInputs(out var radius, out _, out var color);
        _map.SetZonePreview(ready && valid ? (NoFlyFaction.Admin, radius, color, _caption.Text) : null);
        _save.Disabled = !ready || !valid;
        _delete.Disabled = _pending || _selected == null;
        if (!_map.Visible)
            return;

        var center = _map.ZoneCenter.Position;
        _position.Text = Loc.GetString("no-fly-center", ("x", (int) center.X), ("y", (int) center.Y));
    }
}
