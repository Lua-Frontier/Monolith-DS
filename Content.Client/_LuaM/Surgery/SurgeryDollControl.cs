// LuaM: surgery window rework - clickable patient doll
using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Client.Clickable;
using Content.Client.Stylesheets;
using Content.Shared.Body.Part;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Robust.Shared.Utility;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.Utility;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Surgery;

public sealed partial class SurgeryDollControl : Control
{
    [Dependency] private IEntityManager _entMan = default!;
    [Dependency] private IClickMapManager _clickMap = default!;
    [Dependency] private ILocalizationManager _loc = default!;
    [Dependency] private MarkingManager _markings = default!;

    private const int Sub = 2;
    private const float CellWorld = 1f / (EyeManager.PixelsPerMeter * Sub);
    private const int MaxGrid = 384;
    private const int ClothingReach = 6 * Sub;
    private const int HoleCells = 16 * Sub * Sub;
    private const float FitMargin = 0.9f;
    private const float RefreshInterval = 1f;

    private const float TopPad = 24;
    private const float BottomPad = 10;
    private const float EdgeMargin = 10;
    private const float CalloutGap = 12;
    private const float CalloutSpacing = 3;

    private static readonly Color HoverFill = new(1f, 1f, 1f, 0.16f);
    private static readonly Color HoverOutline = new(1f, 1f, 1f, 0.45f);
    private static readonly Color SelectedFill = HudPalette.Fg.WithAlpha(0.3f);
    private static readonly Color SelectedOutline = HudPalette.Fg;
    private static readonly Color LeaderColor = HudPalette.Cream.WithAlpha(0.6f);

    private readonly List<EntityUid> _parts = new();
    private readonly List<PartShape> _shapes = new();
    private readonly Dictionary<EntityUid, string> _names = new();
    private readonly HashSet<EntityUid> _started = new();
    private readonly Callout _selectedCallout = new();
    private readonly Callout _hoverCallout = new();
    private EntityUid? _selected;
    private int[] _owner = Array.Empty<int>();
    private int _width;
    private int _height;
    private Vector2 _gridTopLeft;
    private Vector2 _fitCenter;
    private Vector2 _fitSize;

    private EntityUid? _body;
    private EntityUid? _copy;
    private float _refreshTimer;

    public EntityUid? Hovered { get; private set; }
    public EntityUid? Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            UpdateCallouts();
        }
    }

    public event Action<EntityUid>? PartClicked;
    public event Action<EntityUid?>? HoverChanged;

    public SurgeryDollControl()
    {
        IoCManager.InjectDependencies(this);
        MouseFilter = MouseFilterMode.Stop;
        MinSize = new Vector2(240, 260);
        RectClipContent = true;
        AddChild(_selectedCallout);
        AddChild(_hoverCallout);
    }

    // Parts with a started but unfinished surgery, their callout lamps turn yellow
    public void SetStarted(IEnumerable<EntityUid> parts)
    {
        _started.Clear();
        _started.UnionWith(parts);
        UpdateCallouts();
    }

    public bool HasZone(EntityUid part)
    {
        var index = _parts.IndexOf(part);
        return index >= 0 && index < _shapes.Count && _shapes[index].Cells > 0;
    }

    public void Rebuild(EntityUid body, IEnumerable<EntityUid> parts)
    {
        _body = body;
        _names.Clear();
        _parts.Clear();
        _parts.AddRange(parts);
        Refresh();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_body == null)
            return;

        _refreshTimer += args.DeltaSeconds;
        if (_refreshTimer >= RefreshInterval || _copy == null)
            Refresh();
    }

    protected override void ExitedTree()
    {
        base.ExitedTree();
        DeleteCopy();
    }

    private void DeleteCopy()
    {
        if (_copy is { } copy && !_entMan.Deleted(copy))
            _entMan.DeleteEntity(copy);
        _copy = null;
    }

    private void Refresh()
    {
        _refreshTimer = 0;
        if (_body is not { } body || !_entMan.TryGetComponent(body, out SpriteComponent? source))
        {
            DeleteCopy();
            ClearZones();
            return;
        }

        var sprites = _entMan.System<SpriteSystem>();
        if (_copy == null || _entMan.Deleted(_copy.Value))
            _copy = _entMan.Spawn(null, MapCoordinates.Nullspace);

        var copy = _copy.Value;
        var sprite = _entMan.EnsureComponent<SpriteComponent>(copy);
        sprites.CopySprite((body, source), (copy, sprite));
        sprites.SetRotation((copy, sprite), Angle.Zero);
        BuildZones(sprites, (copy, sprite));
    }

    private void ClearZones()
    {
        _owner = Array.Empty<int>();
        _width = _height = 0;
        _shapes.Clear();
        SyncCallouts();
    }

    private void BuildZones(SpriteSystem sprites, Entity<SpriteComponent> sprite)
    {
        var keyToPart = new Dictionary<HumanoidVisualLayers, (int Part, bool Extra)>();
        for (var i = 0; i < _parts.Count; i++)
        {
            if (!_entMan.TryGetComponent(_parts[i], out BodyPartComponent? part))
                continue;

            foreach (var key in LayersFor(part.PartType, part.Symmetry))
                keyToPart[key] = (i, false);

            foreach (var key in ExtraLayersFor(part.PartType, part.Symmetry))
                keyToPart[key] = (i, true);
        }

        var layerToPart = new Dictionary<int, (int Part, bool Extra)>();
        foreach (var (key, owner) in keyToPart)
        {
            if (sprites.LayerMapTryGet(sprite.AsNullable(), key, out var index, false))
                layerToPart[index] = owner;
        }

        // Markings sit in layers of their own and hang over the body like hair: leg vines must not take the torso.
        // Only a part drawn by markings alone (IPC limbs, most tails) gets its zone from them
        if (_body is { } body && _entMan.TryGetComponent(body, out HumanoidAppearanceComponent? humanoid))
        {
            foreach (var markings in humanoid.MarkingSet.Markings.Values)
            {
                foreach (var marking in markings)
                {
                    if (!_markings.TryGetMarking(marking, out var proto)
                        || !keyToPart.TryGetValue(proto.BodyPart, out var owner))
                        continue;

                    foreach (var markingSprite in proto.Sprites)
                    {
                        if (markingSprite is SpriteSpecifier.Rsi rsi
                            && sprites.LayerMapTryGet(sprite.AsNullable(), $"{proto.ID}-{rsi.RsiState}", out var index, false))
                            layerToPart[index] = (owner.Part, true);
                    }
                }
            }
        }

        var layers = new List<LayerSample>();
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        var layerIndex = 0;
        foreach (var spriteLayer in sprite.Comp.AllLayers)
        {
            var index = layerIndex++;
            if (spriteLayer is not SpriteComponent.Layer layer
                || !layer.Visible
                || layer.Blank
                || layer.CopyToShaderParameters != null)
                continue;

            Func<Vector2i, bool> occluding;
            Vector2i size;
            if (layer.ActualRsi is { } rsi && rsi.TryGetState(layer.State, out var state))
            {
                var dir = Direction.South.Convert(state.RsiDirections).OffsetRsiDir(layer.DirOffset);
                var frame = layer.AnimationFrame;
                var stateId = layer.State;
                size = state.Size;
                occluding = pos => _clickMap.IsOccludingExact(rsi, stateId, dir, frame, pos);
            }
            else if (layer.Texture is { } texture)
            {
                size = texture.Size;
                occluding = pos => _clickMap.IsOccludingExact(texture, pos);
            }
            else
            {
                continue;
            }

            layer.GetLayerDrawMatrix(RsiDirection.South, out var layerMatrix);
            var toWorld = Matrix3x2.Multiply(layerMatrix, sprite.Comp.LocalMatrix);
            if (!Matrix3x2.Invert(toWorld, out var toLocal))
                continue;

            var half = (Vector2) size / (2f * EyeManager.PixelsPerMeter);
            foreach (var corner in new[] { -half, half, new Vector2(-half.X, half.Y), new Vector2(half.X, -half.Y) })
            {
                var world = Vector2.Transform(corner, toWorld);
                min = Vector2.Min(min, world);
                max = Vector2.Max(max, world);
            }

            var owner = layerToPart.TryGetValue(index, out var mapped) ? mapped : (Part: -1, Extra: false);
            layers.Add(new LayerSample(owner.Part, owner.Extra, size, toLocal, occluding));
        }

        if (layers.Count == 0)
        {
            ClearZones();
            return;
        }

        _width = Math.Clamp((int) MathF.Ceiling((max.X - min.X) / CellWorld), 1, MaxGrid);
        _height = Math.Clamp((int) MathF.Ceiling((max.Y - min.Y) / CellWorld), 1, MaxGrid);
        _gridTopLeft = new Vector2(min.X, max.Y);
        _owner = new int[_width * _height];
        Array.Fill(_owner, -1);
        var covered = new bool[_width * _height];
        var extras = new int[_width * _height];

        for (var y = 0; y < _height; y++)
        {
            for (var x = 0; x < _width; x++)
            {
                var world = _gridTopLeft + new Vector2((x + 0.5f) * CellWorld, -(y + 0.5f) * CellWorld);
                var cell = y * _width + x;
                var extra = -1;
                foreach (var layer in layers)
                {
                    var local = Vector2.Transform(world, layer.ToLocal) * EyeManager.PixelsPerMeter;
                    var pixel = new Vector2i(
                        (int) MathF.Floor(local.X + layer.Size.X / 2f),
                        (int) MathF.Floor(layer.Size.Y / 2f - local.Y));

                    if (!layer.Occluding(pixel))
                        continue;

                    covered[cell] = true;
                    if (layer.Part < 0)
                        continue;

                    if (layer.Extra)
                        extra = layer.Part;
                    else
                        _owner[cell] = layer.Part;
                }

                extras[cell] = extra;
            }
        }

        ClaimBare(extras);
        AttachLoose(covered, extras);
        FillHoles();
        BuildShapes();
    }

    // A part with no limb layer of its own is drawn by its overhanging layers alone
    private void ClaimBare(int[] extras)
    {
        var limb = new bool[_parts.Count];
        foreach (var owner in _owner)
        {
            if (owner >= 0)
                limb[owner] = true;
        }

        for (var i = 0; i < _owner.Length; i++)
        {
            if (_owner[i] < 0 && extras[i] >= 0 && !limb[extras[i]])
                _owner[i] = extras[i];
        }
    }

    // Clothing, hair, vines and eye dots go to the nearest limb: clothing only near the body,
    // overhanging layers of a part as far as they reach
    private void AttachLoose(bool[] covered, int[] extras)
    {
        var distance = new int[_owner.Length];
        var queue = new Queue<int>();
        for (var i = 0; i < _owner.Length; i++)
        {
            if (_owner[i] >= 0)
                queue.Enqueue(i);
        }

        while (queue.TryDequeue(out var cell))
        {
            var x = cell % _width;
            var y = cell / _width;
            Spread(x - 1, y);
            Spread(x + 1, y);
            Spread(x, y - 1);
            Spread(x, y + 1);

            void Spread(int nx, int ny)
            {
                if (nx < 0 || ny < 0 || nx >= _width || ny >= _height)
                    return;

                var next = ny * _width + nx;
                if (!covered[next] || _owner[next] >= 0)
                    return;

                var step = distance[cell] + 1;
                if (step > ClothingReach && extras[next] < 0)
                    return;

                _owner[next] = _owner[cell];
                distance[next] = step;
                queue.Enqueue(next);
            }
        }
    }

    // Small see-through gaps inside the silhouette belong to the part around them,
    // gaps open to the outside (between the legs, under the arms) stay empty
    private void FillHoles()
    {
        var outside = new bool[_owner.Length];
        var queue = new Queue<int>();
        for (var x = 0; x < _width; x++)
        {
            Mark(x, 0);
            Mark(x, _height - 1);
        }

        for (var y = 0; y < _height; y++)
        {
            Mark(0, y);
            Mark(_width - 1, y);
        }

        while (queue.TryDequeue(out var cell))
        {
            var x = cell % _width;
            var y = cell / _width;
            Mark(x - 1, y);
            Mark(x + 1, y);
            Mark(x, y - 1);
            Mark(x, y + 1);
        }

        var seen = new bool[_owner.Length];
        var hole = new List<int>();
        for (var start = 0; start < _owner.Length; start++)
        {
            if (_owner[start] >= 0 || outside[start] || seen[start])
                continue;

            hole.Clear();
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.TryDequeue(out var cell))
            {
                hole.Add(cell);
                var x = cell % _width;
                var y = cell / _width;
                Visit(x - 1, y);
                Visit(x + 1, y);
                Visit(x, y - 1);
                Visit(x, y + 1);
            }

            if (hole.Count > HoleCells)
                continue;

            // the gap grows from its rim inwards, each cell takes the part it is closest to
            foreach (var cell in hole)
            {
                if (Rim(cell) >= 0)
                    queue.Enqueue(cell);
            }

            while (queue.TryDequeue(out var cell))
            {
                if (_owner[cell] >= 0)
                    continue;

                _owner[cell] = Rim(cell);
                var x = cell % _width;
                var y = cell / _width;
                Inward(x - 1, y);
                Inward(x + 1, y);
                Inward(x, y - 1);
                Inward(x, y + 1);
            }
        }

        void Mark(int x, int y)
        {
            if (x < 0 || y < 0 || x >= _width || y >= _height)
                return;

            var cell = y * _width + x;
            if (outside[cell] || _owner[cell] >= 0)
                return;

            outside[cell] = true;
            queue.Enqueue(cell);
        }

        void Visit(int x, int y)
        {
            var cell = y * _width + x;
            if (_owner[cell] >= 0 || seen[cell])
                return;

            seen[cell] = true;
            queue.Enqueue(cell);
        }

        void Inward(int x, int y)
        {
            var cell = y * _width + x;
            if (_owner[cell] < 0)
                queue.Enqueue(cell);
        }

        int Rim(int cell)
        {
            var x = cell % _width;
            var y = cell / _width;
            var owner = OwnerAt(x - 1, y);
            if (owner < 0)
                owner = OwnerAt(x + 1, y);
            if (owner < 0)
                owner = OwnerAt(x, y - 1);
            if (owner < 0)
                owner = OwnerAt(x, y + 1);
            return owner;
        }
    }

    private void BuildShapes()
    {
        _shapes.Clear();
        for (var i = 0; i < _parts.Count; i++)
            _shapes.Add(new PartShape());

        var min = new Vector2i(int.MaxValue, int.MaxValue);
        var max = new Vector2i(int.MinValue, int.MinValue);
        for (var y = 0; y < _height; y++)
        {
            var x = 0;
            while (x < _width)
            {
                var owner = _owner[y * _width + x];
                var start = x;
                while (x < _width && _owner[y * _width + x] == owner)
                    x++;

                if (owner < 0)
                    continue;

                var shape = _shapes[owner];
                shape.Cells += x - start;
                shape.Anchor += new Vector2((start + x) / 2f, y + 0.5f) * (x - start);
                shape.Fill.Add(new Box2i(start, y, x, y + 1));
                min = Vector2i.ComponentMin(min, new Vector2i(start, y));
                max = Vector2i.ComponentMax(max, new Vector2i(x, y + 1));
            }
        }

        for (var y = 0; y <= _height; y++)
        {
            AddEdges(_width, x => OwnerAt(x, y - 1), x => OwnerAt(x, y), (a, b) => new Box2i(a, y, b, y));
        }

        for (var x = 0; x <= _width; x++)
        {
            AddEdges(_height, y => OwnerAt(x - 1, y), y => OwnerAt(x, y), (a, b) => new Box2i(x, a, x, b));
        }

        if (min.X == int.MaxValue)
        {
            _fitCenter = new Vector2(_width, _height) / 2f;
            _fitSize = new Vector2(_width, _height);
        }
        else
        {
            _fitCenter = (Vector2) (min + max) / 2f;
            _fitSize = max - min;
        }

        foreach (var shape in _shapes)
        {
            if (shape.Cells > 0)
                shape.Anchor /= shape.Cells;
        }

        SyncCallouts();
    }

    private void SyncCallouts()
    {
        UpdateCallouts();
    }

    // "Пр. кисть" instead of "правая кисть дионы": the species does not fit beside the doll
    public string? ShortName(EntityUid part)
    {
        if (!_entMan.TryGetComponent(part, out BodyPartComponent? comp))
            return null;

        var key = $"luam-surgery-part-{comp.PartType.ToString().ToLowerInvariant()}";
        if (comp.Symmetry != BodyPartSymmetry.None)
            key += $"-{comp.Symmetry.ToString().ToLowerInvariant()}";

        return _loc.TryGetString(key, out var name) ? name : null;
    }

    private string CalloutText(EntityUid part)
    {
        if (_names.TryGetValue(part, out var text))
            return text;

        text = (ShortName(part) ?? _entMan.GetComponentOrNull<MetaDataComponent>(part)?.EntityName ?? string.Empty).ToUpperInvariant();
        _names[part] = text;
        return text;
    }

    // Only the selected and the hovered part get a caption, so the doll keeps the whole screen
    private void UpdateCallouts()
    {
        SetCallout(_selectedCallout, _selected, true);
        SetCallout(_hoverCallout, Hovered != _selected ? Hovered : null, false);
        InvalidateArrange();
    }

    private void SetCallout(Callout callout, EntityUid? part, bool selected)
    {
        var index = part is { } p ? _parts.IndexOf(p) : -1;
        if (part is not { } shown || index < 0 || index >= _shapes.Count || _shapes[index].Cells <= 0)
        {
            callout.Part = null;
            callout.Visible = false;
            return;
        }

        callout.Visible = true;
        callout.Index = index;
        if (callout.Part != shown)
        {
            callout.Part = shown;
            callout.Label.Text = CalloutText(shown);
        }

        var started = _started.Contains(shown);
        callout.Lamp = selected ? HudPalette.Fg : started ? HudPalette.Caution : HudPalette.Text;
        callout.Label.FontColorOverride = selected ? HudPalette.Fg : HudPalette.Cream;
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(new Vector2(float.PositiveInfinity, float.PositiveInfinity));
        }

        return Vector2.Zero;
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        var pixelSize = finalSize * UIScale;
        var cell = CellPixels(pixelSize);
        var origin = GridOrigin(pixelSize, cell);
        var center = FitBox(pixelSize).Center / UIScale;
        var half = _fitSize * cell / (2f * UIScale);
        PlaceCallout(_selectedCallout, null, finalSize, origin, cell, center, half);
        PlaceCallout(_hoverCallout, _selectedCallout, finalSize, origin, cell, center, half);
        return finalSize;
    }

    // Beside the silhouette on the side of the zone, kept inside the screen and clear of the other caption
    private void PlaceCallout(Callout callout, Callout? avoid, Vector2 size, Vector2 origin, float cell, Vector2 center, Vector2 half)
    {
        if (!callout.Visible || callout.Index >= _shapes.Count || cell <= 0)
            return;

        var anchor = (origin + _shapes[callout.Index].Anchor * cell) / UIScale;
        var w = callout.DesiredSize.X;
        var h = callout.DesiredSize.Y;
        callout.OnLeft = anchor.X < center.X;

        var x = callout.OnLeft ? center.X - half.X - CalloutGap - w : center.X + half.X + CalloutGap;
        x = Math.Clamp(x, EdgeMargin, MathF.Max(EdgeMargin, size.X - EdgeMargin - w));
        var minY = TopPad;
        var maxY = MathF.Max(minY, size.Y - BottomPad - h);
        var y = Math.Clamp(anchor.Y - h / 2f, minY, maxY);

        if (avoid is { Visible: true } other && other.OnLeft == callout.OnLeft && MathF.Abs(other.Y - y) < h + CalloutSpacing)
        {
            var below = other.Y + h + CalloutSpacing;
            y = below <= maxY ? MathF.Max(y, below) : other.Y - h - CalloutSpacing;
            y = Math.Clamp(y, minY, maxY);
        }

        callout.Y = y;
        callout.Arrange(UIBox2.FromDimensions(new Vector2(x, y), callout.DesiredSize));
    }

    private void AddEdges(int length, Func<int, int> before, Func<int, int> after, Func<int, int, Box2i> make)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var side = pass == 0 ? before : after;
            var other = pass == 0 ? after : before;
            var i = 0;
            while (i < length)
            {
                var owner = side(i);
                if (owner < 0 || owner == other(i))
                {
                    i++;
                    continue;
                }

                var start = i;
                while (i < length && side(i) == owner && other(i) != owner)
                    i++;

                _shapes[owner].Edges.Add(make(start, i));
            }
        }
    }

    private int OwnerAt(int x, int y)
    {
        if (x < 0 || y < 0 || x >= _width || y >= _height)
            return -1;
        return _owner[y * _width + x];
    }

    private static HumanoidVisualLayers[] LayersFor(BodyPartType type, BodyPartSymmetry symmetry)
    {
        var left = symmetry == BodyPartSymmetry.Left;
        return type switch
        {
            BodyPartType.Head => new[] { HumanoidVisualLayers.Head },
            BodyPartType.Torso => new[] { HumanoidVisualLayers.Chest },
            BodyPartType.Tail => new[] { HumanoidVisualLayers.Tail },
            BodyPartType.Arm => new[] { left ? HumanoidVisualLayers.LArm : HumanoidVisualLayers.RArm },
            BodyPartType.Hand => new[] { left ? HumanoidVisualLayers.LHand : HumanoidVisualLayers.RHand },
            BodyPartType.Leg => new[] { left ? HumanoidVisualLayers.LLeg : HumanoidVisualLayers.RLeg },
            BodyPartType.Foot => new[] { left ? HumanoidVisualLayers.LFoot : HumanoidVisualLayers.RFoot },
            _ => Array.Empty<HumanoidVisualLayers>(),
        };
    }

    // Layers that hang over the limbs, they never take cells away from them
    private static HumanoidVisualLayers[] ExtraLayersFor(BodyPartType type, BodyPartSymmetry symmetry)
    {
        var left = symmetry == BodyPartSymmetry.Left;
        return type switch
        {
            BodyPartType.Head => new[]
            {
                HumanoidVisualLayers.Hair, HumanoidVisualLayers.FacialHair, HumanoidVisualLayers.Snout,
                HumanoidVisualLayers.HeadSide, HumanoidVisualLayers.HeadTop, HumanoidVisualLayers.Eyes,
            },
            BodyPartType.Torso => new[] { HumanoidVisualLayers.Wings },
            BodyPartType.Tail => new[] { HumanoidVisualLayers.TailExtras },
            BodyPartType.Arm => new[] { left ? HumanoidVisualLayers.LArmExtension : HumanoidVisualLayers.RArmExtension },
            _ => Array.Empty<HumanoidVisualLayers>(),
        };
    }

    // The doll fits between the callout columns and under the scanner captions
    private UIBox2 FitBox(Vector2 pixelSize)
    {
        return new UIBox2(EdgeMargin * UIScale, TopPad * UIScale, pixelSize.X - EdgeMargin * UIScale, pixelSize.Y - BottomPad * UIScale);
    }

    private float CellPixels(Vector2 pixelSize)
    {
        var box = FitBox(pixelSize);
        if (_width == 0 || _fitSize.X <= 0 || _fitSize.Y <= 0 || box.Width <= 0 || box.Height <= 0)
            return 0;

        var fit = MathF.Min(box.Width / _fitSize.X, box.Height / _fitSize.Y) * FitMargin;
        return fit >= 2 ? MathF.Floor(fit) : fit;
    }

    private Vector2 GridOrigin(Vector2 pixelSize, float cell) => FitBox(pixelSize).Center - _fitCenter * cell;

    private EntityUid? PartAt(Vector2 position)
    {
        var cell = CellPixels(PixelSize);
        if (cell <= 0)
            return null;

        var grid = (position * UIScale - GridOrigin(PixelSize, cell)) / cell;
        var owner = OwnerAt((int) MathF.Floor(grid.X), (int) MathF.Floor(grid.Y));
        return owner >= 0 ? _parts[owner] : null;
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        SetHovered(PartAt(args.RelativePosition));
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        SetHovered(null);
    }

    private void SetHovered(EntityUid? part)
    {
        if (Hovered == part)
            return;

        Hovered = part;
        DefaultCursorShape = part != null ? CursorShape.Hand : CursorShape.Arrow;
        UpdateCallouts();
        HoverChanged?.Invoke(part);
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function != EngineKeyFunctions.UIClick)
            return;

        if (PartAt(args.RelativePosition) is { } part)
        {
            PartClicked?.Invoke(part);
            args.Handle();
        }
    }

    protected override void Draw(IRenderHandle renderHandle)
    {
        base.Draw(renderHandle);
        var handle = renderHandle.DrawingHandleScreen;
        DrawCorners(handle);

        if (_copy is not { } copy || !_entMan.TryGetComponent(copy, out SpriteComponent? sprite))
            return;

        var cell = CellPixels(PixelSize);
        if (cell <= 0)
            return;

        var origin = GridOrigin(PixelSize, cell);
        var scale = cell * Sub;
        var entityPos = origin - new Vector2(_gridTopLeft.X, -_gridTopLeft.Y) * EyeManager.PixelsPerMeter * scale;

        _entMan.System<SpriteSystem>().ForceUpdate(copy);
        renderHandle.DrawEntity(copy, entityPos, new Vector2(scale), Angle.Zero, Angle.Zero, Direction.South, sprite);

        var selected = Selected is { } s ? _parts.IndexOf(s) : -1;
        var hovered = Hovered is { } h ? _parts.IndexOf(h) : -1;
        if (hovered >= 0 && hovered != selected)
            DrawShape(handle, hovered, origin, cell, HoverFill, HoverOutline);
        if (selected >= 0)
            DrawShape(handle, selected, origin, cell, hovered == selected ? SelectedFill.WithAlpha(0.42f) : SelectedFill, SelectedOutline);

        DrawLeader(handle, _hoverCallout, origin, cell, LeaderColor);
        DrawLeader(handle, _selectedCallout, origin, cell, HudPalette.Fg);
    }

    private void DrawLeader(DrawingHandleScreen handle, Callout callout, Vector2 origin, float cell, Color color)
    {
        if (!callout.Visible || callout.Index >= _shapes.Count)
            return;

        var anchor = origin + _shapes[callout.Index].Anchor * cell;
        var pos = (Vector2) callout.PixelPosition;
        var y = MathF.Round(pos.Y + callout.PixelSize.Y / 2f) + 0.5f;
        var gap = 3 * UIScale;
        var start = callout.OnLeft
            ? new Vector2(pos.X + callout.PixelSize.X + gap, y)
            : new Vector2(pos.X - gap, y);

        handle.DrawLine(start, anchor, color);
        var dot = MathF.Max(1, MathF.Round(UIScale)) * 1.5f;
        handle.DrawRect(new UIBox2(anchor - new Vector2(dot), anchor + new Vector2(dot)), color);
    }

    private void DrawCorners(DrawingHandleScreen handle)
    {
        var px = MathF.Max(1, MathF.Round(UIScale));
        var len = MathF.Round(9 * UIScale);
        var inset = MathF.Round(5 * UIScale);
        var l = inset;
        var t = inset;
        var r = PixelSize.X - inset;
        var b = PixelSize.Y - inset;
        if (r - l < 2 * len || b - t < 2 * len)
            return;

        var color = HudPalette.FgDim;
        handle.DrawRect(new UIBox2(l, t, l + len, t + px), color);
        handle.DrawRect(new UIBox2(l, t, l + px, t + len), color);
        handle.DrawRect(new UIBox2(r - len, t, r, t + px), color);
        handle.DrawRect(new UIBox2(r - px, t, r, t + len), color);
        handle.DrawRect(new UIBox2(l, b - px, l + len, b), color);
        handle.DrawRect(new UIBox2(l, b - len, l + px, b), color);
        handle.DrawRect(new UIBox2(r - len, b - px, r, b), color);
        handle.DrawRect(new UIBox2(r - px, b - len, r, b), color);
    }

    private void DrawShape(DrawingHandleScreen handle, int part, Vector2 origin, float cell, Color fill, Color outline)
    {
        if (part >= _shapes.Count)
            return;

        var shape = _shapes[part];
        foreach (var run in shape.Fill)
        {
            handle.DrawRect(new UIBox2(origin + (Vector2) run.BottomLeft * cell, origin + (Vector2) run.TopRight * cell), fill);
        }

        var half = MathF.Max(1f, UIScale) / 2f;
        foreach (var edge in shape.Edges)
        {
            var a = origin + (Vector2) edge.BottomLeft * cell - new Vector2(half);
            var b = origin + (Vector2) edge.TopRight * cell + new Vector2(half);
            handle.DrawRect(new UIBox2(a, b), outline);
        }
    }

    private sealed record LayerSample(int Part, bool Extra, Vector2i Size, Matrix3x2 ToLocal, Func<Vector2i, bool> Occluding);

    private sealed class PartShape
    {
        public int Cells;
        public Vector2 Anchor;
        public readonly List<Box2i> Fill = new();
        public readonly List<Box2i> Edges = new();
    }

    // Caption of a body part beside the doll, with a lamp on the side facing the doll
    private sealed class Callout : Control
    {
        private const float LampSpace = 9;

        private bool _onLeft;
        public readonly Label Label;
        public EntityUid? Part;
        public Color Lamp = HudPalette.Offline;
        public int Index;
        public float Y;

        public bool OnLeft
        {
            get => _onLeft;
            set
            {
                if (_onLeft == value)
                    return;

                _onLeft = value;
                Label.Margin = value ? new Thickness(0, 1, LampSpace, 1) : new Thickness(LampSpace, 1, 0, 1);
            }
        }

        public Callout()
        {
            MouseFilter = MouseFilterMode.Ignore;
            Visible = false;
            Label = new Label
            {
                StyleClasses = { ConsoleStyles.Caption },
                Margin = new Thickness(LampSpace, 1, 0, 1),
            };
            AddChild(Label);
        }

        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            var w = MathF.Round(4 * UIScale);
            var h = MathF.Round(10 * UIScale);
            var top = MathF.Round((PixelSize.Y - h) / 2f);
            var left = OnLeft ? PixelSize.X - w : 0;
            handle.DrawRect(new UIBox2(left, top, left + w, top + h), Lamp);
        }
    }
}
