/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

namespace Content.Shared._LuaM.Captcha;

public static class CaptchaProtocol
{
    // One bit per pixel so the structured refusal fits in the initial 700-byte MTU.
    public const int Width = 88;
    public const int Height = 32;
    public const int Bytes = Width * Height / 8;
    public const string Separator = "|captcha|";
    public const string Refresh = "new";
    public const int CodeLength = 6;
}