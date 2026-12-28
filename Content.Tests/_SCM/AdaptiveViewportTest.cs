using Content.Client.Viewport;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests._SCM;

[TestFixture]
public sealed class AdaptiveViewportTest
{
    [TestCase(1852, 1056, 1792, 960, 1971, 1056)]
    [TestCase(1852, 1056, 1920, 960, 2112, 1056)]
    [TestCase(1920, 1080, 1920, 960, 2160, 1080)]
    [TestCase(3440, 1440, 2880, 1440, 3273, 1636)]
    [TestCase(1920, 960, 1920, 960, 1920, 960)]
    [TestCase(1800, 900, 1920, 960, 1920, 960)]
    [TestCase(0, 0, 1920, 960, 1920, 960)]
    public void FillPreservesAspectAndLimitsCrop(int width, int height, int x, int y, int expectedX, int expectedY)
    {
        var window = new Vector2i(width, height);
        var size = new Vector2i(x, y);
        var box = UIBox2i.FromDimensions((window - size) / 2, size);
        var result = ScalingViewport.FillWindow(window, box);
        Assert.That(result.Size, Is.EqualTo(new Vector2i(expectedX, expectedY)));
        Assert.That(result.TopLeft, Is.EqualTo((window - result.Size) / 2));
        Assert.That(result.Width / (float) x, Is.EqualTo(result.Height / (float) y).Within(0.001f));
    }

    [TestCase(0.8f, 1)]
    [TestCase(1.99f, 2)]
    [TestCase(2f, 2)]
    [TestCase(1852f / 896f, 2)]
    [TestCase(2.25f, 2)]
    [TestCase(2.26f, 3)]
    [TestCase(3.01f, 3)]
    public void StretchAvoidsUnnecessaryRenderTier(float ratio, int expected)
    {
        Assert.That(ScalingViewport.StretchScale(ratio), Is.EqualTo(expected));
    }
}
