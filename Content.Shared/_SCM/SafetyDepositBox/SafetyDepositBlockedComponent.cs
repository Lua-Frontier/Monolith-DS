using Robust.Shared.GameStates;

namespace Content.Shared._SCM.SafetyDepositBox;

/// <summary>
/// Admin override for one item. Takes precedence over prototype exceptions.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class SafetyDepositBlockedComponent : Component
{
}
