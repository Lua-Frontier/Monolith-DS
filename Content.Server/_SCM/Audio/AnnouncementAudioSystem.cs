using Content.Shared._SCM.Audio;
using Robust.Shared.Audio.Components;

namespace Content.Server._SCM.Audio;

public sealed partial class AnnouncementAudioSystem : EntitySystem
{
    public void Mark((EntityUid Entity, AudioComponent Component)? audio)
    {
        if (audio is { } stream)
            EnsureComp<AnnouncementAudioComponent>(stream.Entity);
    }
}
