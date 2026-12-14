using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Physics.Components;

namespace Content.Client.Shuttles.UI;

// LuaM
public partial class ShuttleNavControl
{
    private const float ScopeEdgeInset = 10f;
    private const int ScopeTextCacheLimit = 2048;
    private const float ScopeGroupRadius = 40f;
    private const float ScopeClickSlack = 5f;
    private const float ScopeLockTime = 0.25f;
    private static readonly TimeSpan ScopePanelRefresh = TimeSpan.FromSeconds(0.1);

    private enum ScopeKind : byte
    {
        Enemy,
        Target,
        Friendly,
        Neutral,
        Station,
    }

    private enum ScopeMarker : byte
    {
        None,
        Blip,
        Beacon,
        Star, // LuaM
        Reticle,
    }

    private sealed class ScopeContact
    {
        public EntityUid? Uid;
        public Vector2 Anchor;
        public UIBox2 Box;
        public float Distance;
        public string Name = string.Empty;
        public Color NameColor;
        public Color Color;
        public ScopeKind Kind;
        public ScopeMarker Marker;
        public MapGlyphKind Glyph;
        public int Priority;
        public bool ShowLabel;
        public bool Menu;
        public Box2? Hull;
        public bool Selected;
        public string? Company;
        public Vector2? Coords;

        public bool Outside;
        public bool Suppressed;
        public Vector2 Direction;
        public Vector2 Chevron;
        public UIBox2? LabelBox;
        public ContactLabelLayout.Side LabelSide;
        public int Grouped;
    }

    private Font? _scopeFont;
    private Font? _scopeNameFont;
    private Font? _scopeRingFont;
    private readonly Dictionary<string, Vector2> _scopeRingSizes = new();
    private string _scopeUnitM = string.Empty;
    private string _scopeUnitKm = string.Empty;
    private float _scopeTextScale = -1f;
    private readonly Dictionary<string, Vector2> _scopeTextSizes = new();
    private readonly Dictionary<string, Vector2> _scopeNameSizes = new();
    private readonly Dictionary<int, string> _scopeDistances = new();

    private readonly RadarPrimitiveBatch _scopeLines = new(DrawPrimitiveTopology.LineList);
    private readonly RadarPrimitiveBatch _scopeFills = new(DrawPrimitiveTopology.TriangleList);

    private readonly List<ScopeContact> _scopeContacts = new();
    private int _scopeContactCount;
    private readonly List<ScopeContact> _scopeOrder = new();
    private readonly ContactLabelLayout _scopeLayout = new();
    private (Vector2 Position, string Name, float Distance)? _scopeDockHover;

    // -- цель, выбранная кликом по радару (только у себя, сервер о ней не знает)
    private EntityUid? _scopeInspected;
    private EntityUid? _scopeDismissed;

    public ContactPanel? FocusPanel => _scopePanel.Entity != null ? _scopePanel : null;

    // -- выбор пилота кликом или крестиком; карта выбирает то же
    public event Action<EntityUid?>? OnInspect;

    public void DismissFocus()
    {
        _scopeDismissed = _scopeFocus;
        _scopeInspected = null;
        OnInspect?.Invoke(null);
    }

    // -- выбор пришёл с карты; цель вне радара ждёт, пока не появится
    public void Inspect(EntityUid? entity)
    {
        if (entity == null)
        {
            _scopeDismissed = _scopeFocus;
            _scopeInspected = null;
            return;
        }

        _scopeDismissed = null;
        _scopeInspected = entity;
    }
    private EntityUid? _scopeFocus;
    private TimeSpan _scopeFocusSince;
    private Vector2? _scopePressedAt;
    private readonly ContactPanel _scopePanel = new();
    private readonly Vector2[] _scopeArrow = new Vector2[4];

    private static readonly Comparison<ScopeContact> ScopeOrder = (a, b) =>
    {
        var priority = b.Priority.CompareTo(a.Priority);
        return priority != 0 ? priority : a.Distance.CompareTo(b.Distance);
    };

    private UIBox2 ScopeBounds
    {
        get
        {
            var inset = 4f * UIScale;
            return new UIBox2(inset, inset, PixelWidth - inset, PixelHeight - inset);
        }
    }

    private Vector2? ScopeMouse => _isMouseInside ? _lastMousePos * UIScale : null;

    // -- при прицеливании и стрельбе подсказки не всплывают
    private bool ScopeAiming => _isMouseDown || _gunneryControllables != null && _gunnerySelected.Count > 0;

    private void EnsureScopeFonts()
    {
        if (_scopeFont != null)
            return;

        var cache = IoCManager.Resolve<IResourceCache>();
        _scopeFont = LobbyHudStyles.MonoFont(cache, 9);
        _scopeNameFont = LobbyHudStyles.MonoMediumFont(cache, 10);
        _scopeRingFont = LobbyHudStyles.MonoFont(cache, 8);
        _scopeUnitM = Loc.GetString("shuttle-console-radar-unit-m");
        _scopeUnitKm = Loc.GetString("shuttle-console-radar-unit-km");
    }

    private void ResetScope()
    {
        EnsureScopeFonts();
        _scopeContactCount = 0;
        _scopeDockHover = null;

        if (_scopeTextScale != UIScale)
        {
            _scopeTextScale = UIScale;
            _scopeTextSizes.Clear();
            _scopeNameSizes.Clear();
            _scopeRingSizes.Clear();
        }
    }

    // -- тускнеет только строка дистанции у дальних контактов, имя и тег остаются яркими
    private static Color ScopeFade(Color color, float distance)
    {
        var t = Math.Clamp((distance - 1500f) / 23500f, 0f, 1f);
        return color.WithAlpha(color.A * (1f - 0.7f * t * t * (3f - 2f * t)));
    }

    private Vector2 ScopeMeasure(DrawingHandleScreen handle, string text, bool name = false)
    {
        var cache = name ? _scopeNameSizes : _scopeTextSizes;
        if (cache.TryGetValue(text, out var size))
            return size;

        if (cache.Count > ScopeTextCacheLimit)
            cache.Clear();

        size = handle.GetDimensions(name ? _scopeNameFont! : _scopeFont!, text, UIScale);
        cache[text] = size;
        return size;
    }

    private void ScopeText(DrawingHandleScreen handle, Vector2 position, string text, Color color, bool name = false)
    {
        handle.DrawString(name ? _scopeNameFont! : _scopeFont!, position, text, UIScale, color);
    }

    private string FormatScopeDistance(float distance)
    {
        var key = distance < 1000f
            ? (int) MathF.Round(distance)
            : 1_000_000 + (int) MathF.Round(distance / 100f);

        if (_scopeDistances.TryGetValue(key, out var text))
            return text;

        if (_scopeDistances.Count > ScopeTextCacheLimit)
            _scopeDistances.Clear();

        text = key < 1_000_000
            ? $"{key} {_scopeUnitM}"
            : $"{(key - 1_000_000) / 10f:0.0} {_scopeUnitKm}";
        _scopeDistances[key] = text;
        return text;
    }

    private ScopeContact AddScopeContact(Vector2 anchor, float distance, string name, Color nameColor, Color color, ScopeKind kind, ScopeMarker marker)
    {
        if (_scopeContactCount == _scopeContacts.Count)
            _scopeContacts.Add(new ScopeContact());

        var contact = _scopeContacts[_scopeContactCount++];
        var half = 4f * UIScale;
        contact.Uid = null;
        contact.Anchor = anchor;
        contact.Box = new UIBox2(anchor - new Vector2(half), anchor + new Vector2(half));
        contact.Distance = distance;
        contact.Name = name;
        contact.NameColor = nameColor;
        contact.Color = color;
        contact.Kind = kind;
        contact.Marker = marker;
        contact.Glyph = kind == ScopeKind.Station ? MapGlyphKind.Beacon : MapGlyphKind.Ship;
        contact.Priority = ShuttleContacts.Priority(contact.Glyph, kind == ScopeKind.Enemy, kind == ScopeKind.Target);
        contact.ShowLabel = true;
        contact.Menu = false;
        contact.Hull = null;
        contact.Selected = false;
        contact.Company = null;
        contact.Coords = null;
        contact.Outside = false;
        contact.Suppressed = false;
        contact.LabelBox = null;
        contact.LabelSide = ContactLabelLayout.Side.Right;
        contact.Grouped = 0;
        return contact;
    }

    private void AddScopeTarget(Matrix3x2 worldToView, Vector2 radarPos)
    {
        if (HideTarget || Target is not { } target)
            return;

        var targetEntity = EntManager.GetEntity(TargetEntity);
        var name = targetEntity != EntityUid.Invalid && EntManager.TryGetComponent<MetaDataComponent>(targetEntity, out var meta)
            ? meta.EntityName
            : Loc.GetString("shuttle-console-target-name");

        var onContact = false;
        for (var i = 0; i < _scopeContactCount; i++)
        {
            onContact |= _scopeContacts[i].Uid == targetEntity && targetEntity != EntityUid.Invalid;
        }

        var contact = AddScopeContact(Vector2.Transform(target, worldToView), Vector2.Distance(target, radarPos), name,
            HudPalette.Good, HudPalette.Good, ScopeKind.Target, ScopeMarker.Reticle);
        contact.ShowLabel = !onContact;
        contact.Selected = !onContact;
        contact.Coords = HideCoords ? null : target;
    }

    private const float ScopeRingFirst = 64f;
    private const float ScopeRingLast = 16384f;
    private const float ScopeRingMinPixels = 32f;

    private void DrawScopeGrid(DrawingHandleScreen handle, Angle rotation)
    {
        var center = MidPointVector;
        var corner = MathF.Max(
            MathF.Max(Vector2.Distance(center, Vector2.Zero), Vector2.Distance(center, new Vector2(PixelWidth, 0f))),
            MathF.Max(Vector2.Distance(center, new Vector2(0f, PixelHeight)), Vector2.Distance(center, (Vector2) PixelSize)));
        var gray = Color.FromHex("#9AA3A6");

        for (var distance = ScopeRingFirst; distance <= ScopeRingLast; distance *= 2f)
        {
            var radius = distance * MinimapScale;
            if (radius < ScopeRingMinPixels * UIScale)
                continue;
            if (radius > corner)
                break;

            handle.DrawCircle(center, radius, gray.WithAlpha(0.35f), false);
        }

        var lines = _scopeLines.Get(gray.WithAlpha(0.14f));
        var start = 16f * MinimapScale;
        for (var deg = 0; deg < 360; deg += 30)
        {
            var dir = GetAzimuthDirection(rotation, deg);
            lines.Add(center + dir * start);
            lines.Add(center + dir * corner);
        }

        _scopeLines.Draw(handle);

        // -- Подписи колец столбиком прямо над центром, справа от вертикальной линии
        var bounds = ScopeBounds;
        for (var distance = ScopeRingFirst; distance <= ScopeRingLast; distance *= 2f)
        {
            var radius = distance * MinimapScale;
            if (radius < ScopeRingMinPixels * UIScale)
                continue;
            if (radius > corner)
                break;

            var text = FormatScopeDistance(distance);
            if (!_scopeRingSizes.TryGetValue(text, out var size))
            {
                size = handle.GetDimensions(_scopeRingFont!, text, UIScale);
                _scopeRingSizes[text] = size;
            }

            var position = new Vector2(center.X + 3f * UIScale, center.Y - radius - size.Y);
            var box = UIBox2.FromDimensions(position, size);
            if (box.Left < bounds.Left || box.Top < bounds.Top + 24f * UIScale || box.Right > bounds.Right || box.Bottom > bounds.Bottom)
                continue;

            handle.DrawString(_scopeRingFont!, position, text, UIScale, gray.WithAlpha(0.32f));
        }
    }

    private void DrawScopeMarker(ScopeContact contact)
    {
        var p = contact.Anchor;
        var s = 3.5f * UIScale;
        switch (contact.Marker)
        {
            case ScopeMarker.Blip:
            {
                var fills = _scopeFills.Get(contact.Color);
                fills.Add(p + new Vector2(0f, -s));
                fills.Add(p + new Vector2(s, 0f));
                fills.Add(p + new Vector2(0f, s));
                fills.Add(p + new Vector2(0f, -s));
                fills.Add(p + new Vector2(0f, s));
                fills.Add(p + new Vector2(-s, 0f));
                break;
            }
            case ScopeMarker.Star: // LuaM
            case ScopeMarker.Beacon:
            {
                var lines = _scopeLines.Get(contact.Color);
                var top = p + new Vector2(0f, -s - 1f);
                var right = p + new Vector2(s + 1f, 0f);
                var bottom = p + new Vector2(0f, s + 1f);
                var left = p + new Vector2(-s - 1f, 0f);
                lines.Add(top); lines.Add(right);
                lines.Add(right); lines.Add(bottom);
                lines.Add(bottom); lines.Add(left);
                lines.Add(left); lines.Add(top);
                break;
            }
            case ScopeMarker.Reticle:
            {
                var lines = _scopeLines.Get(contact.Color);
                var r = 6f * UIScale;
                var l = 3f * UIScale;
                for (var i = 0; i < 4; i++)
                {
                    var sx = i % 2 == 0 ? -1f : 1f;
                    var sy = i < 2 ? -1f : 1f;
                    var corner = p + new Vector2(sx * r, sy * r);
                    lines.Add(corner); lines.Add(corner - new Vector2(sx * l, 0f));
                    lines.Add(corner); lines.Add(corner - new Vector2(0f, sy * l));
                }

                break;
            }
        }
    }

    private Vector2 ScopeLabelSize(DrawingHandleScreen handle, ScopeContact contact, out Vector2 nameSize, out Vector2 distanceSize)
    {
        nameSize = ScopeMeasure(handle, contact.Name, true);
        distanceSize = ScopeMeasure(handle, FormatScopeDistance(contact.Distance));
        return new Vector2(MathF.Max(nameSize.X, distanceSize.X), nameSize.Y + distanceSize.Y);
    }

    private void DrawScopeContacts(DrawingHandleScreen handle)
    {
        var center = MidPointVector;
        var bounds = ScopeBounds;
        var edge = new Vector2(MathF.Max(0f, PixelWidth * 0.5f - ScopeEdgeInset * UIScale), MathF.Max(0f, PixelHeight * 0.5f - ScopeEdgeInset * UIScale));
        var mouse = ScopeMouse;
        var gap = 4f * UIScale;

        _scopeOrder.Clear();
        _scopeLayout.Begin(bounds);

        for (var i = 0; i < _scopeContactCount; i++)
        {
            var contact = _scopeContacts[i];
            var offset = contact.Anchor - center;
            var length = offset.Length();
            contact.Outside = MathF.Abs(offset.X) > edge.X || MathF.Abs(offset.Y) > edge.Y;
            contact.Direction = length > 0.001f ? offset / length : new Vector2(0f, -1f);
            var reachX = MathF.Abs(contact.Direction.X) > 0.0001f ? edge.X / MathF.Abs(contact.Direction.X) : float.MaxValue;
            var reachY = MathF.Abs(contact.Direction.Y) > 0.0001f ? edge.Y / MathF.Abs(contact.Direction.Y) : float.MaxValue;
            contact.Chevron = center + contact.Direction * MathF.Min(reachX, reachY);
            contact.Suppressed = contact.Outside && !ShowIFFDetailed;
            if (contact.Suppressed)
                continue;

            _scopeOrder.Add(contact);

            if (contact.Outside)
            {
                var dir = contact.Direction;
                var side = new Vector2(-dir.Y, dir.X);
                var s = 5f * UIScale;
                var fills = _scopeFills.Get(contact.Color);
                fills.Add(contact.Chevron + dir * s);
                fills.Add(contact.Chevron - dir * s * 0.5f + side * s * 0.8f);
                fills.Add(contact.Chevron - dir * s * 0.5f - side * s * 0.8f);
                continue;
            }

            DrawScopeMarker(contact);
            if (contact.Marker != ScopeMarker.None)
                _scopeLayout.Reserve(contact.Box);
        }

        _scopeFills.Draw(handle);
        _scopeLines.Draw(handle);

        _scopeOrder.Sort(ScopeOrder);

        // -- сначала раскладка: важные подписи первыми, остальные прячутся или уходят в «+N» к соседу
        foreach (var contact in _scopeOrder)
        {
            if (!contact.ShowLabel || contact.Name.Length == 0)
                continue;

            var important = contact.Priority >= ShuttleContacts.ImportantPriority;
            var size = ScopeLabelSize(handle, contact, out var nameSize, out _);

            if (contact.Outside)
            {
                PlaceScopeEdgeLabel(contact, size, center);
                continue;
            }

            // LuaM: keep the name centred above the star marker and the range below it.
            if (contact.Marker == ScopeMarker.Star)
            {
                var top = contact.Anchor.Y - gap - nameSize.Y;
                var box = UIBox2.FromDimensions(new Vector2(contact.Anchor.X - size.X * 0.5f, top), size + new Vector2(0f, gap * 2f));
                if (_scopeLayout.InBounds(box))
                {
                    _scopeLayout.Reserve(box);
                    contact.LabelBox = box;
                    contact.LabelSide = ContactLabelLayout.Side.Above;
                    continue;
                }
            }

            if (_scopeLayout.TryPlace(contact.Box, size, gap, important, out var placed, out var labelSide))
            {
                contact.LabelBox = placed;
                contact.LabelSide = labelSide;
                continue;
            }

            GroupScopeContact(contact);
        }

        foreach (var contact in _scopeOrder)
        {
            if (contact.LabelBox is { } box)
                DrawScopeLabel(handle, contact, box);
        }

        ScopeContact? hovered = null;
        var hoveredDistance = float.MaxValue;
        for (var i = 0; i < _scopeContactCount; i++)
        {
            var contact = _scopeContacts[i];
            if (contact.Suppressed)
                continue;

            var point = contact.Outside ? contact.Chevron : contact.Anchor;

            if (contact.Menu && contact.Uid is { } uid)
            {
                var label = contact.LabelBox ?? new UIBox2(point, point);
                AddRadarMenuTarget(uid, point / UIScale, label.TopLeft / UIScale, label.Size / UIScale, contact.Outside ? null : contact.Hull);
            }

            if (mouse is not { } m)
                continue;

            var distance = (m - point).Length();
            var hit = distance <= 10f * UIScale
                      || contact.LabelBox?.Contains(m) == true
                      || !contact.Outside && contact.Box.Contains(m);
            if (hit && distance < hoveredDistance)
            {
                hovered = contact;
                hoveredDistance = distance;
            }
        }

        DrawScopeFocus(handle, bounds);

        if (hovered != null && !ScopeAiming && (hovered.Uid == null || hovered.Uid != _scopeFocus))
            DrawScopeHover(handle, hovered, bounds);

        if (_scopeDockHover is { } dock)
            DrawScopeDockLabel(handle, dock.Position, dock.Name);
    }

    private void PlaceScopeEdgeLabel(ScopeContact contact, Vector2 block, Vector2 center)
    {
        var chevron = contact.Chevron;
        var inwardX = chevron.X > center.X ? -1f : 1f;
        var inwardY = chevron.Y > center.Y ? -1f : 1f;
        var near = 9f * UIScale;
        var bounds = _scopeLayout.Bounds;
        for (var option = 0; option < 4; option++)
        {
            var topLeft = option switch
            {
                0 => new Vector2(inwardX > 0 ? chevron.X + near : chevron.X - near - block.X, chevron.Y - block.Y * 0.5f),
                1 => new Vector2(inwardX > 0 ? chevron.X - near - block.X : chevron.X + near, chevron.Y - block.Y * 0.5f),
                2 => new Vector2(chevron.X - block.X * 0.5f, inwardY > 0 ? chevron.Y + near : chevron.Y - near - block.Y),
                _ => new Vector2(inwardX > 0 ? chevron.X + near : chevron.X - near - block.X, inwardY > 0 ? chevron.Y + near : chevron.Y - near - block.Y),
            };
            topLeft = Vector2.Clamp(topLeft, bounds.TopLeft, Vector2.Max(bounds.TopLeft, bounds.BottomRight - block));
            var box = UIBox2.FromDimensions(topLeft, block);
            if (!_scopeLayout.Fits(box))
                continue;

            _scopeLayout.Reserve(box);
            contact.LabelBox = box;
            contact.LabelSide = box.Center.X < chevron.X ? ContactLabelLayout.Side.Left : ContactLabelLayout.Side.Right;
            return;
        }
    }

    // -- скрытая подпись добавляется к ближайшей видимой: «Станция +2»
    private void GroupScopeContact(ScopeContact contact)
    {
        ScopeContact? leader = null;
        var best = ScopeGroupRadius * UIScale;
        foreach (var other in _scopeOrder)
        {
            if (other == contact || other.LabelBox == null || other.Outside)
                continue;

            var distance = Vector2.Distance(other.Anchor, contact.Anchor);
            if (distance >= best)
                continue;

            leader = other;
            best = distance;
        }

        if (leader != null)
            leader.Grouped++;
    }

    private void DrawScopeLabel(DrawingHandleScreen handle, ScopeContact contact, UIBox2 box)
    {
        var size = ScopeLabelSize(handle, contact, out var nameSize, out var distanceSize);
        var distance = FormatScopeDistance(contact.Distance);
        var titleWidth = nameSize.X;
        var groupText = contact.Grouped > 0 ? ContactHud.GroupText(contact.Grouped) : null;
        var groupWidth = groupText != null ? ScopeMeasure(handle, groupText).X : 0f;

        var titleX = ContactLabelLayout.AlignX(box, contact.LabelSide, titleWidth);
        var distanceX = ContactLabelLayout.AlignX(box, contact.LabelSide, distanceSize.X + groupWidth);

        ScopeText(handle, new Vector2(titleX, box.Top), contact.Name, contact.NameColor, true);

        var distanceY = contact.Marker == ScopeMarker.Star ? contact.Anchor.Y + 4f * UIScale : box.Top + nameSize.Y;
        ScopeText(handle, new Vector2(distanceX, distanceY), distance, ScopeFade(HudPalette.TextDim, contact.Distance));
        if (groupText != null)
            ScopeText(handle, new Vector2(distanceX + distanceSize.X, distanceY), groupText, HudPalette.Text);
    }

    private void DrawScopeHover(DrawingHandleScreen handle, ScopeContact contact, UIBox2 bounds)
    {
        // -- подпись уже видна: ничего не добавляем
        if (contact.LabelBox != null || contact.Name.Length == 0)
            return;

        var area = contact.Outside ? new UIBox2(contact.Chevron, contact.Chevron) : contact.Box;
        ContactHud.HoverTag(handle, _scopeFont!, area, contact.Name, FormatScopeDistance(contact.Distance), contact.NameColor, bounds, UIScale);
    }

    private ScopeContact? FindScopeContact(EntityUid uid)
    {
        for (var i = 0; i < _scopeContactCount; i++)
        {
            var contact = _scopeContacts[i];
            if (contact.Uid == uid && !contact.Suppressed)
                return contact;
        }

        return null;
    }

    // -- рамка-прицел у выбранной цели и панель с её данными в углу
    private void DrawScopeFocus(DrawingHandleScreen handle, UIBox2 bounds)
    {
        ScopeContact? focus = null;
        if (_scopeInspected is { } inspected)
        {
            focus = FindScopeContact(inspected);
            if (focus == null && !EntManager.EntityExists(inspected))
                _scopeInspected = null;
        }

        if (focus == null)
        {
            for (var i = 0; i < _scopeContactCount; i++)
            {
                var contact = _scopeContacts[i];
                if (contact.Selected && !contact.Suppressed && contact.Uid != _scopeDismissed)
                {
                    focus = contact;
                    break;
                }
            }
        }

        var focusUid = focus?.Uid;
        if (focusUid != _scopeFocus || focus == null && _scopePanel.Entity != null)
        {
            _scopeFocus = focusUid;
            _scopeFocusSince = Timing.RealTime;
            _scopePanel.Clear();
        }

        if (focus == null)
            return;

        var accent = focus.Kind == ScopeKind.Enemy ? HudPalette.Bad : MapGlyphs.SelectColor;
        var lockIn = ContactHud.LockIn(Timing.RealTime - _scopeFocusSince, ScopeLockTime);

        if (focus.Outside)
            ContactHud.EdgeArrow(handle, focus.Chevron, focus.Direction, accent, UIScale, _scopeArrow);
        else
            ContactHud.Reticle(handle, focus.Box, accent, UIScale, lockIn);

        if (focus.Uid == null)
            return;

        var now = Timing.RealTime;
        if (now >= _scopePanel.NextRefresh)
        {
            _scopePanel.NextRefresh = now + ScopePanelRefresh;
            BuildScopePanel(focus, accent);
        }

        // -- the panel itself is shown by the target block in the console column
    }

    private void BuildScopePanel(ScopeContact focus, Color accent)
    {
        var panel = _scopePanel;
        panel.Rows.Clear();
        panel.Entity = focus.Uid;
        panel.Title = focus.Name.Length > 0 ? focus.Name : "?";
        // -- как на карте: категория, значок и имя в цвете объекта
        var glyph = focus.Uid is { } uid ? MapGlyphs.Classify(EntManager, uid, null, false) : focus.Glyph;
        panel.Kind = Loc.GetString(MapGlyphs.CategoryName(MapGlyphs.Category(glyph))).ToUpperInvariant();
        panel.Accent = MapGlyphs.KindColor(glyph, focus.Name) ?? focus.NameColor;
        panel.Glyph = glyph;

        if (focus.Company != null)
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-company"), focus.Company, focus.NameColor));
        panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-range"), FormatScopeDistance(focus.Distance), null));
        if (focus.Coords is { } coords)
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-coords"), $"{coords.X:0}, {coords.Y:0}", null));
        if (focus.Marker != ScopeMarker.Blip && EntManager.TryGetComponent<PhysicsComponent>(focus.Uid, out var physics))
        {
            panel.Rows.Add(new ContactPanel.Row(Loc.GetString("shuttle-map-info-speed"),
                Loc.GetString("shuttle-map-info-speed-value", ("speed", physics.LinearVelocity.Length().ToString("0.0"))), null));
        }
    }

    public static string ContactKindKey(MapGlyphKind kind)
    {
        return kind switch
        {
            MapGlyphKind.Self => "shuttle-map-info-kind-self",
            MapGlyphKind.Station => "shuttle-map-info-kind-station",
            MapGlyphKind.Outpost => "shuttle-map-info-kind-outpost",
            MapGlyphKind.Event => "shuttle-map-info-kind-event",
            MapGlyphKind.Planet => "shuttle-map-info-kind-planet",
            MapGlyphKind.Ship => "shuttle-map-info-kind-ship",
            MapGlyphKind.Beacon => "shuttle-contact-kind-poi",
            MapGlyphKind.Debris => "shuttle-map-info-kind-debris",
            _ => "shuttle-map-info-kind-unknown",
        };
    }

    // -- клик по контакту выбирает его, клик мимо снимает выбор; при выбранном оружии клик стреляет, а не выбирает
    private void ScopePress(Vector2 pixel)
    {
        _scopePressedAt = pixel;
    }

    private void ScopeRelease(Vector2 pixel)
    {
        if (_scopePressedAt is not { } pressed)
            return;

        _scopePressedAt = null;
        if ((pixel - pressed).Length() > ScopeClickSlack * UIScale || _gunneryControllables != null && _gunnerySelected.Count > 0)
            return;

        EntityUid? best = null;
        var bestDistance = float.MaxValue;
        for (var i = 0; i < _scopeContactCount; i++)
        {
            var contact = _scopeContacts[i];
            if (contact.Suppressed || contact.Uid is not { } uid)
                continue;

            var point = contact.Outside ? contact.Chevron : contact.Anchor;
            var distance = (pixel - point).Length();
            var hit = distance <= 10f * UIScale
                      || contact.LabelBox?.Contains(pixel) == true
                      || !contact.Outside && contact.Box.Contains(pixel);
            if (!hit || distance >= bestDistance)
                continue;

            best = uid;
            bestDistance = distance;
        }

        if (best != null)
            _scopeDismissed = null;
        _scopeInspected = best;
        OnInspect?.Invoke(best);
    }

    private void DrawScopeDockLabel(DrawingHandleScreen handle, Vector2 position, string name)
    {
        var size = ScopeMeasure(handle, name);
        var pad = 3f * UIScale;
        var origin = position + new Vector2(8f * UIScale, -size.Y * 0.5f - pad);
        var box = UIBox2.FromDimensions(origin, size + new Vector2(pad * 2f));
        handle.DrawRect(box, HudPalette.Background.WithAlpha(0.94f));
        handle.DrawRect(box, HudPalette.Border, false);
        ScopeText(handle, origin + new Vector2(pad), name, HudPalette.Text);
    }
}
