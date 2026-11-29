using Content.Shared.Access;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._NF.Shipyard.Components; // LuaM: Content.Server > Content.Shared

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class ShipyardVoucherComponent : Component
{
    /// <summary>
    ///  Number of redeemable ships that this voucher can still be used for. Decremented on purchase.
    /// </summary>
    [DataField]
    public uint RedemptionsLeft = 1;

    /// <summary>
    ///  If true, card will be destroyed when no redemptions are left. Checked at time of sale.
    /// </summary>
    [DataField]
    public bool DestroyOnEmpty = false;

    /// <summary>
    ///  Access tags and groups for shipyard access.
    /// </summary>
    [DataField]
    public IReadOnlyCollection<ProtoId<AccessLevelPrototype>> Access { get; private set; } = Array.Empty<ProtoId<AccessLevelPrototype>>();

    [DataField]
    public IReadOnlyCollection<ProtoId<AccessGroupPrototype>> AccessGroups { get; private set; } = Array.Empty<ProtoId<AccessGroupPrototype>>();

    // Mono
    /// <summary>
    ///  Vessels this voucher can be used for, in addition to what Access and AccessGroups would allow.
    /// </summary>
    [DataField]
    public HashSet<ProtoId<VesselPrototype>> Vessels = new();

    /// <summary>
    ///  The type of console where this voucher can be used.
    ///  Should not be ShipyardConsoleUiKey.Custom.  Note: currently cannot be used for mothership consoles.
    /// </summary>
    [DataField(required: true)]
    public ShipyardConsoleUiKey ConsoleType;

    /// <summary>
    ///  The company name associated with this voucher. Used to transfer company information to purchased ships.
    /// </summary>
    [DataField]
    public string? CompanyName;

    /// <summary>
    ///     Mono: Delay between purchases with this voucher
    /// </summary>
    [DataField]
    public TimeSpan Cooldown = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     Mono: Current purchase delay on this voucher
    /// </summary>
    [DataField, AutoPausedField]
    public TimeSpan NextBuyAt = TimeSpan.FromSeconds(0);

    /// <summary>
    ///     Mono: Whether this voucher is allowed to have its deed unassigned.
    /// </summary>
    [DataField]
    public bool CanBeUnassigned = true;

    // LuaM-start
    /// <summary>
    ///     Voucher tier of the vessels it buys. The shipyard shows it as a [T2]-style badge next to those vessels.
    /// </summary>
    [DataField]
    public int? Tier;

    /// <summary>
    ///     Separate named tier: its vessels get their own limit pool per faction instead of the numbered tier's,
    ///     and the badge shows the name (locale key <c>vessel-tier-{name}</c>).
    /// </summary>
    [DataField]
    public string? TierName;
    // LuaM-end
}
