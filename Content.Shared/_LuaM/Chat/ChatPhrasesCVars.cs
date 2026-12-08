using Robust.Shared.Configuration;

namespace Content.Shared._LuaM.Chat;

[CVarDefs]
public sealed class ChatPhrasesCVars
{
    public static readonly CVarDef<string> RadioKeyOverrides =
        CVarDef.Create("luam.radio_key_overrides", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> Phrases =
        CVarDef.Create("luam.chat_phrases", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<bool> EmotePanelEnabled =
        CVarDef.Create("luam.emote_panel_enabled", true, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> EmotePanelItems =
        CVarDef.Create("luam.emote_panel_items", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> EmotePanelHiddenTabs =
        CVarDef.Create("luam.emote_panel_hidden_tabs", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<int> EmotePanelColumns =
        CVarDef.Create("luam.emote_panel_columns", 3, CVar.CLIENTONLY | CVar.ARCHIVE);
}
