using System.Linq;
using Content.Client._LuaM.Phrases;
using Content.Shared._LuaM.Chat;
using Content.Shared.Chat.Prototypes;
using Robust.Client.UserInterface.Controllers;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.EmotePanel;

public sealed partial class EmotePanelUIController : UIController
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    public const int MaxColumns = 3;
    private const char Separator = ',';
    private const string Nothing = "-";

    public static readonly (string Name, string Title)[] Tabs =
    [
        ("StatusTabControl", "user-action-control-tab-status"),
        ("EmotesTabControl", "user-action-control-tab-emote"),
        ("ConfigTabControl", "user-action-control-tab-config"),
    ];

    private HashSet<string>? _items;
    private HashSet<string> _hiddenTabs = new();
    private EmotePanelWindow? _window;

    public bool Enabled { get; private set; } = true;
    public int Columns { get; private set; } = MaxColumns;
    public event Action? Changed;

    public override void Initialize()
    {
        base.Initialize();
        _cfg.OnValueChanged(ChatPhrasesCVars.EmotePanelEnabled, OnEnabledChanged, true);
        _cfg.OnValueChanged(ChatPhrasesCVars.EmotePanelItems, OnItemsChanged, true);
        _cfg.OnValueChanged(ChatPhrasesCVars.EmotePanelColumns, OnColumnsChanged, true);
        _cfg.OnValueChanged(ChatPhrasesCVars.EmotePanelHiddenTabs, OnHiddenTabsChanged, true);
        UIManager.GetUIController<ChatPhrasesUIController>().PhrasesChanged += () => Changed?.Invoke();
    }

    private void OnEnabledChanged(bool value)
    {
        Enabled = value;
        if (!value)
            CloseWindow();
        Changed?.Invoke();
    }

    private void OnItemsChanged(string value)
    {
        _items = value.Length == 0
            ? null
            : value.Split(Separator).Where(i => i != Nothing).ToHashSet();
        Changed?.Invoke();
    }

    private void OnHiddenTabsChanged(string value)
    {
        _hiddenTabs = value.Split(Separator).ToHashSet();
        Changed?.Invoke();
    }

    public bool AllTabsHidden => Tabs.All(t => _hiddenTabs.Contains(t.Name));

    public bool IsTabShown(string? name) => name == null || !_hiddenTabs.Contains(name);

    public void SetTabShown(string name, bool shown)
    {
        var hidden = Tabs.Select(t => t.Name).Where(n => n == name ? !shown : !IsTabShown(n));
        _cfg.SetCVar(ChatPhrasesCVars.EmotePanelHiddenTabs, string.Join(Separator, hidden));
        _cfg.SaveToFile();
    }

    private void OnColumnsChanged(int value)
    {
        Columns = Math.Clamp(value, 1, MaxColumns);
        Changed?.Invoke();
    }

    private static string Key(EmotePrototype emote) => $"e:{emote.ID}";

    private static string Key(ChatPhrase phrase) => $"p:{phrase.Id}";

    public bool IsShown(EmotePrototype emote) => _items == null || _items.Contains(Key(emote));

    public bool IsShown(ChatPhrase phrase) => _items != null && _items.Contains(Key(phrase));

    public void SetShown(EmotePrototype emote, bool shown) => SetShown([Key(emote)], shown);

    public void SetShown(ChatPhrase phrase, bool shown) => SetShown([Key(phrase)], shown);

    public void SetShown(IEnumerable<EmotePrototype> emotes, IEnumerable<ChatPhrase> phrases, bool shown)
    {
        SetShown(emotes.Select(Key).Concat(phrases.Select(Key)), shown);
    }

    private void SetShown(IEnumerable<string> keys, bool shown)
    {
        var items = _items?.ToHashSet()
                    ?? _proto.EnumeratePrototypes<EmotePrototype>()
                        .Where(e => e.Category != EmoteCategory.Invalid && e.ChatTriggers.Count > 0)
                        .Select(Key)
                        .ToHashSet();

        if (shown)
            items.UnionWith(keys);
        else
            items.ExceptWith(keys);

        _cfg.SetCVar(ChatPhrasesCVars.EmotePanelItems,
            items.Count == 0 ? Nothing : string.Join(Separator, items.Order(StringComparer.Ordinal)));
        _cfg.SaveToFile();
    }

    public void SetColumns(int columns)
    {
        _cfg.SetCVar(ChatPhrasesCVars.EmotePanelColumns, columns);
        _cfg.SaveToFile();
    }

    public void Reset()
    {
        _cfg.SetCVar(ChatPhrasesCVars.EmotePanelItems, string.Empty);
        _cfg.SetCVar(ChatPhrasesCVars.EmotePanelHiddenTabs, string.Empty);
        _cfg.SetCVar(ChatPhrasesCVars.EmotePanelColumns, ChatPhrasesCVars.EmotePanelColumns.DefaultValue);
        _cfg.SaveToFile();
    }

    public void CloseWindow() => _window?.Close();

    public void ToggleWindow(List<EmotePrototype> emotes)
    {
        if (_window != null)
        {
            _window.Close();
            return;
        }

        _window = new EmotePanelWindow(emotes);
        _window.OnClose += () => _window = null;
        _window.OpenCentered();
    }
}
