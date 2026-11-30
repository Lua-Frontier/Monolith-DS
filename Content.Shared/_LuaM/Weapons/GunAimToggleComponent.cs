using Robust.Shared.GameStates;

namespace Content.Shared._LuaM.Weapons;

/// <summary>
/// Whether the sight of a wielded gun is lowered: no look ahead, no wider view and no wielded bonus of its optic.
/// Added the first time the sight is lowered and reset when the gun is unwielded.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
[Access(typeof(GunAimToggleSystem))]
public sealed partial class GunAimToggleComponent : Component
{
    [DataField, AutoNetworkedField]
    public bool Lowered;
}
