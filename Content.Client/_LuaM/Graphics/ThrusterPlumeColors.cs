using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.Utility;
using Robust.Shared.Utility;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._LuaM.Graphics;

// Атлас доступен до выгрузки пикселей из памяти, одинаково для .rsi и .rsic.
internal sealed partial class ThrusterPlumeColors : IPostInjectInit
{
    private static readonly RSI.StateId Exhaust = "thrust_burn_unshaded";

    [Dependency] private IResourceCache _cache = default!;

    private readonly Dictionary<ResPath, Color> _colors = new();

    public void PostInject()
    {
        _cache.OnRsiLoaded += OnRsiLoaded;
    }

    private void OnRsiLoaded(RsiLoadedEventArgs args)
    {
        if (!args.AtlasOffsets.TryGetValue(Exhaust, out var directions) || args.Atlas is not Image<Rgba32> image)
            return;

        var size = args.Resource.RSI.Size;
        var pixels = image.GetPixelSpan();
        float red = 0f, green = 0f, blue = 0f;
        foreach (var frames in directions)
        {
            foreach (var origin in frames)
            {
                for (var y = 0; y < size.Y; y++)
                {
                    var row = pixels.Slice((origin.Y + y) * image.Width + origin.X, size.X);
                    foreach (var pixel in row)
                    {
                        if (pixel.A < 80)
                            continue;

                        var weight = pixel.A / 255f * (pixel.R + pixel.G + pixel.B) / 765f;
                        red += pixel.R * weight;
                        green += pixel.G * weight;
                        blue += pixel.B * weight;
                    }
                }
            }
        }

        var max = MathF.Max(red, MathF.Max(green, blue));
        if (max > 0f)
            _colors[args.Path] = new Color(red / max, green / max, blue / max);
        else
            _colors.Remove(args.Path);
    }

    public Color Get(RSI? rsi, RSI.StateId state, Color tint)
    {
        if (state == Exhaust && rsi != null && _colors.TryGetValue(rsi.Path, out var color))
            return (color * tint).WithAlpha(1f);

        return tint.WithAlpha(1f);
    }
}
