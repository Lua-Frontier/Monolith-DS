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

    // LuaM-start: albums can keep their authored track sequence.
    [DataField]
    public bool PreserveOrder;
    // LuaM-end

    [DataField]
    public List<BoomboxTrack> Tracks = new();

    public IReadOnlyList<BoomboxTrack> GetTracks(IPrototypeManager prototypes)
    {
        // LuaM-start: use the same order on server and client regardless of OS locale.
        if (!UseJukebox && PreserveOrder)
            return Tracks;

        IEnumerable<BoomboxTrack> tracks = Tracks;
        if (UseJukebox)
        {
            tracks = prototypes.EnumeratePrototypes<JukeboxPrototype>()
                .Select(song => new BoomboxTrack { Name = song.Name.Replace('\u2014', '-'), Sound = song.Path });
        }

        return tracks.OrderBy(track => track.Name.Replace('ё', 'е').Replace('Ё', 'Е'), StringComparer.OrdinalIgnoreCase)
            .ThenBy(track => track.Sound.Path.ToString(), StringComparer.Ordinal)
            .ToArray();
        // LuaM-end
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
