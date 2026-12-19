/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using static Content.Shared._LuaM.Captcha.CaptchaProtocol;

namespace Content.Server._LuaM.Captcha;

internal static class CaptchaImage
{
    // Five bits per row, top to bottom.
    private static readonly int[][] Digits =
    [
        [14,17,17,17,17,17,14], [4,12,4,4,4,4,14], [14,17,1,2,4,8,31],
        [30,1,1,14,1,1,30], [2,6,10,18,31,2,2], [31,16,16,30,1,1,30],
        [14,16,16,30,17,17,14], [31,1,2,4,8,8,8], [14,17,17,14,17,17,14],
        [14,17,17,15,1,1,14],
    ];

    public static string Draw(string code)
    {
        var random = Random.Shared;
        var pixels = new byte[Bytes];
        void Set(int x, int y)
        {
            var bit = y * Width + x;
            pixels[bit / 8] |= (byte)(1 << (bit % 8));
        }

        const int glyphHeight = 21;
        const int top = (Height - glyphHeight) / 2;
        for (var i = 0; i < code.Length; i++)
        {
            var glyph = Digits[code[i] - '0'];
            var tilt = random.Next(-1, 2);
            for (var y = 0; y < glyphHeight; y++)
            {
                var offset = (int)Math.Round((y - 10) * tilt / 10.0);
                for (var x = 0; x < 10; x++)
                {
                    if ((glyph[y / 3] & (16 >> (x / 2))) != 0)
                        Set(4 + 14 * i + x + offset, top + y);
                }
            }
        }

        var start = random.Next(3, 10);
        var end = random.Next(22, 29);
        if (random.Next(2) == 0)
            (start, end) = (end, start);

        var phase = random.NextDouble() * Math.Tau;
        for (var x = 0; x < Width; x++)
            Set(x, start + (int)((end - start) * x / (double) Width + 2 * Math.Sin(x / 12.0 + phase)));

        for (var i = 0; i < 48; i++)
            Set(random.Next(Width), random.Next(Height));

        return Convert.ToBase64String(pixels).Replace('+', '-').Replace('/', '_');
    }
}