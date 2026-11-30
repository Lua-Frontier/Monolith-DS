using Robust.Shared.Prototypes;

namespace Content.Shared.Mind;

/// <summary>
///     The core properties of Role Types
/// </summary>
[Prototype, Serializable]
#pragma warning disable RA0038 // LuaM
public sealed partial class RoleTypePrototype : IPrototype
#pragma warning restore RA0038 // LuaM
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    ///     The role's name as displayed on the UI.
    /// </summary>
    [DataField]
    public LocId Name = "role-type-crew-aligned-name";

    /// <summary>
    ///     The role's displayed color.
    /// </summary>
    [DataField]
    public Color Color = Color.FromHex("#eeeeee");

    /// <summary>
    ///     A symbol used to represent the role type.
    /// </summary>
    [DataField]
    public string Symbol = string.Empty;
}
