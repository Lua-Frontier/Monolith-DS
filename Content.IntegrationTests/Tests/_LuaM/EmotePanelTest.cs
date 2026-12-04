#nullable enable
using Content.Client._LuaM.EmotePanel;
using Content.Client._Shitcode.UserActions;
using Content.Client._Shitcode.UserActions.Tabs;
using Content.Client.UserInterface.Screens;
using Content.Shared._LuaM.Chat;
using Content.Shared.CCVar;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class EmotePanelTest
{
    [Test]
    public async Task SettingsApplyWhenLayoutChanges()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false, Dirty = true });
        var client = pair.Client;
        var cfg = client.CfgMan;
        var ui = client.ResolveDependency<IUserInterfaceManager>();

        await client.WaitPost(() =>
        {
            cfg.SetCVar(CCVars.UILayout, nameof(ScreenType.Default));
            cfg.SetCVar(ChatPhrasesCVars.EmotePanelEnabled, false);
            cfg.SetCVar(ChatPhrasesCVars.EmotePanelItems, "-");
            cfg.SetCVar(ChatPhrasesCVars.EmotePanelHiddenTabs, "StatusTabControl");
            cfg.SetCVar(CCVars.UILayout, nameof(ScreenType.Separated));
        });
        await pair.RunTicksSync(5);

        await client.WaitAssertion(() =>
        {
            Assert.That(ui.ActiveScreen, Is.TypeOf<SeparatedChatGameScreen>());
            var panel = ((SeparatedChatGameScreen) ui.ActiveScreen!).UserActionsPanel;
            Assert.That(panel.Visible, Is.False);

            cfg.SetCVar(ChatPhrasesCVars.EmotePanelEnabled, true);
            Assert.That(panel.Visible, Is.True);

            var tabs = panel.FindControl<TabContainer>("TabContainer");
            Assert.That(tabs.GetTabVisible(0), Is.False);
            Assert.That(tabs.GetTabVisible(1), Is.True);
            Assert.That(tabs.CurrentTab, Is.EqualTo(1));

            var emotes = panel.FindControl<EmotesTabControl>("EmotesTabControl");
            var empty = emotes.FindControl<Label>("EmptyLabel");
            var list = emotes.FindControl<GridContainer>("EmotesList");
            Assert.That(empty.Visible, Is.True);
            Assert.That(list.ChildCount, Is.Zero);

            ui.GetUIController<EmotePanelUIController>().Reset();
            Assert.That(empty.Visible, Is.False);
            Assert.That(list.ChildCount, Is.GreaterThan(0));
            Assert.That(tabs.GetTabVisible(0), Is.True);
        });

        await pair.CleanReturnAsync();
    }
}
