/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.GameStates;

namespace Content.Shared._LuaM.Boombox;

// Replicate the timeline, leaving each listener's audio source local.
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class BoomboxPlaybackComponent : Component
{
    [AutoNetworkedField] public string Path = string.Empty;
    [AutoNetworkedField] public TimeSpan Start;
    [AutoNetworkedField] public TimeSpan Duration;
    [AutoNetworkedField] public bool Paused;
    [AutoNetworkedField] public int Volume;
    [AutoNetworkedField] public bool Vehicle;

    // Client only. Reapplying an unchanged server state must not seek the decoder.
    public EntityUid? LocalStream;
    public TimeSpan LocalStart;
    public bool LoadFailed; // LuaM: a timeline always refers to the same file.
}
