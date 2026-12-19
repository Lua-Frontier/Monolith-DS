/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using System;
using System.Net;
using System.Text.Json;
using Content.Server._LuaM.Captcha;
using Content.Shared._LuaM.Captcha;
using NUnit.Framework;
using Robust.Shared.Network;

namespace Content.Tests._LuaM;

[TestFixture]
public sealed class LoginCaptchaTest
{
    private static readonly IPAddress Ip = IPAddress.Loopback;

    [Test]
    public void OneHandshakePerSolution()
    {
        long now = 0;
        var gate = new LoginCaptcha(() => now);
        var name = "Player";
        gate.SetEnabled(true);
        var denial = gate.Check(Ip, ref name, out _);
        var challenge = gate.GetChallenge(Ip, name);
        var json = JsonSerializer.Serialize(denial.AdditionalProperties);
        Assert.That(json.Length, Is.LessThan(650));
        Assert.That(challenge.Image.Length, Is.EqualTo(472));
        var response = name + CaptchaProtocol.Separator + challenge.Token + challenge.Answer;
        var copy = response;
        Assert.That(gate.Check(IPAddress.IPv6Loopback, ref copy, out _), Is.Not.Null);
        copy = response;
        Assert.That(gate.Check(Ip, ref copy, out _), Is.Null);
        Assert.That(copy, Is.EqualTo(name));
        Assert.That(gate.Check(Ip, ref response, out _), Is.Not.Null);
    }

    [Test]
    public void ReconnectWindowStartsAtAdmissionAndDoesNotSlide()
    {
        long now = 0;
        var gate = new LoginCaptcha(() => now);
        gate.SetEnabled(true);
        var name = "Player";
        var user = new NetUserData(new NetUserId(Guid.NewGuid()), "Account");
        gate.Check(Ip, ref name, out _);
        var challenge = gate.GetChallenge(Ip, name);
        name += CaptchaProtocol.Separator + challenge.Token + challenge.Answer;
        Assert.That(gate.Check(Ip, ref name, out var solved), Is.Null);
        Assert.That(solved(user, LoginType.LoggedIn), Is.Null);
        Assert.That(gate.Check(Ip, ref name, out _), Is.Not.Null);

        now = 5000;
        gate.Connected(Ip, user, LoginType.LoggedIn);
        Assert.That(gate.Check(IPAddress.IPv6Loopback, ref name, out _), Is.Not.Null);
        Assert.That(gate.Check(Ip, ref name, out var verify), Is.Null);
        var other = new NetUserData(new NetUserId(Guid.NewGuid()), user.UserName);
        Assert.That(verify(other, LoginType.LoggedIn), Is.Not.Null);
        Assert.That(verify(user, LoginType.Guest), Is.Not.Null);

        now += 1_799_999;
        var returning = new NetUserData(user.UserId, user.UserName);
        Assert.That(gate.Check(Ip, ref name, out verify), Is.Null);
        Assert.That(verify(returning, LoginType.LoggedIn), Is.Null);
        gate.Connected(Ip, returning, LoginType.LoggedIn);

        now++;
        Assert.That(verify(returning, LoginType.LoggedIn), Is.Not.Null);
        Assert.That(gate.Check(Ip, ref name, out _), Is.Not.Null);
    }

    [Test]
    public void RefreshLimitsAndTimeout()
    {
        long now = 0;
        var gate = new LoginCaptcha(() => now);
        gate.SetEnabled(true);
        var name = "Guest";
        gate.Check(Ip, ref name, out _);
        var challenge = gate.GetChallenge(Ip, name);
        for (var i = 0; i < 6; i++)
        {
            name += CaptchaProtocol.Separator + challenge.Token + CaptchaProtocol.Refresh;
            gate.Check(Ip, ref name, out _);
        }

        Assert.That(challenge.Refreshes, Is.Zero);
        Assert.That(challenge.Attempts, Is.EqualTo(3));
        for (var i = 0; i < 2; i++)
        {
            name += CaptchaProtocol.Separator + challenge.Token + "wrong";
            gate.Check(Ip, ref name, out _);
            gate.Check(Ip, ref name, out _);
        }

        Assert.That(challenge.Attempts, Is.EqualTo(1));
        name += CaptchaProtocol.Separator + challenge.Token + challenge.Answer;
        now = 180_000;
        Assert.That(gate.Check(Ip, ref name, out _), Is.Not.Null);
        Assert.That(gate.GetChallenge(Ip, name).Attempts, Is.EqualTo(3));
        gate.SetEnabled(false);
        Assert.That(gate.Check(Ip, ref name, out _), Is.Null);
    }
}