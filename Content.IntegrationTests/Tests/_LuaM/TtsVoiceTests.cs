/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.IO;
using Content.Client.Corvax.TTS;
using Content.Shared.Corvax.TTS;
using Robust.Shared.ContentPack;
using Robust.Shared.GameObjects;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class TtsVoiceTests
{
    // -- Буфер OpenAL сборщик мусора не освобождает: после окончания реплики его должна освободить система
    [Test]
    public async Task FinishedLineIsFreed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Fresh = true });
        var client = pair.Client;
        var tts = client.System<TTSSystem>();
        byte[] clip = default!;

        await client.WaitPost(() =>
        {
            using var stream = client.Resolve<IResourceManager>().ContentFileRead(new ResPath("/Audio/Effects/beep1.ogg"));
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            clip = copy.ToArray();
            for (var i = 0; i < 3; i++)
            {
                client.EntMan.EventBus.RaiseEvent(EventSource.Network, new PlayTTSEvent(clip));
            }
        });

        Assert.That(tts.LoadedLines, Is.Zero, "A line was decoded the moment it arrived.");
        await client.WaitRunTicks(1);
        Assert.That(tts.LoadedLines, Is.EqualTo(1), "More than one line was decoded in a frame.");
        await client.WaitRunTicks(2);
        Assert.That(tts.LoadedLines, Is.EqualTo(3));

        // Finished voices are looked for every 0.1 s of real time, and a test runs ticks faster than that.
        for (var i = 0; i < 40 && tts.LoadedLines > 0; i++)
        {
            await pair.RunTicksSync(30);
            await Task.Delay(50);
        }

        Assert.That(tts.LoadedLines, Is.Zero, "Finished lines were never freed.");
        await pair.CleanReturnAsync();
    }
}
