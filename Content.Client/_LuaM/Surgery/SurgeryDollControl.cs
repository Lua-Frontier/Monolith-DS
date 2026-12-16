// LuaM: surgery window rework - clickable patient doll
using System.Numerics;
using Content.Client.Clickable;
using Content.Shared.Body.Part;
using Content.Shared.Humanoid;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.Utility;
using Robust.Shared.Input;

namespace Content.Client._LuaM.Surgery;

public sealed partial class SurgeryDollControl : Control
{
    [Dependency] private IEntityManager _entMan = default!;
    [Dependency] private IClickMapManager _clickMap = default!;

    private const int Canvas = 64;
    private const float DollScale = 7f;

    private static readonly Color HoverColor = new(1f, 1f, 1f, 0.22f);
    private static readonly Color SelectedColor = new(0.35f, 0.75f, 1f, 0.38f);
    private static readonly Color SelectedOutline = new(0.55f, 0.85f, 1f, 0.95f);

    private readonly UprightSpriteView _view;
    private readonly int[] _owner = new int[Canvas * Canvas];
    private readonly List<EntityUid> _parts = new();
    private EntityUid? _body;

    public EntityUid? Hovered { get; private set; }
    public EntityUid? Selected { get; set; }

    public event Action<EntityUid>? PartClicked;
    public event Action<EntityUid?>? HoverChanged;

    public SurgeryDollControl()
    {
        IoCManager.InjectDependencies(this);
        MouseFilter = MouseFilterMode.Stop;
        MinSize = new Vector2(280, 300);

        _view = new UprightSpriteView
        {
            Scale = new Vector2(DollScale, DollScale),
            Stretch = SpriteView.StretchMode.None,
            OverrideDirection = Direction.South,
            MouseFilter = MouseFilterMode.Ignore,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        AddChild(_view);
        AddChild(new HighlightLayer(this)
        {
            MouseFilter = MouseFilterMode.Ignore,
            HorizontalExpand = true,
            VerticalExpand = true,
        });
        Array.Fill(_owner, -1);
    }

    public bool HasZone(EntityUid part)
    {
        var index = _parts.IndexOf(part);
        return index >= 0 && Array.IndexOf(_owner, index) >= 0;
    }

    public void Rebuild(EntityUid body, IEnumerable<EntityUid> parts)
    {
        _body = body;
        _view.SetEntity(body);
        _parts.Clear();
        _parts.AddRange(parts);
        Array.Fill(_owner, -1);

        if (!_entMan.TryGetComponent(body, out SpriteComponent? sprite))
            return;

        var layerToPart = new Dictionary<int, int>();
        for (var i = 0; i < _parts.Count; i++)
        {
            if (!_entMan.TryGetComponent(_parts[i], out BodyPartComponent? part))
                continue;

            foreach (var key in LayersFor(part.PartType, part.Symmetry))
            {
                if (_entMan.System<SpriteSystem>().LayerMapTryGet((body, sprite), key, out var index, false))
                    layerToPart[index] = i;
            }
        }

        var layerIndex = 0;
        foreach (var spriteLayer in sprite.AllLayers)
        {
            var index = layerIndex++;
            if (!layerToPart.TryGetValue(index, out var partIndex)
                || spriteLayer is not SpriteComponent.Layer layer
                || layer.CopyToShaderParameters != null)
                continue;

            if (layer.ActualRsi is { } rsi && rsi.TryGetState(layer.State, out var state))
            {
                var dir = Direction.South.Convert(state.RsiDirections).OffsetRsiDir(layer.DirOffset);
                Paint(partIndex, state.Size, pos => _clickMap.IsOccluding(rsi, layer.State, dir, layer.AnimationFrame, pos));
            }
            else if (layer.Texture is { } texture)
            {
                Paint(partIndex, texture.Size, pos => _clickMap.IsOccluding(texture, pos));
            }
        }
    }

    private void Paint(int partIndex, Vector2i size, Func<Vector2i, bool> occluding)
    {
        var offsetX = size.X / 2 - Canvas / 2;
        var offsetY = size.Y / 2 - Canvas / 2;
        for (var y = 0; y < Canvas; y++)
        {
            var ly = y + offsetY;
            if (ly < 0 || ly >= size.Y)
                continue;

            for (var x = 0; x < Canvas; x++)
            {
                var lx = x + offsetX;
                if (lx < 0 || lx >= size.X)
                    continue;

                if (occluding(new Vector2i(lx, ly)))
                    _owner[y * Canvas + x] = partIndex;
            }
        }
    }

    private static HumanoidVisualLayers[] LayersFor(BodyPartType type, BodyPartSymmetry symmetry)
    {
        var left = symmetry == BodyPartSymmetry.Left;
        return type switch
        {
            BodyPartType.Head => new[]
            {
                HumanoidVisualLayers.Head, HumanoidVisualLayers.Hair, HumanoidVisualLayers.FacialHair,
                HumanoidVisualLayers.Snout, HumanoidVisualLayers.HeadSide, HumanoidVisualLayers.HeadTop,
                HumanoidVisualLayers.Eyes, HumanoidVisualLayers.Special,
            },
            BodyPartType.Torso => new[] { HumanoidVisualLayers.Chest, HumanoidVisualLayers.Wings },
            BodyPartType.Tail => new[] { HumanoidVisualLayers.Tail, HumanoidVisualLayers.TailExtras },
            BodyPartType.Arm => left
                ? new[] { HumanoidVisualLayers.LArm, HumanoidVisualLayers.LArmExtension }
                : new[] { HumanoidVisualLayers.RArm, HumanoidVisualLayers.RArmExtension },
            BodyPartType.Hand => new[] { left ? HumanoidVisualLayers.LHand : HumanoidVisualLayers.RHand },
            BodyPartType.Leg => new[] { left ? HumanoidVisualLayers.LLeg : HumanoidVisualLayers.RLeg },
            BodyPartType.Foot => new[] { left ? HumanoidVisualLayers.LFoot : HumanoidVisualLayers.RFoot },
            _ => Array.Empty<HumanoidVisualLayers>(),
        };
    }

    private Vector2 TexelScale()
    {
        var scale = new Vector2(DollScale, DollScale);
        if (_body != null && _entMan.TryGetComponent(_body, out SpriteComponent? sprite))
            scale *= new Vector2(MathF.Abs(sprite.Scale.X), MathF.Abs(sprite.Scale.Y));
        return scale;
    }

    private EntityUid? PartAt(Vector2 position)
    {
        var texel = (position - Size / 2) / TexelScale() + new Vector2(Canvas / 2f, Canvas / 2f);
        var x = (int) MathF.Floor(texel.X);
        var y = (int) MathF.Floor(texel.Y);
        if (x < 0 || y < 0 || x >= Canvas || y >= Canvas)
            return null;

        var owner = _owner[y * Canvas + x];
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

    private void DrawHighlight(DrawingHandleScreen handle, Vector2 size)
    {
        var selected = Selected is { } s ? _parts.IndexOf(s) : -1;
        var hovered = Hovered is { } h ? _parts.IndexOf(h) : -1;
        if (selected < 0 && hovered < 0)
            return;

        var cell = TexelScale() * UIScale;
        var origin = size * UIScale / 2 - cell * (Canvas / 2f);
        var thickness = MathF.Max(1f, UIScale);
        for (var y = 0; y < Canvas; y++)
        {
            for (var x = 0; x < Canvas; x++)
            {
                var owner = _owner[y * Canvas + x];
                if (owner < 0 || owner != selected && owner != hovered)
                    continue;

                var topLeft = origin + new Vector2(x, y) * cell;
                handle.DrawRect(new UIBox2(topLeft, topLeft + cell), owner == selected ? SelectedColor : HoverColor);

                if (owner != selected)
                    continue;

                if (OwnerAt(x - 1, y) != owner)
                    handle.DrawRect(new UIBox2(topLeft, topLeft + new Vector2(thickness, cell.Y)), SelectedOutline);
                if (OwnerAt(x + 1, y) != owner)
                    handle.DrawRect(new UIBox2(topLeft + new Vector2(cell.X - thickness, 0), topLeft + cell), SelectedOutline);
                if (OwnerAt(x, y - 1) != owner)
                    handle.DrawRect(new UIBox2(topLeft, topLeft + new Vector2(cell.X, thickness)), SelectedOutline);
                if (OwnerAt(x, y + 1) != owner)
                    handle.DrawRect(new UIBox2(topLeft + new Vector2(0, cell.Y - thickness), topLeft + cell), SelectedOutline);
            }
        }
    }

    private int OwnerAt(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Canvas || y >= Canvas)
            return -1;
        return _owner[y * Canvas + x];
    }

    private sealed class HighlightLayer(SurgeryDollControl doll) : Control
    {
        protected override void Draw(DrawingHandleScreen handle) => doll.DrawHighlight(handle, Size);
    }

    private sealed class UprightSpriteView : SpriteView
    {
        protected override void Draw(IRenderHandle renderHandle)
        {
            if (Entity is not { } ent)
            {
                base.Draw(renderHandle);
                return;
            }

            var sprites = IoCManager.Resolve<IEntityManager>().System<SpriteSystem>();
            var rotation = ent.Comp1.Rotation;
            sprites.SetRotation((ent.Owner, ent.Comp1), Angle.Zero);
            base.Draw(renderHandle);
            sprites.SetRotation((ent.Owner, ent.Comp1), rotation);
        }
    }
}
