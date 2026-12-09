using System.Linq;
using Robust.Client.Input;
using Robust.Shared.Utility;
using Key = Robust.Client.Input.Keyboard.Key;

namespace Content.Client._LuaM.Phrases;

public readonly record struct PhraseKey(Key Key, bool Control = false, bool Shift = false, bool Alt = false)
{
    public bool IsNone => Key == Key.Unknown;

    public static bool IsModifier(Key key)
    {
        return key is Key.Control or Key.Shift or Key.Alt or Key.LSystem or Key.RSystem;
    }

    public static PhraseKey FromEvent(KeyEventArgs args)
    {
        return new PhraseKey(args.Key, args.Control, args.Shift, args.Alt);
    }

    public string Serialize()
    {
        return IsNone ? string.Empty : Join(k => k.ToString());
    }

    public static PhraseKey Parse(string value)
    {
        var result = new PhraseKey();
        foreach (var part in value.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part)
            {
                case nameof(Key.Control):
                    result = result with { Control = true };
                    break;
                case nameof(Key.Shift):
                    result = result with { Shift = true };
                    break;
                case nameof(Key.Alt):
                    result = result with { Alt = true };
                    break;
                default:
                    if (!Enum.TryParse<Key>(part, out var key) || !Enum.IsDefined(key) || key.IsMouseKey() || IsModifier(key))
                        return default;
                    result = result with { Key = key };
                    break;
            }
        }

        return result.IsNone ? default : result;
    }

    public string GetName(IInputManager input)
    {
        return Join(input.GetKeyName);
    }

    private string Join(Func<Key, string> name)
    {
        var parts = new List<string>();
        if (Control)
            parts.Add(name(Key.Control));
        if (Shift)
            parts.Add(name(Key.Shift));
        if (Alt)
            parts.Add(name(Key.Alt));
        parts.Add(name(Key));
        return string.Join("+", parts);
    }

    public IEnumerable<IKeyBinding> Conflicts(IInputManager input)
    {
        foreach (var binding in input.AllBindings)
        {
            if (binding.Function.FunctionName.StartsWith("Text") || binding.Function.FunctionName == "MultilineTextSubmit")
                continue;

            if (Uses(binding, Key) && Pressed(binding.BaseKey) && Pressed(binding.Mod1) && Pressed(binding.Mod2) && Pressed(binding.Mod3))
                yield return binding;
        }
    }

    public static bool Uses(IKeyBinding binding, Key key)
    {
        return binding.BaseKey == key || binding.Mod1 == key || binding.Mod2 == key || binding.Mod3 == key;
    }

    private bool Pressed(Key key)
    {
        return key == Key.Unknown
               || key == Key
               || key == Key.Control && Control
               || key == Key.Shift && Shift
               || key == Key.Alt && Alt;
    }

    public string DescribeConflicts(IInputManager input)
    {
        var own = GetName(input);
        var loc = IoCManager.Resolve<ILocalizationManager>();
        return string.Join(", ", Conflicts(input).Select(b => Describe(b, own, loc)).Distinct());
    }

    private static string Describe(IKeyBinding binding, string own, ILocalizationManager loc)
    {
        var function = binding.BindingType == KeyBindingType.Command ? binding.FunctionCommand : binding.Function.FunctionName;
        if (loc.TryGetString($"ui-options-function-{CaseConversion.PascalToKebab(function)}", out var name))
            function = name;

        var keys = binding.GetKeyString();
        return keys == own ? function : $"{function} ({keys})";
    }
}
