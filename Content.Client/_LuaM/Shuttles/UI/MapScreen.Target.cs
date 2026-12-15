using System.Numerics;
using Content.Client.Stylesheets;
using Content.Shared.Shuttles.UI.MapObjects;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Map.Components;

namespace Content.Client.Shuttles.UI;

// LuaM: the object picked on the sector map is shown in the right column with its buttons:
// the autopilot flies up to it once, following keeps flying after it.
public sealed partial class MapScreen
{
    // -- how far from the hulls the autopilot stops, like the server's following
    private const float ObjectStopGap = 50f;

    private Button _objectAutopilotButton = default!;
    private Button _objectFollowButton = default!;
    private Button _objectDismissButton = default!;
    private EntityUid? _following;

    private void InitializeMapTargetBlock()
    {
        _objectAutopilotButton = new Button
        {
            Text = Loc.GetString("shuttle-map-info-autopilot").ToUpperInvariant(),
            HorizontalExpand = true,
            StyleClasses = { ConsoleStyles.Stick, ConsoleStyles.Green },
        };
        _objectFollowButton = new Button
        {
            Text = Loc.GetString("shuttle-console-target-follow").ToUpperInvariant(),
            ToggleMode = true,
            HorizontalExpand = true,
            StyleClasses = { ConsoleStyles.StickToggle, ConsoleStyles.Green },
        };
        var dismiss = _objectDismissButton = new Button
        {
            Text = "×",
            MinWidth = 26,
            ToolTip = Loc.GetString("shuttle-console-target-dismiss"),
            StyleClasses = { ConsoleStyles.Thin },
            TextAlign = Label.AlignMode.Center,
        };
        MapTargetBlock.Buttons.AddChild(_objectAutopilotButton);
        MapTargetBlock.Buttons.AddChild(_objectFollowButton);
        MapTargetBlock.Buttons.AddChild(dismiss);

        _objectAutopilotButton.OnPressed += _ => AutopilotToSelected();
        _objectFollowButton.OnPressed += _ =>
        {
            _objectFollowButton.Pressed = _following != null && _following == MapTargetBlock.Entity;
            if (MapTargetBlock.Entity is { } grid && MapRadar.InfoCanAutopilot && MapRadar.InfoPlanet == null)
                OnRadarFollow?.Invoke(_entManager.GetNetEntity(grid));
        };
        dismiss.OnPressed += _ => MapRadar.ClearInfo();
        UpdateMapTargetButtons();
    }

    public void SetFollowing(EntityUid? following)
    {
        _following = following;
        _objectFollowButton.Pressed = following != null && following == MapTargetBlock.Entity;
    }

    private void UpdateMapTargetBlock()
    {
        var previous = MapTargetBlock.Entity;
        MapTargetBlock.Show(MapRadar.InfoPanel);
        if (MapTargetBlock.Entity != previous)
            UpdateMapTargetButtons();

        // -- выбор общий с NAV: сообщаем, если пилот выбрал другое
        if (MapRadar.InfoTarget != _syncedSelection)
        {
            _syncedSelection = MapRadar.InfoTarget;
            OnSelectionChanged?.Invoke(_syncedSelection);
        }
    }

    private EntityUid? _syncedSelection;

    public event Action<EntityUid?>? OnSelectionChanged;

    public bool HasSelection => MapRadar.InfoTarget != null;

    public Func<NetEntity, List<Content.Shared.Shuttles.BUIStates.DockingPortState>?>? DockSource
    {
        set => MapRadar.DockSource = value;
    }

    // -- выбор пришёл с NAV
    public void SelectEntity(EntityUid? entity)
    {
        _syncedSelection = entity;
        if (entity == MapRadar.InfoTarget)
            return;

        if (entity is not { } uid || !_entManager.EntityExists(uid))
        {
            MapRadar.ClearInfo();
            return;
        }

        foreach (var objects in _mapObjects.Values)
        {
            foreach (var mapObject in objects)
            {
                if (mapObject is not GridMapObject grid || grid.Entity != uid)
                    continue;

                MapRadar.SelectMapObject(mapObject);
                MapRadar.SelectInfo(uid, mapObject.Name, GetMapObjectKind(mapObject), GetMapObjectColor(mapObject));
                return;
            }
        }

        var kind = MapGlyphs.Classify(_entManager, uid, _shuttleEntity, false);
        var name = _entManager.GetComponent<MetaDataComponent>(uid).EntityName;
        MapRadar.SelectInfo(uid, name, kind, MapGlyphs.KindColor(kind, name) ?? _shuttles.GetIFFColor(uid));
    }

    private void UpdateMapTargetButtons()
    {
        var target = MapTargetBlock.Entity;
        var planet = MapRadar.InfoPlanet != null;
        _objectFollowButton.Pressed = _following != null && _following == target;
        _objectAutopilotButton.Disabled = target == null || !MapRadar.InfoCanAutopilot;
        _objectFollowButton.Disabled = target == null || planet || !MapRadar.InfoCanAutopilot;
        _objectDismissButton.Disabled = target == null;
    }

    // -- the NAV autopilot block's "object" source lands here too: the picked object, else the map marker
    public void AutopilotToSelected()
    {
        if (MapRadar.InfoPlanet is { } planet)
        {
            if (MapRadar.InfoCanAutopilot)
                AutopilotToPlanet(planet.Centre, planet.Radius);
            return;
        }

        if (MapRadar.InfoTarget is { } grid)
        {
            // -- выбор мог прийти с NAV, пока карта закрыта: панель ещё не собрана, карту сверяем сами
            var sameMap = _shuttleEntity is { } own && _entManager.EntityExists(own) && _entManager.EntityExists(grid)
                          && _xformSystem.GetMapId(own) == _xformSystem.GetMapId(grid) && own != grid;
            if (sameMap && GetObjectStopPoint(grid) is { } point
                && ShuttleMarkerAutopilot.TryGetDestination(_entManager, _shuttleEntity, point, out var destination, out var angle))
            {
                RequestAutopilot?.Invoke(destination, angle);
            }

            return;
        }

        if (MapRadar.MarkerTarget != null)
            AutopilotToMapTarget();
    }

    // -- к планете: точка на её краю со стороны шаттла, с запасом
    private void AutopilotToPlanet(Vector2 centre, float radius)
    {
        if (_shuttleEntity is not { } shuttle || !_entManager.EntityExists(shuttle))
            return;

        var from = _xformSystem.GetWorldPosition(shuttle) - centre;
        var dir = from.LengthSquared() > 0.01f ? Vector2.Normalize(from) : new Vector2(0f, 1f);
        var target = centre + dir * (radius + 300f);
        if (ShuttleMarkerAutopilot.TryGetDestination(_entManager, shuttle, target, out var destination, out var angle))
            RequestAutopilot?.Invoke(destination, angle);
    }

    private Vector2? GetObjectStopPoint(EntityUid target)
    {
        if (_shuttleEntity is not { } shuttle || !_entManager.EntityExists(shuttle) || !_entManager.EntityExists(target))
            return null;

        var center = _xformSystem.GetWorldPosition(target);
        var own = _xformSystem.GetWorldPosition(shuttle);
        var toUs = own - center;
        if (toUs.LengthSquared() < 0.01f)
            return own;

        var reach = Radius(target) + Radius(shuttle) + ObjectStopGap;
        return toUs.Length() <= reach ? own : center + Vector2.Normalize(toUs) * reach;
    }

    private float Radius(EntityUid grid)
    {
        return _entManager.TryGetComponent<MapGridComponent>(grid, out var comp)
            ? comp.LocalAABB.Size.Length() * 0.5f
            : 0f;
    }
}
