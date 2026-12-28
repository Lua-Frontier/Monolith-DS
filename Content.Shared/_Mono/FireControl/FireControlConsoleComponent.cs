// SCM-start
using Content.Shared.Shuttles.BUIStates;
using Robust.Shared.GameStates;
// SCM-end

namespace Content.Shared._Mono.FireControl;

/// <summary>
/// These are for the consoles that provide the user interface for fire control servers.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState] // SCM
public sealed partial class FireControlConsoleComponent : Component
{
    // SCM-start
    // Kept separate from the frequently refreshed weapon and shield UI state.
    [AutoNetworkedField]
    public DockingInterfaceState? DockState;
    // SCM-end

    [ViewVariables]
    public EntityUid? ConnectedServer = null;

    /// <summary>
    /// When we last made an admin log of someone firing using this console.
    /// Used to not put too much strain on server performance.
    /// </summary>
    [ViewVariables]
    public TimeSpan? NextLog = null;

    [DataField]
    public TimeSpan LogSpacing = TimeSpan.FromSeconds(1);

    [DataField]
    public float LogGridLookupRange = 1024f;

// SCM-start:
    [ViewVariables]
    public TimeSpan? NextUiUpdate;

    [DataField]
    public TimeSpan UiUpdateSpacing = TimeSpan.FromSeconds(0.5);
// SCM-end.
}
