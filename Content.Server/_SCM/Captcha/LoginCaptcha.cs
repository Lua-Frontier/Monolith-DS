/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Content.Shared._SCM.Captcha;
using Robust.Shared.Configuration;
using Robust.Shared.Network;

namespace Content.Server._SCM.Captcha;

[CVarDefs]
public sealed class CaptchaCVars
{

#if DEBUG
    private const bool EnabledByDefault = false;
#else
    private const bool EnabledByDefault = true;
#endif

    public static readonly CVarDef<bool> Enabled =
        CVarDef.Create("scm.captcha_enabled", EnabledByDefault, CVar.SERVERONLY);
}

internal sealed class LoginCaptcha
{
    internal sealed class Challenge(long expires)
    {
        public readonly long Expires = expires;
        public int Attempts = 3;
        public int Refreshes = 5;
        public string Token = "";
        public string Answer = "";
        public string Image = "";

        public void Generate()
        {
            Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            Answer = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
            Image = CaptchaImage.Draw(Answer);
        }
    }

    private readonly Dictionary<(IPAddress Address, string Name), Challenge> _pending = new();
    private readonly Dictionary<IPAddress, int> _counts = new();
    private sealed record Pass(NetUserId Id, LoginType Type, string UserName, long Expires)
    {
        public bool Matches(NetUserData user, LoginType type, long now)
            => now < Expires && Type == type &&
               (type.HasStaticUserId() ? user.UserId == Id : user.UserName == UserName);
    }

    private const long ReconnectMs = 30 * 60 * 1000;
    private readonly Dictionary<(IPAddress Address, string Name), Pass> _passes = new();
    private readonly ConditionalWeakTable<NetUserData, string> _solved = new();
    private readonly Func<long> _clock;

    public LoginCaptcha() : this(() => Environment.TickCount64) { }

    internal LoginCaptcha(Func<long> clock)
    {
        _clock = clock;
    }

    // The channel retains the same NetUserData instance through authentication and session creation.
    // Failed connections leave no strong reference here. Reconnects never refresh the deadline.
    public void Connected(IPAddress address, NetUserData user, LoginType type)
    {
        if (!_solved.TryGetValue(user, out var requestedName))
            return;

        _solved.Remove(user);
        _passes[(address, requestedName)] = new Pass(user.UserId, type, user.UserName, _clock() + ReconnectMs);
    }

    private long _nextCleanup;
    private bool _enabled;

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        _passes.Clear();
        _solved.Clear();
        _pending.Clear();
        _counts.Clear();
    }

    private void Remove((IPAddress Address, string Name) key)
    {
        _pending.Remove(key);
        if (--_counts[key.Address] == 0)
            _counts.Remove(key.Address);
    }

    public NetDenyReason? Check(IPAddress address, ref string name, out Func<NetUserData, LoginType, NetDenyReason?>? verify) // SCM
    {
        verify = null;
        var now = _clock();
        var separator = name.IndexOf(CaptchaProtocol.Separator, StringComparison.Ordinal);
        var response = "";
        if (separator >= 0)
        {
            response = name[(separator + CaptchaProtocol.Separator.Length)..];
            name = name[..separator];
        }

        if (!_enabled)
            return null;

        if (name.Length > 128 || response.Length > 32)
            return new NetDenyReason("Invalid login.");

        if (now >= _nextCleanup)
        {
            _nextCleanup = now + 1000;
            foreach (var expired in _passes.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray())
                _passes.Remove(expired);
            foreach (var old in _pending.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray())
                Remove(old);
        }

        var requestedName = name;
        if (response.Length == 0 && _passes.TryGetValue((address, name), out var pass) && pass.Expires > now)
        {
            // The requested name is untrusted until the engine resolves the account.
            verify = (user, type) => pass.Matches(user, type, _clock())
                ? null
                : CheckAnswer(address, requestedName, "", _clock());
            return null;
        }

        var denial = CheckAnswer(address, name, response, now);
        if (denial == null)
        {
            verify = (user, _) =>
            {
                if (_enabled)
                    _solved.Add(user, requestedName);
                return null;
            };
        }

        return denial;
    }

    private NetDenyReason? CheckAnswer(IPAddress address, string name, string response, long now)
    {
        var key = (address, name);
        if (_pending.TryGetValue(key, out var previous) && previous.Expires <= now)
            Remove(key);

        if (!_pending.TryGetValue(key, out var challenge))
        {
            var count = _counts.GetValueOrDefault(address);
            if (count >= 32 || _pending.Count >= 4096)
                return new NetDenyReason(Loc.GetString("scm-captcha-busy"));

            challenge = new Challenge(now + 180_000);
            challenge.Generate();
            _pending.Add(key, challenge);
            _counts[address] = count + 1;
        }
        else if (challenge.Attempts > 0 && response.StartsWith(challenge.Token, StringComparison.Ordinal))
        {
            var code = response[challenge.Token.Length..];
            if (code == challenge.Answer)
            {
                Remove(key);
                return null;
            }

            if (code == CaptchaProtocol.Refresh)
            {
                if (challenge.Refreshes > 0)
                {
                    challenge.Refreshes--;
                    challenge.Generate();
                }
            }
            else if (--challenge.Attempts > 0)
                challenge.Generate();
        }

        if (challenge.Attempts == 0)
            return new NetDenyReason(Loc.GetString("scm-captcha-limit"));

        return new NetDenyReason("CAPTCHA", new()
        {
            ["captcha"] = challenge.Image,
            ["token"] = challenge.Token,
            ["tries"] = challenge.Attempts,
            ["changes"] = challenge.Refreshes,
            ["seconds"] = (int)((challenge.Expires - now + 999) / 1000),
        });
    }

    internal Challenge GetChallenge(IPAddress address, string name) => _pending[(address, name)];
}
