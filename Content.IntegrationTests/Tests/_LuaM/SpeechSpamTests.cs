/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System;
using System.Linq;
using Content.Client.UserInterface.Systems.Chat;
using Content.Server._LuaM.Chat;
using Content.Server.Chat.Systems;
using Content.Shared.Chat;
using Content.Shared.Mind;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Maths;
using Result = Content.Server._LuaM.Chat.SpeechSpamFilter.Result;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class SpeechSpamTests
{
    [Test]
    public void RollingWindowOnlyCountsConsecutiveAllowedMessages()
    {
        var filter = new SpeechSpamFilter();
        Result Say(double time, string text = "Огонь!") => filter.CheckRepeat(text, TimeSpan.FromSeconds(time));

        Assert.That(Say(0), Is.EqualTo(Result.Allow));
        Assert.That(Say(0.5), Is.EqualTo(Result.Allow));
        Assert.That(Say(1, "ОГОНЬ!"), Is.EqualTo(Result.Cough));
        Assert.That(Say(2.9), Is.EqualTo(Result.Suppress));
        Assert.That(Say(3), Is.EqualTo(Result.Allow));
        Assert.That(Say(3.1), Is.EqualTo(Result.Suppress));
        Assert.That(Say(3.2, "Огонь!!"), Is.EqualTo(Result.Allow));
        Assert.That(Say(3.3), Is.EqualTo(Result.Allow));
        Assert.That(Say(3.4), Is.EqualTo(Result.Allow));
    }

    [Test]
    public async Task RadioDeadAndLocalChatReachTheRightChannels()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var map = await pair.CreateTestMap();
        var player = pair.Player!;
        EntityUid mob = default;
        await server.WaitPost(() =>
        {
            mob = server.EntMan.SpawnEntity("MobHuman", map.GridCoords);
            var minds = server.System<SharedMindSystem>();
            var mind = minds.CreateMind(player.UserId, "Chat test");
            minds.TransferTo(mind, mob);
            server.PlayerMan.SetAttachedEntity(player, mob);
        });
        await pair.RunTicksSync(5);

        var ui = client.ResolveDependency<IUserInterfaceManager>().GetUIController<ChatUIController>();
        var start = ui.History.Count;
        await server.WaitPost(() =>
        {
            var chat = server.System<ChatSystem>();
            void Say(string text) => chat.TrySendInGameICMessage(mob, text, InGameICChatType.Speak,
                ChatTransmitRange.Normal, player: player);
            Say(";dsHtTp://");
            chat.TrySendInGameOOCMessage(mob, "sdhDiSCORdsgs", InGameOOCChatType.Dead, false, player: player);
            chat.TrySendInGameOOCMessage(mob, "discord", InGameOOCChatType.Looc, false, player: player);
            for (var i = 0; i < 4; i++)
                Say("Проверка!");
        });
        await pair.RunTicksSync(5);

        await client.WaitAssertion(() =>
        {
            var messages = ui.History.Skip(start).Select(entry => entry.Msg).ToArray();
            Assert.That(messages.Count(m => m.Channel == ChatChannel.Server && m.MessageColorOverride == Color.Orange &&
                m.Message == Loc.GetString("luam-chat-cannot-say")), Is.EqualTo(2));
            Assert.That(messages.Count(m => m.Channel == ChatChannel.LOOC && m.Message == "discord"), Is.EqualTo(1));
            Assert.That(messages.Count(m => m.Channel == ChatChannel.Local), Is.EqualTo(2));
            Assert.That(messages.Count(m => m.Channel == ChatChannel.Emotes &&
                m.Message == Loc.GetString("chat-emote-msg-cough")), Is.EqualTo(1));
            Assert.That(messages.Any(m => m.Channel != ChatChannel.LOOC &&
                SpeechSpamFilter.ContainsBlockedText(m.Message)), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
