using System.Numerics;
using Content.Client._SCM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Content.Shared.Shuttles.UI.MapObjects;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Client.Shuttles.UI;

// SCM: «Навигатор»: слайдеры вкладок, категорий и подписей, список объектов по дистанции, сводка БСС и прыжок к объекту
public sealed partial class MapScreen
{
    // -- зазор между корпусами при прыжке к объекту
    private const float JumpGap = 150f;
    private const float PlanetJumpGap = 300f;
    private const float MassConstant = 50f;
    private const float MassMultiplierMin = 0.5f;
    private const float MassMultiplierMax = 5f;
    private static readonly TimeSpan NavigatorRefresh = TimeSpan.FromSeconds(0.25);
    private static readonly TimeSpan ListResort = TimeSpan.FromSeconds(1);

    // -- выбор категории и подписей живёт, пока открыт клиент; -1 = все
    private static int _mapCategory = -1;
    private static int _mapLabelMode = 1;

    private sealed class MapListRow
    {
        public IMapObject Object = default!;
        public Label Distance = default!;
        public PanelContainer Stripe = default!;
        public MapGlyphKind Kind;
        public float Metres = float.MaxValue;
    }

    private readonly Dictionary<Control, MapListRow> _mapListRows = new();
    private readonly List<Control> _resortRows = new();
    private readonly List<MapGlyphIcon> _categoryIcons = new();
    private TimeSpan _nextNavigatorRefresh;
    private TimeSpan _nextListResort;
    private Control[] _mapPages = default!;
    private ConsoleSlider _mapLabelSlider = default!;

    private void InitializeMapNavigator()
    {
        _mapPages = [MapObjectsPage, MapRoutePage, MapBssPage];
        MapTabs.AddText(Loc.GetString("shuttle-console-tab-objects"));
        MapTabs.AddText(Loc.GetString("shuttle-console-tab-route"));
        MapTabs.AddText(Loc.GetString("shuttle-console-tab-bss"));
        MapTabs.OnSelected += SetMapTab;

        MapCategorySlider.OnSegmentColor += (index, color) =>
        {
            if (index < 1 || index > _categoryIcons.Count)
                return;

            var icon = _categoryIcons[index - 1];
            icon.Color = color;
        };
        MapCategorySlider.AddText(Loc.GetString("shuttle-map-category-all"), Loc.GetString("shuttle-map-category-all-description"));
        foreach (var category in MapGlyphs.Categories)
        {
            var icon = new MapGlyphIcon(MapGlyphs.CategoryGlyph(category), HudPalette.TextDim);
            _categoryIcons.Add(icon);
            MapCategorySlider.AddIcon(icon, Loc.GetString(MapGlyphs.CategoryName(category)));
        }

        MapCategorySlider.Selected = _mapCategory + 1;
        MapCategorySlider.RefreshColors();
        MapCategorySlider.OnSelected += index =>
        {
            _mapCategory = index - 1;
            UpdateMapListCaption();
            ApplyMapSearch();
        };
        UpdateMapListCaption();

        // -- подписи на карте: слайдер в левом верхнем углу карты
        _mapLabelSlider = new ConsoleSlider(8)
        {
            HorizontalExpand = false,
            HorizontalAlignment = HAlignment.Left,
            VerticalAlignment = VAlignment.Top,
            SetWidth = 230f,
            Margin = new Thickness(8),
        };
        _mapLabelSlider.AddText(Loc.GetString("shuttle-map-labels-none"));
        _mapLabelSlider.AddText(Loc.GetString("shuttle-map-labels-important"));
        _mapLabelSlider.AddText(Loc.GetString("shuttle-map-labels-all"));
        _mapLabelSlider.Selected = _mapLabelMode;
        _mapLabelSlider.RefreshColors();
        _mapLabelSlider.OnSelected += index =>
        {
            _mapLabelMode = index;
            MapRadar.MapLabelMode = index;
        };
        MapRadar.MapLabelMode = _mapLabelMode;
        MapRadar.AddChild(_mapLabelSlider);

        MapZonesButton.OnToggled += args => MapRadar.ShowZones = args.Pressed;
        MapRingsButton.OnToggled += args => MapRadar.ShowRings = args.Pressed;
        MapNebulaeButton.OnToggled += args => MapRadar.ShowNebulae = args.Pressed;
        MapJumpTarget.OnPressed += _ => JumpToSelected();
    }

    private void SetMapTab(int index)
    {
        for (var i = 0; i < _mapPages.Length; i++)
        {
            _mapPages[i].Visible = i == index;
        }
    }

    private void UpdateMapListCaption()
    {
        var name = _mapCategory < 0
            ? Loc.GetString("shuttle-map-category-all-objects")
            : Loc.GetString(MapGlyphs.CategoryName(MapGlyphs.Categories[_mapCategory]));
        MapListCaption.Text = Loc.GetString("shuttle-map-list-caption", ("category", name.ToUpperInvariant()));
    }

    private MapGlyphKind GetMapObjectKind(IMapObject mapObj)
    {
        return mapObj switch
        {
            ShuttleBeaconObject => MapGlyphKind.Beacon,
            ShuttleExclusionObject => MapGlyphKind.Unknown,
            GridMapObject grid => MapGlyphs.Classify(_entManager, grid.Entity, _shuttleEntity, IsMaskedGrid(grid)),
            _ => MapGlyphKind.Unknown,
        };
    }

    // -- цвет значка и имени: как подпись на карте, цвет компании или IFF
    private Color GetMapObjectColor(IMapObject mapObj)
    {
        var kind = GetMapObjectKind(mapObj);
        if (MapGlyphs.KindColor(kind, mapObj.Name) is { } own)
            return own;

        if (mapObj is not GridMapObject grid || IsMaskedGrid(grid))
            return HudPalette.TextDim;

        if (ShuttleContacts.TryGetCompany(_entManager, IoCManager.Resolve<IPrototypeManager>(), grid.Entity, out var company))
            return company.Color;

        return _shuttles.GetIFFColor(grid.Entity, self: false);
    }

    // -- свой шаттл первым, остальное одним списком по дистанции
    private static int MapKindGroup(MapGlyphKind kind)
    {
        return kind == MapGlyphKind.Self ? 0 : 1;
    }

    // -- полоска слева и дальность в строке списка
    private BoxContainer WrapMapListRow(IMapObject mapObj, BoxContainer row)
    {
        var stripe = new PanelContainer
        {
            MinWidth = 2f,
            MaxWidth = 2f,
            PanelOverride = new StyleBoxFlat { BackgroundColor = Color.Transparent },
        };
        row.AddChild(stripe);
        stripe.SetPositionFirst();

        var distance = new Label
        {
            StyleClasses = { ConsoleStyles.Caption },
            VerticalAlignment = Control.VAlignment.Center,
            MinWidth = 44f,
            Align = Label.AlignMode.Right,
        };
        row.AddChild(distance);
        if (row.ChildCount > 4)
            distance.SetPositionInParent(row.ChildCount - 2);

        _mapListRows[row] = new MapListRow
        {
            Object = mapObj,
            Distance = distance,
            Stripe = stripe,
            Kind = GetMapObjectKind(mapObj),
        };
        return row;
    }

    private void ClearMapNavigatorRows()
    {
        _mapListRows.Clear();
    }

    private bool MapRowVisible(Control row, MapObjectSortKey key)
    {
        if (_mapCategory >= 0 && key.Group != 0 && _mapListRows.TryGetValue(row, out var info)
            && MapGlyphs.Category(info.Kind) != MapGlyphs.Categories[_mapCategory])
            return false;

        return _mapSearch.Length == 0 || key.Name.Contains(_mapSearch, StringComparison.CurrentCultureIgnoreCase);
    }

    private void UpdateMapNavigator(TimeSpan curTime)
    {
        if (curTime < _nextNavigatorRefresh)
            return;

        _nextNavigatorRefresh = curTime + NavigatorRefresh;
        Vector2? own = null;
        var ownMap = MapId.Nullspace;
        if (_shuttleEntity is { } shuttle && _entManager.TryGetComponent<TransformComponent>(shuttle, out var shuttleXform))
        {
            own = _xformSystem.GetWorldPosition(shuttleXform);
            ownMap = shuttleXform.MapID;
        }

        var selected = MapRadar.InfoTarget;
        foreach (var row in _mapListRows.Values)
        {
            var isSelected = row.Object is GridMapObject grid && grid.Entity == selected;
            ((StyleBoxFlat) row.Stripe.PanelOverride!).BackgroundColor = isSelected ? HudPalette.Fg : Color.Transparent;
            row.Metres = float.MaxValue;

            if (own == null || row.Object is GridMapObject { Entity: var self } && self == _shuttleEntity)
            {
                ContactHud.SetText(row.Distance, string.Empty);
                continue;
            }

            var coords = _shuttles.GetMapCoordinates(row.Object);
            if (coords.MapId == MapId.Nullspace || coords.MapId != ownMap) // SCM
            {
                ContactHud.SetText(row.Distance, string.Empty);
                continue;
            }

            row.Metres = (coords.Position - own.Value).Length();
            ContactHud.SetText(row.Distance, ContactHud.Distance(row.Metres));
        }

        if (curTime >= _nextListResort)
        {
            _nextListResort = curTime + ListResort;
            ResortMapList();
        }

        UpdateBssPage(curTime, own, ownMap);
    }

    // -- ближние объекты выше; порядок меняется, только если он правда изменился
    private void ResortMapList()
    {
        foreach (var contents in _mapHeadings.Values)
        {
            _resortRows.Clear();
            foreach (var child in contents.Children)
            {
                _resortRows.Add(child);
            }

            if (_resortRows.Count < 2)
                continue;

            _resortRows.Sort(CompareMapRows);
            var changed = false;
            for (var i = 0; i < _resortRows.Count; i++)
            {
                if (_resortRows[i].GetPositionInParent() == i)
                    continue;

                changed = true;
                break;
            }

            if (!changed)
                continue;

            for (var i = 0; i < _resortRows.Count; i++)
            {
                _resortRows[i].SetPositionInParent(i);
            }
        }
    }

    private int CompareMapRows(Control a, Control b)
    {
        _mapObjectControls.TryGetValue(a, out var keyA);
        _mapObjectControls.TryGetValue(b, out var keyB);
        var group = keyA.Group.CompareTo(keyB.Group);
        if (group != 0)
            return group;

        var metresA = _mapListRows.TryGetValue(a, out var rowA) ? rowA.Metres : float.MaxValue;
        var metresB = _mapListRows.TryGetValue(b, out var rowB) ? rowB.Metres : float.MaxValue;
        var distance = metresA.CompareTo(metresB);
        return distance != 0 ? distance : string.Compare(keyA.Name, keyB.Name, StringComparison.CurrentCultureIgnoreCase);
    }

    private void UpdateBssPage(TimeSpan curTime, Vector2? own, MapId ownMap)
    {
        var target = GetJumpTarget(out var targetMap);
        var range = _shuttleEntity is { } shuttle ? _shuttles.GetFTLRange(shuttle) : 0f;
        if (target is { } point && own is { } from && targetMap == ownMap)
        {
            var distance = (point - from).Length();
            ContactHud.SetText(MapBssDistance, ContactHud.Distance(distance));
            MapBssDistance.FontColorOverride = distance > range ? HudPalette.Caution : null;
        }
        else
        {
            ContactHud.SetText(MapBssDistance, "—");
            MapBssDistance.FontColorOverride = null;
        }

        ContactHud.SetText(MapBssJump, GetJumpSeconds() is { } seconds
            ? Loc.GetString("shuttle-console-bss-seconds", ("value", (int) MathF.Ceiling(seconds)))
            : "—");

        ContactHud.SetText(MapBssCooldown, _state switch
        {
            FTLState.Available => Loc.GetString("shuttle-console-bss-ready"),
            FTLState.Cooldown => Loc.GetString("shuttle-console-bss-seconds", ("value", (int) MathF.Ceiling((float) Math.Max(0, (_ftlTime.End - curTime).TotalSeconds)))),
            _ => Loc.GetString($"shuttle-console-ftl-state-{_state}"),
        });

        MapJumpTarget.Disabled = _state != FTLState.Available || target == null || targetMap != ownMap;
    }

    // -- время старта и прыжка, как его считает сервер с поправкой на массу
    private float? GetJumpSeconds()
    {
        if (_shuttleEntity is not { } shuttle || !_shuttles.TryGetFTLDrive(shuttle, out _, out var drive))
            return null;

        var multiplier = 1f;
        if (drive.MassAffectedDrive && _entManager.TryGetComponent<PhysicsComponent>(shuttle, out var physics))
        {
            var mass = physics.Mass * drive.DriveMassMultiplier;
            multiplier = Math.Clamp(MathF.Log(MathF.Sqrt(mass / MassConstant + MathF.E)), MassMultiplierMin, MassMultiplierMax);
        }

        return (drive.StartupTime + drive.HyperSpaceTime) * multiplier;
    }

    // -- точка выхода: со стороны шаттла, за корпусом объекта или за краем планеты
    private Vector2? GetJumpTarget(out MapId map)
    {
        map = MapId.Nullspace;
        if (_shuttleEntity is not { } shuttle || !_entManager.EntityExists(shuttle))
            return null;

        var own = _xformSystem.GetWorldPosition(shuttle);
        if (MapRadar.InfoPlanet is { } planet && MapRadar.InfoTarget is { } body)
        {
            map = _xformSystem.GetMapId(body);
            var dir = own - planet.Centre;
            dir = dir.LengthSquared() > 0.01f ? Vector2.Normalize(dir) : new Vector2(0f, 1f);
            return planet.Centre + dir * (planet.Radius + PlanetJumpGap);
        }

        if (MapRadar.InfoTarget is not { } grid || grid == shuttle || !_entManager.EntityExists(grid))
            return null;

        map = _xformSystem.GetMapId(grid);
        var centre = _xformSystem.GetWorldPosition(grid);
        var toUs = own - centre;
        toUs = toUs.LengthSquared() > 0.01f ? Vector2.Normalize(toUs) : new Vector2(0f, 1f);
        return centre + toUs * (Radius(grid) + Radius(shuttle) + JumpGap);
    }

    private void CentreMapOn(IMapObject mapObj)
    {
        var coordinates = _shuttles.GetMapCoordinates(mapObj);
        // SCM-start
        if (coordinates.MapId != MapId.Nullspace)
            MapRadar.SetMap(coordinates.MapId, coordinates.Position, recentering: true);
        // SCM-end
    }

    private void JumpToSelected()
    {
        if (_shuttleEntity is not { } shuttle || GetJumpTarget(out var map) is not { } point)
            return;

        RequestFTL?.Invoke(new MapCoordinates(point, map), _xformSystem.GetWorldRotation(shuttle));
    }
}
