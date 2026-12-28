/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server.Corvax.TTS;
using Content.Shared.CCVar;
// SCM-start
using Moq;
using Robust.Shared.Network;
using Robust.Shared.Player;
// SCM-end
using Robust.Shared.GameObjects;
using Robust.Shared.Configuration;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class TtsRadioOptOutTest
{
    // SCM-start
    [Test]
    public void DelayedAnnouncementSkipsDisconnectedSession()
    {
        var channel = new Mock<INetChannel>();
        var session = new Mock<ICommonSession>();
        session.SetupGet(s => s.Channel).Returns(channel.Object);
        channel.SetupGet(c => c.IsConnected).Returns(true);
        var recipients = Filter.SinglePlayer(session.Object);
        Assert.That(TTSSystem.ConnectedRecipients(recipients).Count, Is.EqualTo(1));

        channel.SetupGet(c => c.IsConnected).Returns(false);
        Assert.That(TTSSystem.ConnectedRecipients(recipients).Count, Is.Zero);
        Assert.That(recipients.Count, Is.EqualTo(1));
    }
    // SCM-end

    [Test]
    public async Task ServerLearnsThatRadioVoicesAreOff()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Fresh = true });
        var config = pair.Server.Resolve<INetConfigurationManager>();

        var session = pair.Player!;
        var tts = pair.Server.System<TTSSystem>();
        var map = await pair.CreateTestMap();
        EntityUid receiver = default;
        await pair.Server.WaitAssertion(() =>
        {
            receiver = pair.Server.EntMan.SpawnEntity(null, map.GridCoords);
            pair.Server.PlayerMan.SetAttachedEntity(session, receiver);
            Assert.That(config.GetClientCVar(session.Channel, CCVars.RadioTTSSoundsEnabled), Is.True);
            Assert.That(tts.GetRadioListener(receiver), Is.SameAs(session));
        });

        await pair.Client.WaitPost(() => pair.Client.CfgMan.SetCVar(CCVars.RadioTTSSoundsEnabled, false));
        await pair.RunTicksSync(10);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(config.GetClientCVar(session.Channel, CCVars.RadioTTSSoundsEnabled), Is.False);
            Assert.That(tts.GetRadioListener(receiver), Is.Null);
        });

        await pair.Client.WaitPost(() => pair.Client.CfgMan.SetCVar(CCVars.RadioTTSSoundsEnabled, true));
        await pair.RunTicksSync(10);
        await pair.Server.WaitAssertion(() =>
        {
            Assert.That(tts.GetRadioListener(receiver), Is.SameAs(session));
            pair.Server.PlayerMan.SetAttachedEntity(session, null);
            Assert.That(tts.GetRadioListener(receiver), Is.Null);
        });
        await pair.CleanReturnAsync();
    }
}
