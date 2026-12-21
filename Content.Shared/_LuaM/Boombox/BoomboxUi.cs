/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Boombox;

[Serializable, NetSerializable]
public enum BoomboxUiKey : byte { Key }

[Serializable, NetSerializable]
public enum BoomboxVisuals : byte { Playing, Chip, Light }

[Serializable, NetSerializable]
public enum BoomboxMode : byte { Single, Playlist, RepeatOne }

[Serializable, NetSerializable]
public enum BoomboxAction : byte { Select, PlayPause, Stop, CycleMode, Volume, Seek, Eject }

[Serializable, NetSerializable]
public sealed class BoomboxMessage(BoomboxAction action, int value, BoomboxUiState state) : BoundUserInterfaceMessage
{
    public readonly BoomboxAction Action = action;
    public readonly int Value = value;
    // LuaM-start: identify the chip and track the player saw when issuing the command.
    public readonly int TrackIndex = state.Index;
    public readonly uint Revision = state.Revision;
    // LuaM-end
}

[Serializable, NetSerializable]
public sealed class BoomboxUiState(
    string? playlist, string chipName, int index, BoomboxMode mode, int volume,
    bool playing, bool paused, TimeSpan start, TimeSpan duration, uint revision) : BoundUserInterfaceState
{
    public readonly string? Playlist = playlist;
    public readonly string ChipName = chipName;
    public readonly int Index = index;
    public readonly BoomboxMode Mode = mode;
    public readonly int Volume = volume;
    public readonly bool Playing = playing;
    public readonly bool Paused = paused;
    // While paused this is the elapsed time rather than an absolute timestamp.
    public readonly TimeSpan Start = start;
    public readonly TimeSpan Duration = duration;
    public readonly uint Revision = revision;
}
