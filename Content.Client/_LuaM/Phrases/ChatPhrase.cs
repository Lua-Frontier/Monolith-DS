using System.Text;
using Content.Shared.Chat;

namespace Content.Client._LuaM.Phrases;

public enum ChatPhraseTarget : byte
{
    Say,
    Radio,
    Emote,
}

public sealed class ChatPhrase
{
    public const int MaxName = 24;
    public const int MaxCount = 24;

    public static readonly string CommonChannel = SharedChatSystem.CommonChannel.Id;

    public string Id = Guid.NewGuid().ToString("N");
    public string Name = string.Empty;
    public string Text = string.Empty;
    public string Icon = string.Empty;
    public ChatPhraseTarget Target = ChatPhraseTarget.Say;
    public string Channel = CommonChannel;
    public PhraseKey Key;

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Loc.GetString("chat-phrases-unnamed") : Name;

    public ChatPhrase Clone()
    {
        return (ChatPhrase) MemberwiseClone();
    }
}

public static class ChatPhraseCodec
{
    private const char FieldSep = '|';
    private const char RecordSep = '^';
    private const char Escape = '\\';

    public static string Serialize(IEnumerable<ChatPhrase> phrases)
    {
        var sb = new StringBuilder();
        var first = true;
        foreach (var phrase in phrases)
        {
            if (!first)
                sb.Append(RecordSep);
            first = false;

            Write(sb, phrase.Name);
            sb.Append(FieldSep);
            Write(sb, phrase.Text);
            sb.Append(FieldSep);
            Write(sb, phrase.Icon);
            sb.Append(FieldSep);
            sb.Append(TargetCode(phrase.Target));
            sb.Append(FieldSep);
            Write(sb, phrase.Channel);
            sb.Append(FieldSep);
            Write(sb, phrase.Key.Serialize());
            sb.Append(FieldSep);
            Write(sb, phrase.Id);
        }

        return sb.ToString();
    }

    public static List<ChatPhrase> Deserialize(string value)
    {
        var result = new List<ChatPhrase>();
        var fields = new List<string>();
        var current = new StringBuilder();

        for (var i = 0; i <= value.Length; i++)
        {
            if (i == value.Length || value[i] == RecordSep)
            {
                fields.Add(current.ToString());
                current.Clear();
                if (TryBuild(fields, result.Count) is { } phrase && result.Count < ChatPhrase.MaxCount)
                    result.Add(phrase);
                fields.Clear();
                continue;
            }

            var c = value[i];
            if (c == FieldSep)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else if (c == Escape && i + 1 < value.Length)
            {
                i++;
                current.Append(value[i] == 'n' ? '\n' : value[i]);
            }
            else
            {
                current.Append(c);
            }
        }

        return result;
    }

    private static char TargetCode(ChatPhraseTarget target)
    {
        return target switch
        {
            ChatPhraseTarget.Radio => 'r',
            ChatPhraseTarget.Emote => 'e',
            _ => 's',
        };
    }

    private static ChatPhrase? TryBuild(List<string> fields, int index)
    {
        if (fields.Count < 6 || string.IsNullOrWhiteSpace(fields[1]))
            return null;

        return new ChatPhrase
        {
            Id = fields.Count > 6 && fields[6].Length > 0 ? fields[6] : $"old{index}",
            Name = fields[0],
            Text = fields[1],
            Icon = fields[2],
            Target = fields[3] switch
            {
                "r" => ChatPhraseTarget.Radio,
                "e" => ChatPhraseTarget.Emote,
                _ => ChatPhraseTarget.Say,
            },
            Channel = fields[4],
            Key = PhraseKey.Parse(fields[5]),
        };
    }

    private static void Write(StringBuilder sb, string value)
    {
        foreach (var c in value)
        {
            switch (c)
            {
                case '\r':
                    break;
                case '\n':
                    sb.Append(Escape).Append('n');
                    break;
                case FieldSep or RecordSep or Escape:
                    sb.Append(Escape).Append(c);
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }
}
