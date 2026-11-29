using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Shipyard;

/// <summary>
/// Shared limits of active vessels per voucher tier. Every faction has its own pool for each tier.
/// </summary>
[Prototype("vesselTierLimits")]
public sealed partial class VesselTierLimitsPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// Voucher tier to the number of active vessels of that tier a faction may have at once.
    /// Tiers that are not listed keep the limits of each vessel.
    /// </summary>
    [DataField]
    public Dictionary<int, int> Limits = new();

    /// <summary>
    /// Separate named tiers (<c>tierName</c> of a voucher) to their limits, counted apart from the numbered tiers.
    /// </summary>
    [DataField]
    public Dictionary<string, int> Named = new();
}
