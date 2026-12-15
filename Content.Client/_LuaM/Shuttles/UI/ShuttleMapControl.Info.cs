using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Shared._WG.PlanetScan;
using Robust.Client.Graphics;
using Robust.Shared.Physics.Components;

namespace Content.Client.Shuttles.UI;

// LuaM: a click on a sector map object selects it: a reticle around it and its details in the target block of the console column; a click on a world does the same
public sealed partial class ShuttleMapControl
{
    private const float MapInfoRefresh = 0.1f;
    private const float MapInfoLockTime = 0.25f;
    private const float MapInfoClickSlack = 5f;

    private EntityUid? _mapInfoTarget;
    private TimeSpan _mapInfoOpened;
    private Vector2? _mapClickStart;
    private bool _mapInfoCanAutopilot;
    private readonly ContactPanel _mapPanel = new();
    private readonly Vector2[] _mapArrow = new Vector2[4];
    private readonly WGPlanetScanReading _mapPlanetReading = new();
    private bool _mapInfoPlanet;

    public ContactPanel? InfoPanel => _mapPanel.Entity != null ? _mapPanel : null;
    public bool InfoCanAutopilot => _mapInfoCanAutopilot;
    public Vector2? MarkerTarget => _mapTargetHidden ? null : _mapTarget;
    public (Vector2 Centre, float Radius)? InfoPlanet => _mapInfoPlanet && _mapPanel.Entity != null ? (_mapPlanetReading.Centre, _mapPlanetReading.Radius) : null;

    public void ClearInfo()
    {
        CloseMapInfo();
    }

    public EntityUid? InfoTarget => _mapInfoTarget;

    // -- выбор из списка объектов: тип и имя берутся из списка, пока значок за краем карты
    public void SelectInfo(EntityUid entity, string name, MapGlyphKind kind, Color color)
    {
        if (_mapInfoTarget == entity)
            return;

        _mapInfoTarget = entity;
        _mapInfoPlanet = false;
        _mapInfoOpened = _timing.RealTime;
        _mapPanel.Clear();
        _mapPanel.Title = name;
        _mapPanel.Kind = MapInfoKind(kind);
        _mapPanel.Accent = color;
        _mapPanel.Glyph = kind;
        _mapZonePinned = null;
    }

    private bool StartMapInfoClick(Vector2 position)
    {
        _mapClickStart = position;
        return false;
    }

    private void FinishMapInfoClick(Vector2 position)
    {
        if (_mapClickStart is not { } start)
            return;

        _mapClickStart = null;
        if ((position - start).Length() > MapInfoClickSlack * UIScale)
            return;

        var target = FindMapInfoIcon(position);
        var planet = target == null ? _wgScanner?.Hovered : null;
        if ((target?.Entity ?? planet) is { } entity)
        {
            if (_mapInfoTarget == entity)
                return;

            _mapInfoTarget = entity;
            _mapInfoPlanet = planet != null;
            _mapInfoOpened = _timing.RealTime;
            _mapPanel.Clear();
            _mapZonePinned = null;
            return;
        }

        CloseMapInfo();
        PinMapZone(position);
    }

    private void CloseMapInfo()
    {
        _mapInfoTarget = null;
        _mapInfoPlanet = false;
        _mapPanel.Clear();
    }

    private MapIcon? FindMapInfoIcon(Vector2 position)
    {
        MapIcon? best = null;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < _mapIconCount; i++)
        {
            var icon = _mapIcons[i];
            if (icon.Entity == null)
                continue;

            var distance = Vector2.Distance(position, icon.Position);
            var hit = distance <= MapIconHoverRadius * UIScale || icon.Area.Contains(position) || icon.LabelBox?.Contains(position) == true;
            if (!hit || distance >= bestDistance)
                continue;

            best = icon;
            bestDistance = distance;
        }

        return best;
    }

    private void DrawMapInfo(DrawingHandleScreen handle)
    {
        if (_mapInfoTarget is not { } target)
            return;

        if (!EntManager.EntityExists(target) || FtlMode)
        {
            CloseMapInfo();
            return;
        }

        if (_mapInfoPlanet)
        {
            DrawMapPlanetInfo(handle, target);
            return;
        }

        MapIcon? icon = null;
        for (var i = 0; i < _mapIconCount; i++)
        {
            if (_mapIcons[i].Entity != target)
                continue;

            icon = _mapIcons[i];
            break;
        }

        var accent = icon != null && icon.Hostile ? HudPalette.Bad : HudPalette.Good;
        var now = _timing.RealTime;

        if (icon != null)
            ContactHud.Reticle(handle, icon.Area, icon.Hostile ? HudPalette.Bad : MapGlyphs.SelectColor, UIScale, ContactHud.LockIn(now - _mapInfoOpened, MapInfoLockTime));
        else
            DrawMapInfoArrow(handle, target, accent);

        // -- данные обновляются и когда цель за краем карты; значок нужен только для имени и типа
        if (now >= _mapPanel.NextRefresh || _mapPanel.Entity == null)
        {
            _mapPanel.NextRefresh = now + TimeSpan.FromSeconds(MapInfoRefresh);
            if (icon != null || _mapPanel.Entity != null || !string.IsNullOrEmpty(_mapPanel.Title))
                BuildMapInfoPanel(target, icon, accent);
        }
    }

    private void DrawMapInfoArrow(DrawingHandleScreen handle, EntityUid target, Color color)
    {
        if (_xformSystem.GetMapId(target) != ViewingMap)
            return;

        var local = Vector2.Transform(_xformSystem.GetWorldPosition(target), Matrix3Helpers.CreateInverseTransform(Offset, Angle.Zero));
        var position = ScalePosition(local with { Y = -local.Y });
        var center = MidPointVector;
        var offset = position - center;
        if (offset.LengthSquared() < 1f)
            return;

        var direction = Vector2.Normalize(offset);
        var edge = new Vector2(PixelWidth * 0.5f - 14f * UIScale, PixelHeight * 0.5f - 14f * UIScale);
        var reachX = MathF.Abs(direction.X) > 0.0001f ? edge.X / MathF.Abs(direction.X) : float.MaxValue;
        var reachY = MathF.Abs(direction.Y) > 0.0001f ? edge.Y / MathF.Abs(direction.Y) : float.MaxValue;
        ContactHud.EdgeArrow(handle, center + direction * MathF.Min(reachX, reachY), direction, color, UIScale, _mapArrow);
    }

    private void BuildMapInfoPanel(EntityUid target, MapIcon? icon, Color accent)
    {
        var panel = _mapPanel;
        if (icon != null)
        {
            panel.Title = string.IsNullOrEmpty(icon.Name) ? "?" : icon.Name;
            panel.Kind = MapInfoKind(icon.Kind);
            panel.Accent = icon.Color;
            panel.Glyph = icon.Kind;
        }
        else if (panel.Glyph == null)
        {
            panel.Accent = accent;
        }

        panel.Entity = target;
        panel.Rows.Clear();

        if (icon is { Hidden: false } && (icon.CompanyName ?? icon.Company) is { } companyName)
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-company"), companyName, icon.CompanyName != null ? icon.CompanyColor : icon.LabelColor));

        var position = _xformSystem.GetWorldPosition(target);
        EntManager.TryGetComponent<PhysicsComponent>(target, out var physics);
        if (physics != null)
            position = Vector2.Transform(physics.LocalCenter, _xformSystem.GetWorldMatrix(target));

        _mapInfoCanAutopilot = false;
        var self = target == _shuttleEntity;
        if (!self && _shuttleEntity is { } shuttle && EntManager.EntityExists(shuttle))
        {
            var own = _xformSystem.GetWorldPosition(shuttle);
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-range"), ContactHud.Distance((position - own).Length()), null));
            _mapInfoCanAutopilot = _xformSystem.GetMapId(shuttle) == _xformSystem.GetMapId(target);
        }

        panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-coords"), $"{position.X:0}, {position.Y:0}", null));

        if (icon is not { BlipOnly: true } && physics != null)
        {
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-speed"),
                Loc.GetString("shuttle-map-info-speed-value", ("speed", physics.LinearVelocity.Length().ToString("0.0"))), null));
        }

        if (icon is { Hidden: false, BlipOnly: false } && !self && _friendlyIff.IsFriendlyToLocalPlayer(target))
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-friendly"), string.Empty, HudPalette.Good));
    }

    // -- выбранная планета: рамка вокруг неё, сводка скана в блоке цели
    private void DrawMapPlanetInfo(DrawingHandleScreen handle, EntityUid body)
    {
        var reading = _mapPlanetReading;
        var now = _timing.RealTime;
        if (now >= _mapPanel.NextRefresh || _mapPanel.Entity == null)
        {
            if (_wgScanner == null || !_wgScanner.TryReadBody(body, reading) || reading.Map != ViewingMap)
            {
                CloseMapInfo();
                return;
            }

            _mapPanel.NextRefresh = now + TimeSpan.FromSeconds(MapInfoRefresh);
            BuildMapPlanetPanel(body, reading);
        }

        var view = WgWorldToView();
        var centre = Vector2.Transform(reading.Centre, view);
        var radius = MathF.Max(reading.Radius * MinimapScale, WgScopeMinRadius * UIScale);
        var area = new UIBox2(centre - new Vector2(radius), centre + new Vector2(radius));
        if (area.Intersects(new UIBox2(Vector2.Zero, PixelSize)))
            ContactHud.Reticle(handle, area, MapGlyphs.SelectColor, UIScale, ContactHud.LockIn(now - _mapInfoOpened, MapInfoLockTime));
    }

    private void BuildMapPlanetPanel(EntityUid body, WGPlanetScanReading reading)
    {
        var panel = _mapPanel;
        panel.Entity = body;
        panel.Title = reading.Name;
        panel.Kind = Loc.GetString(!reading.Surface ? "wg-planet-scan-tag-body"
            : reading.Sanctioned ? "wg-planet-scan-tag" : "wg-planet-scan-tag-unsanctioned");
        panel.Accent = reading.Sanctioned ? MapGlyphs.PlanetColor : HudPalette.Bad;
        panel.Glyph = MapGlyphKind.Planet;
        panel.Rows.Clear();

        if (reading.Range is { } range)
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-range"), ContactHud.Distance(range), null));
        panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-coords"), $"{reading.Centre.X:0}, {reading.Centre.Y:0}", null));
        _mapInfoCanAutopilot = reading.Range != null;

        if (!reading.Surface)
            return;

        panel.Rows.Add(new ContactPanel.Row(Loc.GetString("wg-planet-scan-gravity"),
            Loc.GetString("wg-planet-scan-gravity-value", ("gravity", reading.Gravity.ToString("0.0#"))),
            reading.Gravity >= 1.5f ? HudPalette.Caution : null));
        panel.Rows.Add(new ContactPanel.Row(Loc.GetString("wg-planet-scan-air"),
            Loc.GetString("shuttle-map-info-air-value", ("pressure", (int) MathF.Round(reading.Pressure))),
            reading.Breathable ? HudPalette.Good : HudPalette.Caution));
        panel.Rows.Add(new ContactPanel.Row(Loc.GetString("wg-planet-scan-temperature"),
            Loc.GetString("wg-planet-scan-temperature-value", ("celsius", (int) MathF.Round(reading.Temperature - 273.15f))), null));
        panel.Rows.Add(reading.Hazards.Count == 0
            ? new ContactPanel.Row(Loc.GetString("shuttle-map-info-hazards"), Loc.GetString("shuttle-map-info-hazards-none"), HudPalette.Good)
            : new ContactPanel.Row(Loc.GetString("shuttle-map-info-hazards"), Loc.GetString(reading.Hazards[0])
                + (reading.Hazards.Count > 1 ? $" +{reading.Hazards.Count - 1}" : string.Empty), HudPalette.Caution));
    }

    // -- в шапке блока категория объекта, у своего шаттла своя подпись
    private static string MapInfoKind(MapGlyphKind kind)
    {
        return kind == MapGlyphKind.Self
            ? Loc.GetString(ShuttleNavControl.ContactKindKey(kind))
            : Loc.GetString(MapGlyphs.CategoryName(MapGlyphs.Category(kind))).ToUpperInvariant();
    }
}
