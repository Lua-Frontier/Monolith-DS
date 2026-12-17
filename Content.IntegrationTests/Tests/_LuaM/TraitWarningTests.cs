/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System;
using System.Linq;
using System.Reflection;
using Content.Client._LuaM.Lobby.Traits;
using Content.Client.Lobby;
using Content.Shared.Preferences;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class TraitWarningTests
{
    [Test]
    public async Task CancelKeepsLobbyAndConfirmRemembersSelectedTraits()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Dirty = true });
        var client = pair.Client;
        await pair.RunTicksSync(2);
        await client.WaitAssertion(() =>
        {
            var prefs = client.ResolveDependency<IClientPreferencesManager>();
            var prototypes = client.ResolveDependency<IPrototypeManager>();
            var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human")
                .WithTraitPreference("Ironman", prototypes)
                .WithTraitPreference("Heretic", prototypes);
            prefs.UpdateCharacter(profile, prefs.Preferences.SelectedCharacterIndex);
            var system = client.System<TraitWarningSystem>();
            var root = client.ResolveDependency<IUserInterfaceManager>().WindowRoot;
            var joined = 0;
            void Join() => system.RequestJoin(() => joined++);
            TraitWarningWindow Window() => root.Children.OfType<TraitWarningWindow>().Single();
            void Click(string name)
            {
                var button = Window().FindControl<Button>(name);
                var handler = (Delegate) typeof(BaseButton).GetField("OnPressed",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(button)!;
                handler.DynamicInvoke(new BaseButton.ButtonEventArgs(button, null!));
            }

            Join();
            Join();
            Assert.That(Window().FindControl<BoxContainer>("Warnings").ChildCount, Is.EqualTo(2));
            Click("Cancel");
            Assert.That(joined, Is.Zero);
            Join();
            Click("Confirm");
            Assert.That(joined, Is.EqualTo(1));
            Join();
            Assert.That(joined, Is.EqualTo(2));
            Assert.That(root.Children.OfType<TraitWarningWindow>(), Is.Empty);
        });
        await pair.CleanReturnAsync();
    }
}
