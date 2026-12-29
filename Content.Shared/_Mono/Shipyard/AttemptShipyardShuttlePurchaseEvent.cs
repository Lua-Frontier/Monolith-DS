using Content.Shared._NF.Shipyard.Prototypes;

namespace Content.Shared._Mono.Shipyard;

[ByRefEvent]
public sealed class AttemptShipyardShuttlePurchaseEvent(EntityUid purchaser, VesselPrototype vessel, LocId? cancelReason = null) : CancellableEntityEventArgs // SCM: checked before the shuttle is loaded
{
    public EntityUid Purchaser { get; } = purchaser;
    public VesselPrototype Vessel { get; } = vessel;
    public LocId CancelReason { get; set;  } = cancelReason ?? "shipyard-console-denied";
    public TimeSpan? UnlockIn { get; set; } // SCM
}
