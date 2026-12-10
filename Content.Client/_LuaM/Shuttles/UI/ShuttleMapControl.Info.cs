using System.Numerics;
using Content.Client._WG.AsteroidMining;
using Content.Client._WG.CombatConsole;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Physics.Components;

namespace Content.Client.Shuttles.UI;

// LuaM
public sealed partial class ShuttleMapControl
{
    private const float MapInfoRefresh = 0.1f;
    private const float MapInfoLockTime = 0.25f;
    private const float MapInfoRevealRate = 45f;
    private const float MapInfoMinWidth = 180f;
    private const float MapInfoMaxWidth = 320f;
    private const float MapInfoPadding = 7f;
    private const float MapInfoColumnGap = 12f;
    private const float MapInfoClickSlack = 5f;

    private enum MapInfoLineKind : byte
    {
        Title,
        Pair,
        Warning,
        Divider,
    }

    private readonly record struct MapInfoLine(MapInfoLineKind Kind, string Left, string Right = "", Color? Color = null);

    private readonly List<MapInfoLine> _mapInfoLines = new();
    private EntityUid? _mapInfoTarget;
    private TimeSpan _mapInfoOpened;
    private TimeSpan _mapInfoNextRefresh;
    private Vector2? _mapClickStart;
    private bool _mapInfoButtonDown;
    private bool _mapInfoCanAutopilot;
    private UIBox2? _mapInfoButton;
    private UIBox2? _mapInfoBox;
    private Font? _mapInfoTitleFont;
    private Font? _mapInfoTextFont;

    public event Action<EntityUid>? OnMapInfoAutopilot;

    private bool StartMapInfoClick(Vector2 position)
    {
        _mapClickStart = position;
        _mapInfoButtonDown = _mapInfoButton is { } button && button.Contains(position);
        return _mapInfoButtonDown;
    }

    private void FinishMapInfoClick(Vector2 position)
    {
        if (_mapClickStart is not { } start)
            return;

        _mapClickStart = null;
        if (_mapInfoButtonDown)
        {
            _mapInfoButtonDown = false;
            if (_mapInfoButton is { } button && button.Contains(position) && _mapInfoTarget is { } grid)
                OnMapInfoAutopilot?.Invoke(grid);
            return;
        }

        if ((position - start).Length() > MapInfoClickSlack * UIScale)
            return;

        var target = FindMapInfoIcon(position);
        if (target?.Entity is { } entity)
        {
            if (_mapInfoTarget == entity)
                return;

            _mapInfoTarget = entity;
            _mapInfoOpened = _timing.RealTime;
            _mapInfoNextRefresh = TimeSpan.Zero;
            _mapInfoLines.Clear();
            _mapInfoButton = null;
            _mapZonePinned = null;
            return;
        }

        CloseMapInfo();
        PinMapZone(position);
    }

    private void CloseMapInfo()
    {
        _mapInfoTarget = null;
        _mapInfoButton = null;
        _mapInfoBox = null;
        _mapInfoLines.Clear();
    }

    private MapIcon? FindMapInfoIcon(Vector2 position)
    {
        var glyph = MapGlyphRadius * UIScale;
        MapIcon? best = null;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < _mapIconCount; i++)
        {
            var icon = _mapIcons[i];
            if (icon.Entity == null || icon.Cluster != null && icon.Cluster != icon)
                continue;

            var reach = MathF.Max(MapIconHoverRadius * UIScale, icon.ClusterCount > 1 ? glyph * 1.6f : glyph + 3f * UIScale);
            var distance = Vector2.Distance(position, icon.Position);
            if (distance > reach || distance >= bestDistance)
                continue;

            best = icon;
            bestDistance = distance;
        }

        return best;
    }

    // -- Карточка открывается наведением, как у планет, и держится, пока курсор на значке или на ней
    private void UpdateMapInfoHover()
    {
        if (FtlMode)
            return;

        var screen = _inputs.MouseScreenPosition;
        var over = screen.IsValid && screen.Window == Window?.Id && VisibleInTree
                   && UserInterfaceManager.MouseGetControl(screen) == this;
        if (!over)
        {
            if (_mapClickStart == null)
                CloseMapInfo();
            return;
        }

        var mouse = GetLocalPosition(screen);
        if (FindMapInfoIcon(mouse)?.Entity is { } entity)
        {
            if (_mapInfoTarget == entity)
                return;

            _mapInfoTarget = entity;
            _mapInfoOpened = _timing.RealTime;
            _mapInfoNextRefresh = TimeSpan.Zero;
            _mapInfoLines.Clear();
            _mapInfoButton = null;
            _mapInfoBox = null;
            return;
        }

        if (_mapInfoTarget == null)
            return;

        var reach = new Vector2(24f * UIScale);
        if (_mapInfoBox is { } box && new UIBox2(box.TopLeft - reach, box.BottomRight + reach).Contains(mouse))
            return;

        CloseMapInfo();
    }

    private void DrawMapInfo(DrawingHandleScreen handle)
    {
        UpdateMapInfoHover();
        _mapInfoButton = null;
        if (_mapInfoTarget is not { } target)
            return;

        if (!EntManager.EntityExists(target))
        {
            CloseMapInfo();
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

        if (icon == null || FtlMode)
            return;

        var now = _timing.RealTime;
        if (now >= _mapInfoNextRefresh || _mapInfoLines.Count == 0)
        {
            _mapInfoNextRefresh = now + TimeSpan.FromSeconds(MapInfoRefresh);
            BuildMapInfoLines(target, icon);
        }

        if (_mapInfoTitleFont == null)
        {
            var cache = IoCManager.Resolve<IResourceCache>();
            _mapInfoTitleFont = new VectorFont(cache.GetResource<FontResource>("/Fonts/RobotoMono/RobotoMono-Bold.ttf"), 11);
            _mapInfoTextFont = new VectorFont(cache.GetResource<FontResource>("/Fonts/RobotoMono/RobotoMono-Bold.ttf"), 10);
        }

        var skin = WGInstrumentTheme.Skin;
        var age = (float) (now - _mapInfoOpened).TotalSeconds;
        var lockIn = MapInfoEase(Math.Clamp(age / MapInfoLockTime, 0f, 1f));
        var anchor = icon.Cluster is { } cluster ? cluster.Position : icon.Position;
        var half = MapGlyphRadius * UIScale * (1.6f + 0.9f * (1f - lockIn)) + 4f * UIScale;
        WGMiningGauges.Brackets(handle, anchor, half, (1f - lockIn) * MathF.PI / 4f, skin.Accent.WithAlpha(0.4f + 0.6f * lockIn), UIScale);

        if (lockIn < 0.6f)
            return;

        var shown = Math.Min(_mapInfoLines.Count, (int) ((age - MapInfoLockTime * 0.6f) * MapInfoRevealRate) + 1);
        DrawMapInfoCallout(handle, anchor, half, shown);
    }

    private void BuildMapInfoLines(EntityUid target, MapIcon icon)
    {
        var skin = WGInstrumentTheme.Skin;
        _mapInfoLines.Clear();

        var kind = icon.Kind switch
        {
            MapGlyphKind.Self => "shuttle-map-info-kind-self",
            MapGlyphKind.Station => "shuttle-map-info-kind-station",
            MapGlyphKind.Ship => "shuttle-map-info-kind-ship",
            MapGlyphKind.Debris => "shuttle-map-info-kind-debris",
            _ => "shuttle-map-info-kind-unknown",
        };
        var name = string.IsNullOrEmpty(icon.Name) ? "?" : icon.Name;
        _mapInfoLines.Add(new MapInfoLine(MapInfoLineKind.Title, name.ToUpperInvariant(), Loc.GetString(kind), icon.Color));

        if (!icon.Hidden && icon.Company != null)
            _mapInfoLines.Add(new MapInfoLine(MapInfoLineKind.Pair, Loc.GetString("shuttle-map-info-company"), icon.Company));

        var position = _xformSystem.GetWorldPosition(target);
        if (EntManager.TryGetComponent<PhysicsComponent>(target, out var physics))
            position = Vector2.Transform(physics.LocalCenter, _xformSystem.GetWorldMatrix(target));

        _mapInfoCanAutopilot = false;
        if (icon.Kind != MapGlyphKind.Self && _shuttleEntity is { } shuttle && EntManager.EntityExists(shuttle))
        {
            var own = _xformSystem.GetWorldPosition(shuttle);
            _mapInfoLines.Add(new MapInfoLine(MapInfoLineKind.Pair, Loc.GetString("shuttle-map-info-range"), MapInfoDistance((position - own).Length())));
            _mapInfoCanAutopilot = _xformSystem.GetMapId(shuttle) == _xformSystem.GetMapId(target);
        }

        _mapInfoLines.Add(new MapInfoLine(MapInfoLineKind.Pair, Loc.GetString("shuttle-map-info-coords"), $"{position.X:0}, {position.Y:0}"));

        if (!icon.BlipOnly && physics != null)
        {
            _mapInfoLines.Add(new MapInfoLine(MapInfoLineKind.Pair, Loc.GetString("shuttle-map-info-speed"),
                Loc.GetString("shuttle-map-info-speed-value", ("speed", physics.LinearVelocity.Length().ToString("0.0")))));
        }

        if (!icon.Hidden && !icon.BlipOnly && icon.Kind != MapGlyphKind.Self && _friendlyIff.IsFriendlyToLocalPlayer(target))
        {
            _mapInfoLines.Add(new MapInfoLine(MapInfoLineKind.Divider, string.Empty));
            _mapInfoLines.Add(new MapInfoLine(MapInfoLineKind.Warning, Loc.GetString("shuttle-map-info-friendly"), Color: skin.Good));
        }
    }

    private static string MapInfoDistance(float metres)
    {
        return metres < 1000f
            ? Loc.GetString("wg-planet-scan-metres", ("metres", (int) MathF.Round(metres)))
            : Loc.GetString("wg-planet-scan-kilometres", ("kilometres", (metres / 1000f).ToString("0.0")));
    }

    private static float MapInfoEase(float t)
    {
        return 1f - (1f - t) * (1f - t) * (1f - t);
    }

    private void DrawMapInfoCallout(DrawingHandleScreen handle, Vector2 center, float half, int shown)
    {
        var skin = WGInstrumentTheme.Skin;
        var scale = UIScale;
        var titleFont = _mapInfoTitleFont!;
        var textFont = _mapInfoTextFont!;
        var pad = MapInfoPadding * scale;
        var column = MapInfoColumnGap * scale;
        var maxInner = MapInfoMaxWidth * scale - pad * 2f;
        var titleHeight = titleFont.GetLineHeight(scale) + 5f * scale;
        var textHeight = (float) textFont.GetLineHeight(scale);
        var dividerHeight = 7f * scale;

        var inner = MapInfoMinWidth * scale - pad * 2f;
        var height = pad * 2f;
        foreach (var line in _mapInfoLines)
        {
            switch (line.Kind)
            {
                case MapInfoLineKind.Title:
                    var tag = handle.GetDimensions(textFont, line.Right, scale).X;
                    var title = handle.GetDimensions(titleFont, line.Left, scale).X;
                    inner = MathF.Max(inner, MathF.Min(title, maxInner * 0.7f) + column + tag);
                    height += titleHeight;
                    break;
                case MapInfoLineKind.Divider:
                    height += dividerHeight;
                    break;
                case MapInfoLineKind.Warning:
                    inner = MathF.Max(inner, handle.GetDimensions(textFont, line.Left, scale).X);
                    height += textHeight;
                    break;
                default:
                    inner = MathF.Max(inner, handle.GetDimensions(textFont, line.Left, scale).X + column
                                             + handle.GetDimensions(textFont, line.Right, scale).X);
                    height += textHeight;
                    break;
            }
        }

        inner = MathF.Min(inner, maxInner);
        var buttonText = Loc.GetString("shuttle-map-info-autopilot");
        var buttonHeight = textHeight + 8f * scale;
        var hasButton = _mapInfoCanAutopilot && OnMapInfoAutopilot != null;
        if (hasButton)
            height += buttonHeight + 6f * scale;

        var width = inner + pad * 2f;
        var gap = 18f * scale;
        var right = center.X + half + gap + width <= PixelWidth - 4f * scale || center.X < PixelWidth / 2f;
        var left = right ? center.X + half + gap : center.X - half - gap - width;
        left = Math.Clamp(left, 4f * scale, MathF.Max(4f * scale, PixelWidth - width - 4f * scale));
        var top = Math.Clamp(center.Y - half, 4f * scale, MathF.Max(4f * scale, PixelHeight - height - 4f * scale));
        var box = UIBox2.FromDimensions(new Vector2(left, top), new Vector2(width, height));
        _mapInfoBox = box;

        var corner = center + new Vector2(right ? half : -half, -half);
        var elbow = new Vector2(right ? box.Left - 6f * scale : box.Right + 6f * scale, box.Top + 10f * scale);
        var leader = skin.Accent.WithAlpha(0.7f);
        handle.DrawLine(corner, elbow, leader);
        handle.DrawLine(elbow, new Vector2(right ? box.Left : box.Right, elbow.Y), leader);

        WGConsoleDigital.Panel(handle, box, scale, skin.Glass.WithAlpha(0.88f), skin.EdgeSoft);

        var x = box.Left + pad;
        var edge = box.Right - pad;
        var y = box.Top + pad;
        for (var i = 0; i < shown; i++)
        {
            var line = _mapInfoLines[i];
            switch (line.Kind)
            {
                case MapInfoLineKind.Title:
                    var tagWidth = MapInfoText(handle, textFont, line.Right, inner * 0.4f, scale, out var tag);
                    handle.DrawString(textFont, new Vector2(edge - tagWidth, y + scale), tag, scale, line.Color ?? skin.Text);
                    MapInfoText(handle, titleFont, line.Left, inner - tagWidth - column, scale, out var title);
                    handle.DrawString(titleFont, new Vector2(x, y), title, scale, skin.Accent);
                    handle.DrawLine(new Vector2(x, y + titleHeight - 3f * scale), new Vector2(edge, y + titleHeight - 3f * scale), skin.EdgeSoft);
                    y += titleHeight;
                    break;
                case MapInfoLineKind.Divider:
                    handle.DrawLine(new Vector2(x, y + dividerHeight / 2f), new Vector2(edge, y + dividerHeight / 2f), skin.EdgeSoft);
                    y += dividerHeight;
                    break;
                case MapInfoLineKind.Warning:
                    MapInfoText(handle, textFont, line.Left, inner, scale, out var warning);
                    handle.DrawString(textFont, new Vector2(x, y), warning, scale, line.Color ?? skin.Text);
                    y += textHeight;
                    break;
                default:
                    var figureWidth = MapInfoText(handle, textFont, line.Right, inner * 0.65f, scale, out var figure);
                    handle.DrawString(textFont, new Vector2(edge - figureWidth, y), figure, scale, line.Color ?? skin.Text);
                    MapInfoText(handle, textFont, line.Left, inner - figureWidth - column, scale, out var label);
                    handle.DrawString(textFont, new Vector2(x, y), label, scale, skin.TextMuted);
                    y += textHeight;
                    break;
            }
        }

        if (shown < _mapInfoLines.Count)
        {
            handle.DrawLine(new Vector2(box.Left + 2f * scale, y), new Vector2(box.Right - 2f * scale, y), skin.Accent.WithAlpha(0.8f));
            return;
        }

        if (!hasButton)
            return;

        var button = UIBox2.FromDimensions(new Vector2(x, y + 6f * scale), new Vector2(inner, buttonHeight));
        var mouse = GetLocalPosition(_inputs.MouseScreenPosition);
        var hover = button.Contains(mouse);
        handle.DrawRect(button, skin.Good.WithAlpha(hover ? 0.22f : 0.08f));
        handle.DrawRect(button, skin.Good.WithAlpha(hover ? 0.9f : 0.55f), false);
        var buttonWidth = MapInfoText(handle, textFont, buttonText, inner - 8f * scale, scale, out var shownText);
        handle.DrawString(textFont, new Vector2(button.Center.X - buttonWidth / 2f, button.Top + 4f * scale), shownText, scale,
            hover ? skin.Text : skin.Good);
        _mapInfoButton = button;
    }

    private static float MapInfoText(DrawingHandleScreen handle, Font font, string text, float width, float scale, out string fitted)
    {
        fitted = text;
        var measured = handle.GetDimensions(font, text, scale).X;
        if (measured <= width)
            return measured;

        for (var length = text.Length - 1; length > 0; length--)
        {
            fitted = text[..length].TrimEnd() + "…";
            measured = handle.GetDimensions(font, fitted, scale).X;
            if (measured <= width)
                return measured;
        }

        fitted = string.Empty;
        return 0f;
    }
}
