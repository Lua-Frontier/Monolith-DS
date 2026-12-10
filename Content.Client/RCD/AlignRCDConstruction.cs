using System.Numerics;
using Content.Client.Gameplay;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Robust.Client.Placement;
using Robust.Client.Player;
using Robust.Client.State;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
// LuaM-start
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
// LuaM-end

namespace Content.Client.RCD;

public sealed partial class AlignRCDConstruction : PlacementMode
{
    [Dependency] private IEntityManager _entityManager = default!;
    private SharedMapSystem _mapManager => _entityManager.System<SharedMapSystem>();
    private readonly SharedMapSystem _mapSystem;
    private readonly RCDSystem _rcdSystem;
    private readonly SharedTransformSystem _transformSystem;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private IStateManager _stateManager = default!;
    [Dependency] private IPrototypeManager _protoManager = default!; // LuaM
    [Dependency] private IEyeManager _eyeManager = default!; // LuaM

    private const float SearchBoxSize = 2f;
    private const float PlaceColorBaseAlpha = 0.5f;

    private EntityCoordinates _unalignedMouseCoords = default;

    /// <summary>
    /// This placement mode is not on the engine because it is content specific (i.e., for the RCD)
    /// </summary>
    public AlignRCDConstruction(PlacementManager pMan) : base(pMan)
    {
        IoCManager.InjectDependencies(this);
        _mapSystem = _entityManager.System<SharedMapSystem>();
        _rcdSystem = _entityManager.System<RCDSystem>();
        _transformSystem = _entityManager.System<SharedTransformSystem>();

        ValidPlaceColor = ValidPlaceColor.WithAlpha(PlaceColorBaseAlpha);
    }

    public override void AlignPlacementMode(ScreenCoordinates mouseScreen)
    {
        _unalignedMouseCoords = ScreenToCursorGrid(mouseScreen);
        MouseCoords = _unalignedMouseCoords.AlignWithClosestGridTile(SearchBoxSize, _entityManager);

        var gridId = _transformSystem.GetGrid(MouseCoords);

        if (!_entityManager.TryGetComponent<MapGridComponent>(gridId, out var mapGrid))
            return;

        CurrentTile = _mapSystem.GetTileRef(gridId.Value, mapGrid, MouseCoords);

        float tileSize = mapGrid.TileSize;
        GridDistancing = tileSize;

        if (pManager.CurrentPermission!.IsTile)
        {
            MouseCoords = new EntityCoordinates(MouseCoords.EntityId, new Vector2(CurrentTile.X + tileSize / 2,
                CurrentTile.Y + tileSize / 2));
        }
        else
        {
            MouseCoords = new EntityCoordinates(MouseCoords.EntityId, new Vector2(CurrentTile.X + tileSize / 2 + pManager.PlacementOffset.X,
                CurrentTile.Y + tileSize / 2 + pManager.PlacementOffset.Y));

            UpdatePipeLayer(gridId.Value); // LuaM
        }
    }

    // LuaM-start: the RPD picks the pipe layer from the cursor position inside the tile, like hand construction
    private const float MouseDeadzoneRadius = 0.25f;
    private const float GuideRadius = 0.1f;
    private const float GuideOffset = 0.21875f;
    private static readonly Color GuideColor = new(0, 0, 0.5785f);

    private string? _layeredBase;
    private AtmosPipeLayer _texturesLayer;

    public AtmosPipeLayer PipeLayer { get; private set; } = AtmosPipeLayer.Primary;

    private bool HasPipeLayers(out AtmosPipeLayersComponent? layers)
    {
        layers = null;
        var proto = pManager.CurrentPermission?.EntityType;
        return proto != null
            && _protoManager.TryIndex<EntityPrototype>(proto, out var entProto)
            && entProto.TryComp(out layers, _entityManager.ComponentFactory)
            && _entityManager.System<SharedAtmosPipeLayersSystem>().TryGetAlternativePrototype(layers, AtmosPipeLayer.Secondary, out _);
    }

    private void UpdatePipeLayer(EntityUid gridId)
    {
        if (!HasPipeLayers(out var layers) || layers == null)
        {
            PipeLayer = AtmosPipeLayer.Primary;
            return;
        }

        var gridRotation = _transformSystem.GetWorldRotation(gridId);
        var diff = _unalignedMouseCoords.Position - MouseCoords.Position;
        var layer = AtmosPipeLayer.Primary;

        if (diff.Length() > MouseDeadzoneRadius)
        {
            var direction = (new Angle(diff) + _eyeManager.CurrentEye.Rotation + gridRotation + Math.PI / 2).GetCardinalDir();
            layer = direction is Direction.North or Direction.East ? AtmosPipeLayer.Secondary : AtmosPipeLayer.Tertiary;
        }

        var baseProto = pManager.CurrentPermission!.EntityType;
        if (layer == PipeLayer && _layeredBase == baseProto && _texturesLayer == layer)
            return;

        PipeLayer = layer;
        _layeredBase = baseProto;
        _texturesLayer = layer;

        var shown = baseProto;
        if (layer != AtmosPipeLayer.Primary && _entityManager.System<SharedAtmosPipeLayersSystem>().TryGetAlternativePrototype(layers, layer, out var alternative))
            shown = alternative;

        if (shown == null || !_protoManager.TryIndex<EntityPrototype>(shown, out var shownProto)
            || !shownProto.TryComp<SpriteComponent>(out var sprite, _entityManager.ComponentFactory))
            return;

        var textures = new List<IDirectionalTextureProvider>();
        foreach (var spriteLayer in sprite.AllLayers)
        {
            if (spriteLayer.ActualRsi?.Path != null && spriteLayer.RsiState.Name != null)
                textures.Add(_entityManager.System<SpriteSystem>().RsiStateLike(new SpriteSpecifier.Rsi(spriteLayer.ActualRsi.Path, spriteLayer.RsiState.Name)));
        }

        pManager.CurrentTextures = textures;
    }

    public override void Render(in OverlayDrawArgs args)
    {
        if (pManager.CurrentPermission is { IsTile: false } && HasPipeLayers(out _))
        {
            var gridUid = _transformSystem.GetGrid(MouseCoords);
            if (gridUid != null && _entityManager.TryGetComponent<MapGridComponent>(gridUid, out var grid))
            {
                var gridRotation = _transformSystem.GetWorldRotation(gridUid.Value);
                var worldPosition = _mapSystem.LocalToWorld(gridUid.Value, grid, MouseCoords.Position);
                var direction = (_eyeManager.CurrentEye.Rotation + gridRotation + Math.PI / 2).GetCardinalDir();
                var multi = direction is Direction.North or Direction.South ? -1f : 1f;

                args.WorldHandle.DrawCircle(worldPosition, GuideRadius, GuideColor);
                args.WorldHandle.DrawCircle(worldPosition + gridRotation.RotateVec(new Vector2(multi * GuideOffset, GuideOffset)), GuideRadius, GuideColor);
                args.WorldHandle.DrawCircle(worldPosition - gridRotation.RotateVec(new Vector2(multi * GuideOffset, GuideOffset)), GuideRadius, GuideColor);
            }
        }

        base.Render(args);
    }
    // LuaM-end

    public override bool IsValidPosition(EntityCoordinates position)
    {
        var player = _playerManager.LocalSession?.AttachedEntity;

        // If the destination is out of interaction range, set the placer alpha to zero
        if (!_entityManager.TryGetComponent<TransformComponent>(player, out var xform))
            return false;

        if (!_transformSystem.InRange(xform.Coordinates, position, SharedInteractionSystem.InteractionRange))
        {
            InvalidPlaceColor = InvalidPlaceColor.WithAlpha(0);
            return false;
        }

        // Otherwise restore the alpha value
        else
        {
            InvalidPlaceColor = InvalidPlaceColor.WithAlpha(PlaceColorBaseAlpha);
        }

        // Determine if player is carrying an RCD in their active hand
        if (!_entityManager.TryGetComponent<HandsComponent>(player, out var hands))
            return false;

        var heldEntity = hands.ActiveHand?.HeldEntity;

        if (!_entityManager.TryGetComponent<RCDComponent>(heldEntity, out var rcd))
            return false;

        // Retrieve the map grid data for the position
        if (!_rcdSystem.TryGetMapGridData(position, out var mapGridData))
            return false;

        // Determine if the user is hovering over a target
        var currentState = _stateManager.CurrentState;

        if (currentState is not GameplayStateBase screen)
            return false;
        
        var target = screen.GetClickedEntity(_transformSystem.ToMapCoordinates(_unalignedMouseCoords));

        // Determine if the RCD operation is valid or not
        if (!_rcdSystem.IsRCDOperationStillValid(heldEntity.Value, rcd, mapGridData.Value, target, player.Value, false))
            return false;

        return true;
    }
}
