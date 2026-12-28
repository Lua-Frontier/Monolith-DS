using System.Numerics;
using Content.Shared.Decals; // SCM
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client.Decals.Overlays;

public sealed partial class DecalPlacementOverlay : Overlay
{
    [Dependency] private IEyeManager _eyeManager = default!;
    [Dependency] private IInputManager _inputManager = default!;
    [Dependency] private IPrototypeManager _prototypes = default!; // SCM
    [Dependency] private IEntityManager _entManagerForMaps = default!;
    private SharedMapSystem _mapManager => _entManagerForMaps.System<SharedMapSystem>();
    private readonly DecalPlacementSystem _placement;
    private readonly SharedTransformSystem _transform;
    private readonly SpriteSystem _sprite;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public DecalPlacementOverlay(DecalPlacementSystem placement, SharedTransformSystem transform, SpriteSystem sprite)
    {
        IoCManager.InjectDependencies(this);
        _placement = placement;
        _transform = transform;
        _sprite = sprite;
        ZIndex = 1000;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var (decal, snap, rotation, color) = _placement.GetActiveDecal();

        if (decal == null && !_placement.Picking) // SCM
            return;

        var mouseScreenPos = _inputManager.MouseScreenPosition;
        var mousePos = _eyeManager.PixelToMap(mouseScreenPos);

        if (mousePos.MapId != args.MapId)
            return;

        // No map support for decals
        if (!_mapManager.TryFindGridAt(mousePos, out var gridUid, out var grid))
        {
            return;
        }

        // SCM-start
        var localPos = Vector2.Transform(mousePos.Position, _transform.GetInvWorldMatrix(gridUid));
        if (_placement.Picking)
        {
            if (_placement.Sample(gridUid, localPos) is not { } sample ||
                !_prototypes.TryIndex<DecalPrototype>(sample.Id, out decal))
                return;

            rotation = sample.Angle;
            color = sample.Color ?? Color.White;
        }
        else if (snap)
        {
            localPos = localPos.Floored() + grid.TileSizeHalfVector;
        }

        if (decal == null)
            return;

        var (_, worldRotation, matrix) = _transform.GetWorldPositionRotationMatrix(gridUid);
        if (decal.SnapCardinals)
        {
            var view = (args.Viewport.Eye?.Rotation ?? Angle.Zero) + worldRotation;
            rotation -= view.GetCardinalDir().ToAngle();
        }

        var bounds = Box2.UnitCentered.Scale(_placement.Picking ? 1.2f : 1f).Translated(localPos);
        var box = new Box2Rotated(bounds, rotation, localPos);
        var handle = args.WorldHandle;
        handle.SetTransform(matrix);
        try
        {
            handle.DrawTextureRect(_sprite.Frame0(decal.Sprite), box, color);
        }
        finally
        {
            handle.SetTransform(Matrix3x2.Identity);
        }
        // SCM-end
    }
}
