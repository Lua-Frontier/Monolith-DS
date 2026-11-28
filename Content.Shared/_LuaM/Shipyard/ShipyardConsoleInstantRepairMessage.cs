using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Shipyard;

/// <summary>
/// Restores at once everything missing from the repair blueprint of the shuttle registered to the deed in the console.
/// </summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleInstantRepairMessage : BoundUserInterfaceMessage
{
}
