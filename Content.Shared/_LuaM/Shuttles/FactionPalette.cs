using System.Numerics;

namespace Content.Shared._LuaM.Shuttles;

// LuaM: палитра консолей; любой цвет IFF сводится к ближайшему тону кита
public static class FactionPalette
{
    public static readonly Color Self = Color.FromHex("#7FD1C7");
    public static readonly Color Civilian = Color.FromHex("#E3B341");
    public static readonly Color Light = Color.FromHex("#C9CFD1");
    public static readonly Color Unknown = Color.FromHex("#9AA4A8");
    public static readonly Color Red = Color.FromHex("#E5533D");
    public static readonly Color Orange = Color.FromHex("#E8833D");
    public static readonly Color Brown = Color.FromHex("#C9843A");
    public static readonly Color Green = Color.FromHex("#6FBF73");
    public static readonly Color Teal = Color.FromHex("#5FB3A8");
    public static readonly Color Blue = Color.FromHex("#5FA8D3");
    public static readonly Color Violet = Color.FromHex("#B07FE0");
    public static readonly Color Pink = Color.FromHex("#D46A9F");

    public static Color Tone(Color color)
    {
        var hsv = Color.ToHsv(color);
        var hue = hsv.X * 360f;
        var sat = hsv.Y;
        var val = hsv.Z;

        if (sat < 0.18f)
            return val > 0.8f ? Light : Unknown;

        return hue switch
        {
            < 15f or >= 345f => Red,
            < 40f => val < 0.7f ? Brown : Orange,
            < 75f => Civilian,
            < 165f => Green,
            < 185f => Teal,
            < 250f => Blue,
            < 320f => Violet,
            _ => Pink,
        };
    }
}
