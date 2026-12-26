using Robust.Shared.Configuration;

namespace Content.Shared._SCM.Chat;

[CVarDefs]
public sealed class ChatPhrasesCVars
{
    public static readonly CVarDef<string> RadioKeyOverrides =
        CVarDef.Create("scm.radio_key_overrides", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> Phrases =
        CVarDef.Create("scm.chat_phrases", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<bool> EmotePanelEnabled =
        CVarDef.Create("scm.emote_panel_enabled", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> EmotePanelItems =
        CVarDef.Create("scm.emote_panel_items", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> EmotePanelHiddenTabs =
        CVarDef.Create("scm.emote_panel_hidden_tabs", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<int> EmotePanelColumns =
        CVarDef.Create("scm.emote_panel_columns", 3, CVar.CLIENTONLY | CVar.ARCHIVE);
}
