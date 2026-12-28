using Content.Shared.Actions;
using Robust.Shared.GameStates;

namespace Content.Shared._SCM.Mibosi;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause, UnsavedComponent]
public sealed partial class MibosiRageComponent : Component
{
    public const float DamageMultiplier = 1.5f;

    [ViewVariables, AutoNetworkedField, AutoPausedField]
    public TimeSpan EndsAt;

    [ViewVariables, AutoPausedField]
    public TimeSpan NextHeal;

    [ViewVariables]
    public EntityUid? Breathing;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause, UnsavedComponent]
public sealed partial class MibosiDyingComponent : Component
{
    [ViewVariables, AutoNetworkedField, AutoPausedField]
    public TimeSpan EndsAt;
}

public sealed partial class MibosiRageEvent : InstantActionEvent;
