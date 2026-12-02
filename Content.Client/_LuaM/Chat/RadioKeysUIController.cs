using System.Linq;
using System.Text;
using Content.Shared._LuaM.Chat;
using Content.Shared.Chat;
using Content.Shared.Radio;
using Robust.Client.UserInterface.Controllers;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Chat;

public sealed partial class RadioKeysUIController : UIController
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    private Dictionary<string, char> _overrides = new();
    private Dictionary<char, char> _rewrite = new();

    public override void Initialize()
    {
        base.Initialize();
        _cfg.OnValueChanged(ChatPhrasesCVars.RadioKeyOverrides, OnCVarChanged, true);
        _proto.PrototypesReloaded += OnPrototypesReloaded;
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<RadioChannelPrototype>())
            Rebuild();
    }

    private void OnCVarChanged(string value)
    {
        _overrides = Parse(value);
        Rebuild();
    }

    public IReadOnlyDictionary<string, char> Overrides => _overrides;

    public static bool IsReservedKey(char key)
    {
        return key is SharedChatSystem.DefaultChannelKey or SharedChatSystem.DefaultChannelAltKey
            || char.IsWhiteSpace(key)
            || key is SharedChatSystem.RadioCommonPrefix or SharedChatSystem.RadioChannelPrefix or SharedChatSystem.RadioChannelAltPrefix;
    }

    public IEnumerable<RadioChannelPrototype> Channels()
    {
        return _proto.EnumeratePrototypes<RadioChannelPrototype>()
            .Where(c => c.KeyCode != '\0' && c.KeyCode != SharedChatSystem.RadioCommonPrefix)
            .OrderBy(c => Loc.GetString(c.Name));
    }

    public char GetKey(RadioChannelPrototype channel)
    {
        return _overrides.TryGetValue(channel.ID, out var key) ? key : channel.KeyCode;
    }

    public string RewriteInput(string text)
    {
        if (_rewrite.Count == 0 || text.Length < 2)
            return text;

        if (text[0] != SharedChatSystem.RadioChannelPrefix && text[0] != SharedChatSystem.RadioChannelAltPrefix)
            return text;

        if (!_rewrite.TryGetValue(char.ToLowerInvariant(text[1]), out var real))
            return text;

        return string.Concat(text.AsSpan(0, 1), real.ToString(), text.AsSpan(2));
    }

    public void Save(Dictionary<string, char> overrides)
    {
        _cfg.SetCVar(ChatPhrasesCVars.RadioKeyOverrides, Serialize(overrides));
        _cfg.SaveToFile();
    }

    private void Rebuild()
    {
        _rewrite = new Dictionary<char, char>();
        foreach (var channel in Channels())
        {
            if (!_overrides.TryGetValue(channel.ID, out var key))
                continue;

            _rewrite[key] = channel.KeyCode;
        }
    }

    private static Dictionary<string, char> Parse(string value)
    {
        var result = new Dictionary<string, char>();
        foreach (var pair in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = pair.IndexOf('=');
            if (split <= 0 || split != pair.Length - 2)
                continue;

            var key = char.ToLowerInvariant(pair[^1]);
            if (IsReservedKey(key))
                continue;

            result[pair[..split]] = key;
        }

        return result;
    }

    private static string Serialize(Dictionary<string, char> overrides)
    {
        var sb = new StringBuilder();
        foreach (var (id, key) in overrides.OrderBy(p => p.Key))
        {
            if (sb.Length > 0)
                sb.Append(';');
            sb.Append(id).Append('=').Append(key);
        }

        return sb.ToString();
    }
}
