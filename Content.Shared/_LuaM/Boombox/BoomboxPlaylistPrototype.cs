/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Linq;
using Content.Shared.Audio.Jukebox;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Boombox;

[Prototype]
public sealed partial class BoomboxPlaylistPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField]
    public bool UseJukebox;

    [DataField]
    public List<BoomboxTrack> Tracks = new();

    public IReadOnlyList<BoomboxTrack> GetTracks(IPrototypeManager prototypes)
    {
        if (!UseJukebox)
            return Tracks;

        // Both sides must agree on indices even when the OS locales differ.
        return prototypes.EnumeratePrototypes<JukeboxPrototype>()
            .OrderBy(song => song.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(song => song.ID, StringComparer.Ordinal)
            .Select(song => new BoomboxTrack { Name = song.Name.Replace('\u2014', '-'), Sound = song.Path })
            .ToArray();
    }
}

[DataDefinition]
public sealed partial class BoomboxTrack
{
    [DataField(required: true)]
    public string Name = string.Empty;

    [DataField(required: true)]
    public SoundPathSpecifier Sound = default!;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class BoomboxChipComponent : Component
{
    [DataField(required: true)]
    public ProtoId<BoomboxPlaylistPrototype> Playlist;
}
