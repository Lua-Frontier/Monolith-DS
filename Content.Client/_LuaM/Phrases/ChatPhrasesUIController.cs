using System.Linq;
using Content.Client._LuaM.Chat;
using Content.Client.Chat.Managers;
using Content.Shared._LuaM.Chat;
using Content.Shared.CCVar;
using Content.Shared.Chat;
using Content.Shared.Radio;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface.Controllers;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._LuaM.Phrases;

public sealed partial class ChatPhrasesUIController : UIController
{
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IResourceCache _cache = default!;
    [Dependency] private IResourceManager _res = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IGameTiming _timing = default!;

    private static readonly ResPath IconDir = new("/Textures/_LuaM/Interface/Phrases");
    private static readonly ResPath MenuIconDir = new("/Textures/_LuaM/Interface/PhrasesMenu");
    public const string DefaultIcon = "chat";
    public const string SettingsIcon = "settings_button";
    public const string CategoryIcon = "phrases_category";

    private static readonly TimeSpan KeyCooldown = TimeSpan.FromSeconds(1);

    private readonly Dictionary<PhraseKey, ChatPhrase> _byKey = new();
    private readonly Dictionary<PhraseKey, TimeSpan> _lastSent = new();
    private List<ChatPhrase> _phrases = new();
    private List<string>? _icons;
    private ChatPhrasesWindow? _window;

    public IReadOnlyList<ChatPhrase> Phrases => _phrases;
    public event Action? PhrasesChanged;

    public override void Initialize()
    {
        base.Initialize();
        _cfg.OnValueChanged(ChatPhrasesCVars.Phrases, OnCVarChanged, true);
        _input.FirstChanceOnKeyEvent += OnKeyEvent;
    }

    private void OnCVarChanged(string value)
    {
        _phrases = ChatPhraseCodec.Deserialize(value);

        _byKey.Clear();
        foreach (var phrase in _phrases)
        {
            if (!phrase.Key.IsNone)
                _byKey.TryAdd(phrase.Key, phrase);
        }

        PhrasesChanged?.Invoke();
    }

    private void OnKeyEvent(KeyEventArgs args, KeyEventType type)
    {
        if (_byKey.Count == 0 || type != KeyEventType.Down || args.Handled || UIManager.KeyboardFocused != null)
            return;

        var key = PhraseKey.FromEvent(args);
        if (!_byKey.TryGetValue(key, out var phrase))
        {
            if (!key.Shift
                || !_byKey.TryGetValue(key with { Shift = false }, out phrase)
                || key.Conflicts(_input).Any(b => PhraseKey.Uses(b, Keyboard.Key.Shift)))
                return;
        }

        DeferSend(args, phrase);
    }

    private void DeferSend(KeyEventArgs args, ChatPhrase phrase)
    {
        UIManager.DeferAction(() =>
        {
            if (args.Handled || _player.LocalEntity == null)
                return;

            var now = _timing.RealTime;
            if (_lastSent.TryGetValue(phrase.Key, out var last) && now - last < KeyCooldown)
                return;

            _lastSent[phrase.Key] = now;
            Send(phrase);
        });
    }

    public void Save(IEnumerable<ChatPhrase> phrases)
    {
        _cfg.SetCVar(ChatPhrasesCVars.Phrases, ChatPhraseCodec.Serialize(phrases.Take(ChatPhrase.MaxCount)));
        _cfg.SaveToFile();
    }

    public int MaxTextLength => _cfg.GetCVar(CCVars.ChatMaxMessageLength);

    public void OpenWindow()
    {
        if (_window is { Disposed: false })
        {
            _window.MoveToFront();
            return;
        }

        _window = UIManager.CreateWindow<ChatPhrasesWindow>();
        _window.OnClose += () => _window = null;
        _window.OpenCentered();
    }

    public void Send(ChatPhrase phrase)
    {
        var text = phrase.Text.Replace("\r", string.Empty).Replace('\n', ' ').Trim();
        if (text.Length == 0)
            return;

        if (text.Length > MaxTextLength)
            text = text[..MaxTextLength];

        switch (phrase.Target)
        {
            case ChatPhraseTarget.Emote:
                _chat.SendMessage(text, ChatSelectChannel.Emotes);
                break;
            case ChatPhraseTarget.Radio:
                var keys = UIManager.GetUIController<RadioKeysUIController>();
                _chat.SendMessage(HasRadioPrefix(text, keys) ? keys.RewriteInput(text) : RadioPrefix(phrase.Channel) + text,
                    ChatSelectChannel.Radio);
                break;
            default:
                _chat.SendMessage($"{SharedChatSystem.LocalPrefix}{text}", ChatSelectChannel.Local);
                break;
        }
    }

    private string RadioPrefix(string channel)
    {
        if (channel != ChatPhrase.CommonChannel
            && _proto.TryIndex<RadioChannelPrototype>(channel, out var proto)
            && proto.KeyCode != '\0')
            return $"{SharedChatSystem.RadioChannelPrefix}{proto.KeyCode} ";

        return SharedChatSystem.RadioCommonPrefix.ToString();
    }

    private static bool HasRadioPrefix(string text, RadioKeysUIController keys)
    {
        if (text[0] == SharedChatSystem.RadioCommonPrefix)
            return true;

        if (text.Length < 2 || text[0] != SharedChatSystem.RadioChannelPrefix && text[0] != SharedChatSystem.RadioChannelAltPrefix)
            return false;

        var key = char.ToLowerInvariant(text[1]);
        return key is SharedChatSystem.DefaultChannelKey or SharedChatSystem.DefaultChannelAltKey
               || keys.Channels().Any(c => char.ToLowerInvariant(c.KeyCode) == key || keys.GetKey(c) == key);
    }

    public IReadOnlyList<string> Icons()
    {
        return _icons ??= _res.ContentFindFiles(IconDir)
            .Where(p => p.Extension == "png" && p.Directory == IconDir)
            .Select(p => p.FilenameWithoutExtension)
            .Distinct()
            .OrderBy(n => n)
            .ToList();
    }

    public string ResolveIcon(string icon)
    {
        return Icons().Contains(icon) ? icon : DefaultIcon;
    }

    public Texture GetIcon(string icon)
    {
        return _cache.GetResource<TextureResource>(IconDir / $"{ResolveIcon(icon)}.png").Texture;
    }

    public Texture GetUiIcon(string icon)
    {
        return _cache.GetResource<TextureResource>(MenuIconDir / $"{icon}.png").Texture;
    }
}
