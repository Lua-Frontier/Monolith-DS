using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Shipyard;

/// <summary>
/// Overwrites the repair blueprint of the shuttle registered to the deed in the console with its current layout.
/// </summary>
[Serializable, NetSerializable]
public sealed class ShipyardConsoleResaveBlueprintMessage : BoundUserInterfaceMessage
{
}
