using Content.Shared._LuaM.Shuttles.WallStyle; // LuaM
using Content.Shared.Store;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Company;

/// <summary>
/// Prototype for a company that can be assigned to players.
/// </summary>
[Prototype]
public sealed partial class CompanyPrototype : IPrototype
{
    public static readonly ProtoId<CompanyPrototype> NoCompany = "None";

    /// <inheritdoc/>
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// The name of the company.
    /// </summary>
    [DataField(required: true)]
    public string Name { get; private set; } = default!;

    /// <summary>
    /// The description of the company.
    /// </summary>
    [DataField(required: false)]
    public string Description { get; private set; } = string.Empty;

    /// <summary>
    /// The color used to display the company name in examine text.
    /// </summary>
    [DataField]
    public Color Color { get; private set; } = Color.Yellow;

    /// <summary>
    /// Whether this company should be disabled from selection in the UI.
    /// Companies with this set to true will still be assigned automatically through the job system,
    /// but players won't be able to select them manually.
    /// </summary>
    [DataField]
    public bool Disabled { get; private set; } = false;

    [DataField]
    public bool Whitelisted { get; private set; } = false;

    /// <summary>
    /// The image to display for this company in the UI.
    /// </summary>
    [DataField]
    public string? Image { get; private set; }

    /// <summary>
    /// The (typically Uplink) Currency Prototype bound to the Company.
    /// Used for handling printing contraband items.
    /// </summary>
    [DataField]
    public ProtoId<CurrencyPrototype>? CompanyUplinkCurrency { get; private set; }

    // LuaM
    /// <summary>
    /// Companies with the same group see each other's shuttles on radar even with their IFF turned off.
    /// </summary>
    [DataField]
    public string? FriendlyIffGroup { get; private set; }

    // LuaM
    /// <summary>
    /// The look of the walls on the shuttles bought by members of this company.
    /// </summary>
    [DataField]
    public ProtoId<WallStylePrototype>? WallStyle { get; private set; }
}
