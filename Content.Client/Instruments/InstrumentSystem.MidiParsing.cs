using Content.Shared.Instruments;
using Robust.Shared.Audio.Midi;

namespace Content.Client.Instruments;

public sealed partial class InstrumentSystem
{
    // LuaM-start
    private void SetChannels(EntityUid uid, MidiTrack[] tracks)
    {
        var resolvedTracks = new List<MidiTrack?>();
        for (var index = 0; index < tracks.Length && resolvedTracks.Count < RobustMidiEvent.MaxChannels; index++)
        {
            var midiTrack = tracks[index];
            if (midiTrack.ProgramName is { } key)
                midiTrack.ProgramName = Loc.GetString(key);
            // LuaM-end
            if (midiTrack is { TrackName: null, ProgramName: null, InstrumentName: null})
                continue;

            switch (midiTrack)
            {
                case { TrackName: not null, ProgramName: not null }:
                case { TrackName: not null, InstrumentName: not null }:
                case { TrackName: not null }:
                case { ProgramName: not null }:
                    resolvedTracks.Add(midiTrack);
                    break;
                default:
                    resolvedTracks.Add(null); // Used so the channel still displays as MIDI Channel X and doesn't just take the next valid one in the UI
                    break;
            }

        }

        RaiseNetworkEvent(new InstrumentSetChannelsEvent(GetNetEntity(uid), resolvedTracks.ToArray())); // LuaM
        Log.Debug($"Resolved {resolvedTracks.Count} channels.");
    }
}
