using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;

namespace Content.Client.Shuttles.UI;

// LuaM
public sealed partial class ShuttleMapControl
{
    private const float MapGlyphRadius = 5.5f;
    private const float MapClusterRadius = 18f;
    private const float MapIconHoverRadius = 10f;
    private const int MapClusterListLimit = 8;

    private sealed class MapIcon
    {
        public EntityUid? Entity;
        public Vector2 Position;
        public Vector2 Forward;
        public MapGlyphKind Kind;
        public Color Color;
        public Color LabelColor;
        public string? Name;
        public string? Company;
        public bool Emphasized;
        public bool Hidden;
        public bool BlipOnly;
        public MapIcon? Cluster;
        public int ClusterCount;
    }

    private readonly List<MapIcon> _mapIcons = new();
    private int _mapIconCount;
    private readonly List<MapIcon> _mapIconOrder = new();
    private readonly List<UIBox2> _mapTaken = new();
    private readonly RadarPrimitiveBatch _mapFills = new(DrawPrimitiveTopology.TriangleList);
    private readonly RadarPrimitiveBatch _mapLines = new(DrawPrimitiveTopology.LineList);

    private Font? _mapMonoFont;
    private Font? _mapMonoNameFont;
    private float _mapTextScale = -1f;
    private readonly Dictionary<string, Vector2> _mapTextSizes = new();
    private readonly Dictionary<string, Vector2> _mapNameSizes = new();

    private static readonly Comparison<MapIcon> MapIconOrder = (a, b) =>
    {
        var emphasis = b.Emphasized.CompareTo(a.Emphasized);
        if (emphasis != 0)
            return emphasis;

        var kind = a.Kind.CompareTo(b.Kind);
        return kind != 0 ? kind : string.CompareOrdinal(a.Name, b.Name);
    };

    private void ResetMapIcons()
    {
        _mapIconCount = 0;
        if (_mapMonoFont == null)
        {
            var cache = IoCManager.Resolve<IResourceCache>();
            _mapMonoFont = LobbyHudStyles.MonoFont(cache, 10);
            _mapMonoNameFont = LobbyHudStyles.MonoMediumFont(cache, 11);
        }

        if (_mapTextScale != UIScale)
        {
            _mapTextScale = UIScale;
            _mapTextSizes.Clear();
            _mapNameSizes.Clear();
        }
    }

    private MapIcon AddMapIcon(Vector2 position, MapGlyphKind kind, Color color, Color labelColor, string? name, string? company, bool selected)
    {
        if (_mapIconCount == _mapIcons.Count)
            _mapIcons.Add(new MapIcon());

        var icon = _mapIcons[_mapIconCount++];
        icon.Entity = null;
        icon.Position = position;
        icon.Forward = new Vector2(0f, -1f);
        icon.Kind = kind;
        icon.Color = color;
        icon.LabelColor = labelColor;
        icon.Name = name;
        icon.Company = company;
        icon.Emphasized = selected;
        icon.Hidden = false;
        icon.BlipOnly = false;
        icon.Cluster = null;
        icon.ClusterCount = 1;
        return icon;
    }

    private Vector2 MapMeasure(DrawingHandleScreen handle, string text, bool name = false)
    {
        var cache = name ? _mapNameSizes : _mapTextSizes;
        if (cache.TryGetValue(text, out var size))
            return size;

        if (cache.Count > 2048)
            cache.Clear();

        size = handle.GetDimensions(name ? _mapMonoNameFont! : _mapMonoFont!, text, UIScale);
        cache[text] = size;
        return size;
    }

    private void MapText(DrawingHandleScreen handle, Vector2 position, string text, Color color, bool name = false)
    {
        var font = name ? _mapMonoNameFont! : _mapMonoFont!;
        handle.DrawString(font, position + new Vector2(1f, 1f), text, UIScale, Color.Black.WithAlpha(0.5f));
        handle.DrawString(font, position, text, UIScale, color);
    }

    private bool MapLabelFits(UIBox2 box)
    {
        if (box.Left < 2f || box.Top < 2f || box.Right > PixelWidth - 2f || box.Bottom > PixelHeight - 2f)
            return false;

        foreach (var taken in _mapTaken)
        {
            if (taken.Intersects(box))
                return false;
        }

        return true;
    }

    private void DrawMapIcons(DrawingHandleScreen handle)
    {
        var mouse = GetMapLabelMouse();
        var glyph = MapGlyphRadius * UIScale;
        var clusterDistance = MapClusterRadius * UIScale;
        var hoverDistance = MapIconHoverRadius * UIScale;

        _mapIconOrder.Clear();
        _mapTaken.Clear();
        MapIcon? hovered = null;
        var hoveredDistance = float.MaxValue;

        for (var i = 0; i < _mapIconCount; i++)
        {
            var icon = _mapIcons[i];
            if (icon.Name != null && MatchesMapSearch(icon.Name))
                icon.Emphasized = true;

            if (mouse is { } m)
            {
                var distance = Vector2.Distance(m, icon.Position);
                if (distance <= hoverDistance && distance < hoveredDistance)
                {
                    hovered = icon;
                    hoveredDistance = distance;
                }
            }

            _mapIconOrder.Add(icon);
        }

        _mapIconOrder.Sort(MapIconOrder);

        foreach (var icon in _mapIconOrder)
        {
            if (icon.Cluster != null || !CanCluster(icon))
                continue;

            foreach (var other in _mapIconOrder)
            {
                if (other == icon || other.Cluster != null || !CanCluster(other))
                    continue;

                if (Vector2.Distance(icon.Position, other.Position) >= clusterDistance)
                    continue;

                other.Cluster = icon;
                icon.ClusterCount++;
            }

            if (icon.ClusterCount > 1)
                icon.Cluster = icon;
        }

        if (hovered?.Cluster is { } leader)
            hovered = leader;
        else if (hovered != null && hovered.Kind != MapGlyphKind.Debris)
            hovered.Emphasized = true;

        foreach (var icon in _mapIconOrder)
        {
            if (icon.Cluster != null && icon.Cluster != icon)
                continue;

            if (icon.ClusterCount > 1)
            {
                handle.DrawCircle(icon.Position, glyph * 1.35f, HudPalette.Background, true);
                handle.DrawCircle(icon.Position, glyph * 1.35f, icon.Color, false);
                var count = icon.ClusterCount.ToString();
                var countSize = MapMeasure(handle, count);
                handle.DrawString(_mapMonoFont!, icon.Position - countSize * 0.5f, count, UIScale, HudPalette.Cream);
            }
            else
            {
                MapGlyphs.Append(_mapFills.Get(icon.Color), _mapLines.Get(icon.Color), icon.Kind, icon.Position, glyph, icon.Forward);
            }

            var half = new Vector2(icon.ClusterCount > 1 ? glyph * 1.4f : glyph);
            _mapTaken.Add(new UIBox2(icon.Position - half, icon.Position + half));
        }

        _mapFills.Draw(handle);
        _mapLines.Draw(handle);

        var gap = 4f * UIScale;
        foreach (var icon in _mapIconOrder)
        {
            if (icon.Cluster != null && icon.Cluster != icon || icon.Name is not { } name)
                continue;

            if (icon.Kind == MapGlyphKind.Debris && !icon.Emphasized)
                continue;

            var clustered = icon.ClusterCount > 1;
            var title = clustered ? $"{name} +{icon.ClusterCount - 1}" : name;
            var bold = icon.Emphasized;
            var titleSize = MapMeasure(handle, title, bold);
            var company = bold && !clustered ? icon.Company : null;
            var companySize = company != null ? MapMeasure(handle, company) : Vector2.Zero;
            var size = new Vector2(MathF.Max(titleSize.X, companySize.X), titleSize.Y + companySize.Y);
            var reach = clustered ? glyph * 1.4f : glyph;
            var anchor = icon.Position;

            UIBox2? placed = null;
            var placedSide = 0;
            for (var side = 0; side < 4 && placed == null; side++)
            {
                var topLeft = side switch
                {
                    0 => new Vector2(anchor.X + reach + gap, anchor.Y - size.Y * 0.5f),
                    1 => new Vector2(anchor.X - reach - gap - size.X, anchor.Y - size.Y * 0.5f),
                    2 => new Vector2(anchor.X - size.X * 0.5f, anchor.Y + reach + gap),
                    _ => new Vector2(anchor.X - size.X * 0.5f, anchor.Y - reach - gap - size.Y),
                };

                var box = UIBox2.FromDimensions(topLeft, size);
                if (!MapLabelFits(box))
                    continue;

                placed = box;
                placedSide = side;
            }

            if (placed == null && bold)
                placed = UIBox2.FromDimensions(new Vector2(anchor.X + reach + gap, anchor.Y - size.Y * 0.5f), size);

            if (placed is not { } labelBox)
                continue;

            _mapTaken.Add(labelBox);
            float AlignX(float width) => placedSide switch
            {
                0 => labelBox.Left,
                1 => labelBox.Right - width,
                _ => labelBox.Left + (size.X - width) * 0.5f,
            };

            var labelColor = bold ? icon.LabelColor : icon.LabelColor.WithAlpha(0.85f);
            MapText(handle, new Vector2(AlignX(titleSize.X), labelBox.Top), title, labelColor, bold);
            if (company != null)
                MapText(handle, new Vector2(AlignX(companySize.X), labelBox.Top + titleSize.Y), company, HudPalette.TextDim);
        }

        if (hovered is { ClusterCount: > 1 } cluster)
            DrawMapClusterCard(handle, cluster);

        DrawMapZoneLabels(handle);
        DrawMapInfo(handle);
    }

    private static bool CanCluster(MapIcon icon)
    {
        return icon.Kind != MapGlyphKind.Self && icon.Kind != MapGlyphKind.Debris && !icon.Emphasized;
    }

    private void DrawMapClusterCard(DrawingHandleScreen handle, MapIcon cluster)
    {
        var pad = 6f * UIScale;
        var width = 0f;
        var height = 0f;
        var shown = 0;
        for (var i = 0; i < _mapIconCount; i++)
        {
            var icon = _mapIcons[i];
            if (icon.Cluster != cluster || icon.Name == null)
                continue;

            if (shown++ >= MapClusterListLimit)
                break;

            var size = MapMeasure(handle, icon.Name);
            width = MathF.Max(width, size.X);
            height += size.Y;
        }

        if (shown == 0)
            return;

        var more = cluster.ClusterCount - MapClusterListLimit;
        string? moreText = more > 0 ? $"+{more}" : null;
        if (moreText != null)
            height += MapMeasure(handle, moreText).Y;

        var cardSize = new Vector2(width + pad * 2f, height + pad * 2f);
        var origin = cluster.Position + new Vector2(14f, 10f) * UIScale;
        if (origin.X + cardSize.X > PixelWidth - 4f)
            origin.X = cluster.Position.X - 14f * UIScale - cardSize.X;
        if (origin.Y + cardSize.Y > PixelHeight - 4f)
            origin.Y = cluster.Position.Y - 10f * UIScale - cardSize.Y;
        origin = Vector2.Clamp(origin, new Vector2(4f), Vector2.Max(new Vector2(4f), (Vector2) PixelSize - cardSize - new Vector2(4f)));

        var box = UIBox2.FromDimensions(origin, cardSize);
        handle.DrawRect(box, HudPalette.Background.WithAlpha(0.94f));
        handle.DrawRect(box, HudPalette.Border, false);

        var y = origin.Y + pad;
        shown = 0;
        for (var i = 0; i < _mapIconCount; i++)
        {
            var icon = _mapIcons[i];
            if (icon.Cluster != cluster || icon.Name == null)
                continue;

            if (shown++ >= MapClusterListLimit)
                break;

            handle.DrawString(_mapMonoFont!, new Vector2(origin.X + pad, y), icon.Name, UIScale, icon.LabelColor);
            y += MapMeasure(handle, icon.Name).Y;
        }

        if (moreText != null)
            handle.DrawString(_mapMonoFont!, new Vector2(origin.X + pad, y), moreText, UIScale, HudPalette.TextDim);
    }
}
