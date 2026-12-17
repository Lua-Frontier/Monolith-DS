/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
namespace Content.Server._LuaM.Chat;

public sealed class SpeechSpamFilter
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    private string? _lastMessage;
    private TimeSpan? _previous;
    private TimeSpan _last;
    private TimeSpan _nextCough;

    public static bool ContainsBlockedText(string message)
        => message.Contains("http", StringComparison.OrdinalIgnoreCase)
           || message.Contains("discord", StringComparison.OrdinalIgnoreCase);

    public enum Result
    {
        Allow,
        Cough,
        Suppress,
    }

    public Result CheckRepeat(string message, TimeSpan now)
    {
        // Only accepted messages advance the rolling window.
        if (!string.Equals(_lastMessage, message, StringComparison.OrdinalIgnoreCase))
        {
            _lastMessage = message;
            _previous = null;
        }
        else if (_previous is { } previous && now - previous < Window)
        {
            if (now < _nextCough)
                return Result.Suppress;

            _nextCough = now + Window;
            return Result.Cough;
        }
        else
        {
            _previous = _last;
        }

        _last = now;
        return Result.Allow;
    }
}
