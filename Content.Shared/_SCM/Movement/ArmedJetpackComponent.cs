using Robust.Shared.GameStates;

namespace Content.Shared._SCM.Movement;

/// <summary>Tracks the selected pack even while gravity suspends thrust.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ArmedJetpackComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid Jetpack;
}
