using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.RCD;
using Content.Shared.RCD.Components;
using Content.Shared.RCD.Systems;
using Robust.Client.Placement;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Content.Shared.Atmos.Components; // LuaM
using Robust.Shared.Timing; // LuaM

namespace Content.Client.RCD;

public sealed partial class RCDConstructionGhostSystem : EntitySystem
{
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private RCDSystem _rcdSystem = default!;
    [Dependency] private IPlacementManager _placementManager = default!;

    private string _placementMode = typeof(AlignRCDConstruction).Name;
    private Direction _placementDirection = default;
    // LuaM-start
    [Dependency] private IGameTiming _timing = default!;
    private AtmosPipeLayer _placementLayer;
    private EntityUid? _sentFor;
    private TimeSpan _nextResend;
    // LuaM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // Get current placer data
        var placerEntity = _placementManager.CurrentPermission?.MobUid;
        var placerProto = _placementManager.CurrentPermission?.EntityType;
        var placerIsRCD = HasComp<RCDComponent>(placerEntity);

        // Exit if erasing or the current placer is not an RCD (build mode is active)
        if (_placementManager.Eraser || (placerEntity != null && !placerIsRCD))
            return;

        // Determine if player is carrying an RCD in their active hand
        var player = _playerManager.LocalSession?.AttachedEntity;

        if (!TryComp<HandsComponent>(player, out var hands))
            return;

        var heldEntity = hands.ActiveHand?.HeldEntity;

        if (!TryComp<RCDComponent>(heldEntity, out var rcd))
        {
            // If the player was holding an RCD, but is no longer, cancel placement
            if (placerIsRCD)
                _placementManager.Clear();

            return;
        }

        // LuaM-start: resend when the held RCD changes or the server copy disagrees, otherwise the first build is rotated 180°
        var layer = (_placementManager.CurrentMode as AlignRCDConstruction)?.PipeLayer ?? AtmosPipeLayer.Primary;
        var mismatch = rcd.ConstructionDirection != _placementManager.Direction || rcd.ConstructionPipeLayer != layer;
        if (_placementDirection != _placementManager.Direction
            || _placementLayer != layer
            || _sentFor != heldEntity
            || mismatch && _timing.RealTime >= _nextResend)
        {
            _placementDirection = _placementManager.Direction;
            _placementLayer = layer;
            _sentFor = heldEntity;
            _nextResend = _timing.RealTime + TimeSpan.FromSeconds(0.5);
            RaiseNetworkEvent(new RCDConstructionGhostRotationEvent(GetNetEntity(heldEntity.Value), _placementDirection, layer));
        }
        // LuaM-end

        // If the placer has not changed, exit
        _rcdSystem.UpdateCachedPrototype(heldEntity.Value, rcd);

        if (heldEntity == placerEntity && rcd.CachedPrototype.Prototype == placerProto)
            return;

        // Create a new placer
        var newObjInfo = new PlacementInformation
        {
            MobUid = heldEntity.Value,
            PlacementOption = _placementMode,
            EntityType = rcd.CachedPrototype.Prototype,
            Range = (int) Math.Ceiling(SharedInteractionSystem.InteractionRange),
            IsTile = (rcd.CachedPrototype.Mode == RcdMode.ConstructTile),
            UseEditorContext = false,
        };

        _placementManager.Clear();
        _placementManager.BeginPlacing(newObjInfo);
    }
}
