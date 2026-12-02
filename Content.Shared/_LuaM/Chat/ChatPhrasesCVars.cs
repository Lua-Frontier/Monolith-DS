using Robust.Shared.Configuration;

namespace Content.Shared._LuaM.Chat;

[CVarDefs]
public sealed class ChatPhrasesCVars
{
    public static readonly CVarDef<string> RadioKeyOverrides =
        CVarDef.Create("luam.radio_key_overrides", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);

    public static readonly CVarDef<string> Phrases =
        CVarDef.Create("luam.chat_phrases", string.Empty, CVar.CLIENTONLY | CVar.ARCHIVE);
}
