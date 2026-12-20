/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using System.IO;
using Content.Client.Instruments;
using Content.Client.Instruments.MidiParser;
using NUnit.Framework;
using Robust.Shared.Audio.Midi;

namespace Content.Tests.Client._LuaM;

[TestFixture]
public sealed class MidiPlaybackTest
{
    [Test]
    public void IdleSynthSkipsOnlyStandaloneReset()
    {
        var reset = RobustMidiEvent.SystemReset(0);
        var note = new RobustMidiEvent(0x90, 60, 55, 10);
        Assert.That(InstrumentSystem.IsResetOnly(new[] { reset }), Is.True);
        Assert.That(InstrumentSystem.IsResetOnly(new[] { reset, note }), Is.False);
        Assert.That(InstrumentSystem.IsResetOnly(new[] { note }), Is.False);
    }

    [Test]
    public void ReadFileKeepsTrackNameAndRunningStatus()
    {
        byte[] file =
        {
            77, 84, 104, 100, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96,
            77, 84, 114, 107, 0, 0, 0, 18,
            0, 255, 3, 3, 65, 66, 67, 0, 144, 60, 55, 96, 60, 0, 0, 255, 47, 0,
        };
        using var stream = new MemoryStream(file);
        var (data, tracks) = MidiParser.ReadFile(stream);
        Assert.That(data, Is.EqualTo(file));
        Assert.That(tracks, Has.Length.EqualTo(1));
        Assert.That(tracks![0].TrackName, Is.EqualTo("ABC"));

        // An impossible text length must fail before attempting to allocate its buffer.
        file[25] = 0xff;
        file[26] = 0xff;
        file[27] = 0xff;
        file[28] = 0x7f;
        Assert.That(MidiParser.TryGetMidiTracks(file, out _, out _), Is.False);
        Assert.That(MidiParser.TryGetMidiTracks(new byte[3], out _, out _), Is.False);
    }

    [Test]
    public void OversizeFileIsRejectedBeforeReading()
    {
        using var stream = new MemoryStream(new byte[MidiParser.FileSizeLimit + 1]);
        Assert.Throws<InvalidDataException>(() => MidiParser.ReadFile(stream));
        Assert.That(stream.Position, Is.Zero);
    }
}
