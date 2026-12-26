using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameStates;

namespace Content.Shared.Weapons.Ranged.Components;

[RegisterComponent, NetworkedComponent] // SCM
[Access(typeof(SharedGunSystem), typeof(Content.Shared._SCM.Performance.DeletedRefStateSystem))] // SCM
public sealed partial class TargetedProjectileComponent : Component
{
    [DataField] // SCM
    public EntityUid Target;
}
