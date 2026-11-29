using System.Linq;

namespace Content.Shared._LuaM.Botany;

/// <summary>
/// Value comparison for botany window states: an equal state is not sent again and does not rebuild the window.
/// </summary>
public static class BotanyUiEquality
{
    public static bool SameItems<T>(IReadOnlyList<T> a, IReadOnlyList<T> b)
    {
        return a.Count == b.Count && a.SequenceEqual(b);
    }

    public static bool SameItems<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> a, IReadOnlyDictionary<TKey, TValue> b)
    {
        if (a.Count != b.Count)
            return false;

        var comparer = EqualityComparer<TValue>.Default;
        foreach (var (key, value) in a)
        {
            if (!b.TryGetValue(key, out var other) || !comparer.Equals(value, other))
                return false;
        }

        return true;
    }
}
