using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.IO; // LuaM
using Content.Shared.Instruments;

namespace Content.Client.Instruments.MidiParser;

public static class MidiParser
{
    // LuaM-start
    internal const int FileSizeLimit = 2_000_000; // Same limit as the signed client engine.

    internal static (byte[] Data, MidiTrack[]? Tracks) ReadFile(Stream file)
    {
        var length = file.Length - file.Position;
        if (length is <= 0 or > FileSizeLimit)
            throw new InvalidDataException("MIDI file is empty or exceeds 2 MB.");

        var data = new byte[(int)length];
        var offset = 0;
        while (offset < data.Length)
        {
            var count = file.Read(data, offset, data.Length - offset);
            if (count == 0)
                throw new InvalidDataException("Incomplete MIDI file.");
            offset += count;
        }

        // Track names are optional. FluidSynth also accepts files our metadata reader cannot parse.
        TryGetMidiTracks(data, out var tracks, out _);
        return (data, tracks);
    }
    // LuaM-end

    // Thanks again to http://www.somascape.org/midi/tech/mfile.html
    public static bool TryGetMidiTracks(
        byte[] data,
        [NotNullWhen(true)] out MidiTrack[]? tracks,
        [NotNullWhen(false)] out string? error)
    {
        // LuaM-start
        try
        {
            return TryParseTracks(data, out tracks, out error);
        }
        catch (InvalidDataException ex)
        {
            tracks = null;
            error = ex.Message;
            return false;
        }
    }

    private static bool TryParseTracks(
        byte[] data,
        [NotNullWhen(true)] out MidiTrack[]? tracks,
        [NotNullWhen(false)] out string? error)
    {
        // LuaM-end
        tracks = null;
        error = null;

        var stream = new MidiStreamWrapper(data);

        if (stream.ReadString(4) != "MThd")
        {
            error = "Invalid file header";
            return false;
        }

        var headerLength = stream.ReadUInt32();
        // MIDI specs define that the header is 6 bytes, we only look at the 6 bytes, if its more, we skip ahead.

        stream.Skip(2); // format
        var trackCount = stream.ReadUInt16();
        stream.Skip(2); // time div

        // We now skip ahead if we still have any header length left
        // LuaM-start
        if (headerLength < 6 || headerLength > data.Length - 8)
            throw new InvalidDataException("Invalid MIDI header length.");
        // LuaM-end
        stream.Skip((int)(headerLength - 6));

        var parsedTracks = new List<MidiTrack>();

        for (var i = 0; i < trackCount; i++)
        {
            if (stream.ReadString(4) != "MTrk")
            {
                tracks = null;
                error = "Track contains invalid header";
                return false;
            }

            var track = new MidiTrack();

            var trackLength = stream.ReadUInt32();
            var trackEnd = stream.StreamPosition + trackLength;
            // LuaM-start
            if (trackEnd > data.Length)
                throw new InvalidDataException("Incomplete MIDI track.");
            // LuaM-end
            var hasMidiEvent = false;
            byte? lastStatusByte = null;

            while (stream.StreamPosition < trackEnd)
            {
                stream.ReadVariableLengthQuantity();

                /*
                 * If the first (status) byte is less than 128 (hex 80), this implies that running status is in effect,
                 * and that this byte is actually the first data byte (the status carrying over from the previous MIDI event).
                 * This can only be the case if the immediately previous event was also a MIDI event,
                 * i.e. SysEx and Meta events interrupt (clear) running status.
                 * See http://www.somascape.org/midi/tech/mfile.html#events
                 */

                var firstByte = stream.ReadByte();
                if (firstByte >= 0x80)
                {
                    lastStatusByte = firstByte;
                }
                else
                {
                    // Running status: push byte back for reading as data
                    stream.Skip(-1);
                }

                // The first event in each MTrk chunk must specify status.
                if (lastStatusByte == null)
                {
                    tracks = null;
                    error = "Track data not valid, expected status byte, got nothing.";
                    return false;
                }

                var eventType = (byte)(lastStatusByte & 0xF0);

                switch (lastStatusByte)
                {
                    // Meta events
                    case 0xFF:
                    {
                        var metaType = stream.ReadByte();
                        var metaLength = stream.ReadVariableLengthQuantity();
                        // LuaM-start
                        lastStatusByte = null;
                        if (metaLength > trackEnd - stream.StreamPosition)
                            throw new InvalidDataException("MIDI metadata exceeds track length.");

                        // Skip lyrics, markers and duplicate names without allocating or decoding text.
                        if (!(metaType == 0x03 && track.TrackName == null ||
                              metaType == 0x04 && track.InstrumentName == null))
                        {
                            stream.Skip((int)metaLength);
                            break;
                        }

                        var metaData = stream.ReadBytes((int)metaLength);
                        // LuaM-end
                        // This string can potentially contain control characters, including 0x00 which can cause problems if it ends up in database entries via admin logs
                        // we sanitize TrackName and InstrumentName after they have been send to the server
                        var text = Encoding.ASCII.GetString(metaData, 0, (int)metaLength);
                        switch (metaType)
                        {
                            case 0x03 when track.TrackName == null:
                                track.TrackName = text;
                                break;
                            case 0x04 when track.InstrumentName == null:
                                track.InstrumentName = text;
                                break;
                        }

                        // still here? then we dont care about the event
                        break;
                    }

                    // SysEx events
                    case 0xF0:
                    case 0xF7:
                    {
                        var sysexLength = stream.ReadVariableLengthQuantity();
                        stream.Skip((int)sysexLength);
                        // Sysex events and meta-events cancel any running status which was in effect.
                        // Running status does not apply to and may not be used for these messages.
                        lastStatusByte = null;
                        break;
                    }


                    default:
                        switch (eventType)
                        {
                            // Program Change
                            case 0xC0:
                            {
                                var programNumber = stream.ReadByte();
                                if (track.ProgramName == null)
                                {
                                    if (programNumber < Enum.GetValues<MidiInstrument>().Length)
                                        track.ProgramName = $"instruments-component-menu-midi-channel-{((MidiInstrument)programNumber).GetStringRep()}"; // LuaM: resolve on the game thread.
                                }
                                break;
                            }

                            case 0x80: // Note Off
                            case 0x90: // Note On
                            case 0xA0: // Polyphonic Key Pressure
                            case 0xB0: // Control Change
                            case 0xE0: // Pitch Bend
                            {
                                hasMidiEvent = true;
                                stream.Skip(2);
                                break;
                            }

                            case 0xD0: // Channel Pressure
                            {
                                hasMidiEvent = true;
                                stream.Skip(1);
                                break;
                            }

                            default:
                                error = $"Unknown MIDI event type {lastStatusByte:X2}";
                                tracks = null;
                                return false;
                        }
                        break;
                }
            }


            // LuaM-start
            if (stream.StreamPosition != trackEnd)
                throw new InvalidDataException("MIDI event exceeds track length.");
            // LuaM-end
            if (hasMidiEvent)
                parsedTracks.Add(track);
        }

        tracks = parsedTracks.ToArray();

        return true;
    }
}
