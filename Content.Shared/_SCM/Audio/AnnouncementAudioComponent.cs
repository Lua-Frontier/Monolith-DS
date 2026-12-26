using Robust.Shared.GameStates;

namespace Content.Shared._SCM.Audio;

[RegisterComponent, NetworkedComponent]
public sealed partial class AnnouncementAudioComponent : Component
{
    [ViewVariables]
    public float BaseVolume;
}
