using System.Numerics;
using Content.Client._SCM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Map.Components;

namespace Content.Client.Shuttles.UI;

// SCM
public sealed partial class ShuttleMapControl
{
    private const float MapGlyphRadius = 6f;

    // -- подписи на карте: 0 без имён, 1 важные, 2 все
    public int MapLabelMode = 1;
    private const float MapGroupRadius = 24f;
    private const float MapIconHoverRadius = 10f;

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
        public Color CompanyColor;
        public string? CompanyName;
        public bool Emphasized;
        public bool Hidden;
        public bool BlipOnly;
        public bool Hostile;
        public int Priority;
        public MapGridComponent? Grid;
        public Matrix3x2 GridToView;
        public UIBox2 Area;
        public UIBox2? LabelBox;
        public ContactLabelLayout.Side LabelSide;
        public int Grouped;
    }

    private readonly List<MapIcon> _mapIcons = new();
    private int _mapIconCount;
    private readonly List<MapIcon> _mapIconOrder = new();
    private readonly ContactLabelLayout _mapLayout = new();
    private readonly RadarPrimitiveBatch _mapFills = new(DrawPrimitiveTopology.TriangleList);
    private readonly RadarPrimitiveBatch _mapLines = new(DrawPrimitiveTopology.LineList);

    private Font? _mapMonoFont;
    private Font? _mapMonoNameFont;
    private float _mapTextScale = -1f;
    private readonly Dictionary<string, Vector2> _mapTextSizes = new();
    private readonly Dictionary<string, Vector2> _mapNameSizes = new();

    private static readonly Comparison<MapIcon> MapIconOrder = (a, b) =>
    {
        var priority = b.Priority.CompareTo(a.Priority);
        return priority != 0 ? priority : string.CompareOrdinal(a.Name, b.Name);
    };

    // -- тип грида почти не меняется: карта переспрашивает его раз в секунду, а не каждый кадр
    private static readonly TimeSpan MapKindRefresh = TimeSpan.FromSeconds(1);
    private readonly Dictionary<EntityUid, (MapGlyphKind Kind, TimeSpan Until)> _mapKinds = new();

    private MapGlyphKind ClassifyMapGrid(EntityUid grid, bool hideLabel)
    {
        if (grid == _shuttleEntity || hideLabel)
            return MapGlyphs.Classify(EntManager, grid, _shuttleEntity, hideLabel);

        var now = _timing.RealTime;
        if (_mapKinds.TryGetValue(grid, out var cached) && cached.Until > now)
            return cached.Kind;

        if (_mapKinds.Count > 4096)
            _mapKinds.Clear();

        var kind = MapGlyphs.Classify(EntManager, grid, _shuttleEntity, false);
        _mapKinds[grid] = (kind, now + MapKindRefresh);
        return kind;
    }

    private void ResetMapIcons()
    {
        _mapIconCount = 0;
        if (_mapMonoFont == null)
        {
            var cache = IoCManager.Resolve<IResourceCache>();
            _mapMonoFont = LobbyHudStyles.MonoFont(cache, 8);
            _mapMonoNameFont = LobbyHudStyles.MonoFont(cache, 9);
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
        icon.CompanyColor = labelColor;
        icon.CompanyName = null;
        icon.Emphasized = selected;
        icon.Hidden = false;
        icon.BlipOnly = false;
        icon.Hostile = false;
        icon.Priority = 0;
        icon.Grid = null;
        icon.LabelBox = null;
        icon.LabelSide = ContactLabelLayout.Side.Right;
        icon.Grouped = 0;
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
        // -- тёмная обводка, чтобы подпись читалась поверх туманностей
        var shadow = Color.Black.WithAlpha(0.85f);
        handle.DrawString(font, position + new Vector2(-1f, 0f), text, UIScale, shadow);
        handle.DrawString(font, position + new Vector2(1f, 0f), text, UIScale, shadow);
        handle.DrawString(font, position + new Vector2(0f, -1f), text, UIScale, shadow);
        handle.DrawString(font, position + new Vector2(0f, 1f), text, UIScale, shadow);
        handle.DrawString(font, position, text, UIScale, color);
    }

    private void DrawMapIcons(DrawingHandleScreen handle)
    {
        var mouse = GetMapLabelMouse();
        var glyph = MapGlyphRadius * UIScale;
        var hoverDistance = MapIconHoverRadius * UIScale;

        _mapIconOrder.Clear();
        _mapLayout.Begin(new UIBox2(2f, 2f, PixelWidth - 2f, PixelHeight - 2f));
        MapIcon? hovered = null;
        var hoveredDistance = float.MaxValue;
        Vector2? ownPosition = _shuttleEntity is { } own && EntManager.EntityExists(own) ? _xformSystem.GetWorldPosition(own) : null;
        var detailRangeSquared = ShuttleContacts.DetailRange * ShuttleContacts.DetailRange;

        for (var i = 0; i < _mapIconCount; i++)
        {
            var icon = _mapIcons[i];
            if (icon.Name != null && MatchesMapSearch(icon.Name))
                icon.Emphasized = true;

            var selected = icon.Emphasized || icon.Entity != null && icon.Entity == _mapInfoTarget;
            icon.Hostile = ShuttleContacts.IsHostile(icon.LabelColor);
            icon.Priority = ShuttleContacts.Priority(icon.Kind, icon.Hostile, selected);

            // -- контур только у гридов ближе DetailRange к своему шаттлу, остальные значком
            if (icon.Grid is { } grid)
            {
                var size = MathF.Max(grid.LocalAABB.Width, grid.LocalAABB.Height) * MinimapScale;
                var near = icon.Entity is { } gridUid && ownPosition is { } ownPos
                           && (_xformSystem.GetWorldPosition(gridUid) - ownPos).LengthSquared() <= detailRangeSquared;
                if (near && size >= ShuttleContacts.MinOutlinePixels * UIScale && !icon.BlipOnly)
                {
                    var box = icon.GridToView.TransformBox(grid.LocalAABB);
                    var half = Vector2.Min((box.TopRight - box.BottomLeft) * 0.5f, new Vector2(80f * UIScale));
                    icon.Area = new UIBox2(icon.Position - half, icon.Position + half);
                }
                else
                {
                    icon.Grid = null;
                }
            }

            if (icon.Grid == null)
                icon.Area = new UIBox2(icon.Position - new Vector2(glyph), icon.Position + new Vector2(glyph));

            if (mouse is { } m)
            {
                var distance = Vector2.Distance(m, icon.Position);
                if ((distance <= hoverDistance || icon.Area.Contains(m)) && distance < hoveredDistance)
                {
                    hovered = icon;
                    hoveredDistance = distance;
                }
            }

            _mapIconOrder.Add(icon);
        }

        _mapIconOrder.Sort(MapIconOrder);

        // -- важные рисуются последними, поверх кораблей
        for (var i = _mapIconOrder.Count - 1; i >= 0; i--)
        {
            var icon = _mapIconOrder[i];
            if (icon.Grid is { } grid && icon.Entity is { } entity)
            {
                DrawGrid(handle, icon.GridToView, (entity, grid), icon.Color, 0.06f, true); // SCM
                DrawGrid(handle, icon.GridToView, (entity, grid), icon.Color); // SCM
                AddMapDocks(entity, icon.GridToView);
                continue;
            }

            MapGlyphs.Append(_mapFills.Get(icon.Color), icon.Kind, icon.Position, glyph, icon.Forward);
        }

        _mapFills.Draw(handle);
        _mapDocks.Draw(handle);

        foreach (var icon in _mapIconOrder)
        {
            if (icon.Grid == null)
                _mapLayout.Reserve(icon.Area);
        }

        var gap = 4f * UIScale;
        foreach (var icon in _mapIconOrder)
        {
            if (icon.Name is not { } name || !MapLabelShown(icon))
                continue;

            var bold = icon.Emphasized || icon.Priority >= ShuttleContacts.ImportantPriority;
            var size = MapMeasure(handle, name, bold);
            if (_mapLayout.TryPlace(icon.Area, size, gap, icon.Priority >= ShuttleContacts.ImportantPriority, out var placed, out var side))
            {
                icon.LabelBox = placed;
                icon.LabelSide = side;
                continue;
            }

            GroupMapIcon(icon);
        }

        foreach (var icon in _mapIconOrder)
        {
            if (icon.LabelBox is not { } box || icon.Name is not { } name)
                continue;

            var bold = icon.Emphasized || icon.Priority >= ShuttleContacts.ImportantPriority;
            var titleWidth = MapMeasure(handle, name, bold).X;
            var x = ContactLabelLayout.AlignX(box, icon.LabelSide, titleWidth);
            MapText(handle, new Vector2(x, box.Top), name, icon.LabelColor, bold);

            if (icon.Grouped > 0)
            {
                var group = ContactHud.GroupText(icon.Grouped);
                var groupSize = MapMeasure(handle, group);
                var groupX = icon.LabelSide == ContactLabelLayout.Side.Left ? box.Left - groupSize.X : box.Right;
                MapText(handle, new Vector2(groupX, box.Top), group, HudPalette.TextDim);
            }
        }

        DrawMapInfo(handle);

        if (hovered != null && hovered.Entity != _mapInfoTarget)
            DrawMapHover(handle, hovered);

        DrawMapZoneLabels(handle);
        DrawMapNavigator(handle);
    }

    private bool MapLabelShown(MapIcon icon)
    {
        if (icon.Emphasized || icon.Entity != null && icon.Entity == _mapInfoTarget)
            return true;

        return MapLabelMode switch
        {
            0 => false,
            1 => MapGlyphs.Important(icon.Kind),
            _ => true,
        };
    }

    // -- скрытая подпись добавляется к ближайшей видимой: «Хранилище +3»
    private void GroupMapIcon(MapIcon icon)
    {
        MapIcon? leader = null;
        var best = MapGroupRadius * UIScale;
        foreach (var other in _mapIconOrder)
        {
            if (other == icon || other.LabelBox == null)
                continue;

            var distance = Vector2.Distance(other.Position, icon.Position);
            if (distance >= best)
                continue;

            leader = other;
            best = distance;
        }

        if (leader != null)
            leader.Grouped++;
    }

    private void DrawMapHover(DrawingHandleScreen handle, MapIcon icon)
    {
        // -- подпись уже видна: ничего не добавляем
        if (icon.LabelBox != null || icon.Name is not { } name)
            return;

        var distance = string.Empty;
        if (icon.Entity is { } entity && _shuttleEntity is { } shuttle && entity != shuttle && EntManager.EntityExists(shuttle))
            distance = ContactHud.Distance((_xformSystem.GetWorldPosition(entity) - _xformSystem.GetWorldPosition(shuttle)).Length());

        ContactHud.HoverTag(handle, _mapMonoFont!, icon.Area, name, distance, icon.LabelColor, new UIBox2(2f, 2f, PixelWidth - 2f, PixelHeight - 2f), UIScale);
    }
}
