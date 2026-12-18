/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._LuaM.Boombox;

namespace Content.Server._LuaM.Boombox;

[RegisterComponent, Access(typeof(BoomboxSystem))]
public sealed partial class BoomboxComponent : Component
{
    public const string Slot = SharedVehicleRadioSystem.Slot;

    public EntityUid? Chip;
    public string? Playlist;
    public IReadOnlyList<BoomboxTrack> Tracks = Array.Empty<BoomboxTrack>();
    public uint Revision;
    public int Index;
    public int Volume = 50;
    public BoomboxMode Mode;
    public EntityUid? Stream;
    public TimeSpan Start;
    public TimeSpan Duration;
    public bool Paused;
    public TimeSpan NextInput;
    public TimeSpan NextAnchorCheck;
}
