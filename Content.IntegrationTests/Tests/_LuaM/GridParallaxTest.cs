using System.Numerics;
using Content.Client._LuaM.Parallax;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._LuaM;

// LuaM-start
[TestFixture]
public sealed class GridParallaxTest
{
    private static readonly EntityUid Viewer = new(1);
    private static readonly EntityUid Bus = new(2);
    private static readonly MapId Map = new(1);
    private static readonly Matrix3x2 Port = Matrix3x2.CreateTranslation(80, -40);
    private const float Frame = 1f / 60f;

    [Test]
    public void RedockKeepsFirstFrameThenConverges()
    {
        var sky = new GridParallaxTransition();
        var local = new Vector2(3, -2);
        var dock = Matrix3x2.CreateRotation(MathF.PI) * Port;
        var destination = Vector2.Transform(local, dock);
        sky.Update(Viewer, Map, Bus, Matrix3x2.Identity, local, Frame);
        sky.Update(Viewer, Map, Bus, dock, local, Frame);
        Assert.That(Vector2.Distance(destination - sky.Offset, local), Is.LessThan(0.001f));

        var distance = sky.Offset.Length();
        for (var i = 0; i < 20; i++)
        {
            sky.Update(Viewer, Map, Bus, dock, local, Frame);
            Assert.That(sky.Offset.Length(), Is.LessThanOrEqualTo(distance));
            if (i == 5)
                Assert.That(sky.Offset.Length(), Is.InRange(0.1f, distance - 0.1f));
            distance = sky.Offset.Length();
        }

        Assert.That(sky.Offset, Is.EqualTo(Vector2.Zero));
    }

    [Test]
    public void OneFrameExcursionCancelsWithoutDrift()
    {
        var sky = new GridParallaxTransition();
        sky.Update(Viewer, Map, Bus, Matrix3x2.Identity, default, Frame);
        sky.Update(Viewer, Map, Bus, Port, default, Frame);
        Assert.That(sky.Offset, Is.EqualTo(Port.Translation));
        sky.Update(Viewer, Map, Bus, Matrix3x2.Identity, default, Frame);
        Assert.That(sky.Offset, Is.EqualTo(Vector2.Zero));
    }

    [Test]
    public void FastFlightAtLowFrameRateDoesNotAccumulateOffset()
    {
        var sky = new GridParallaxTransition();
        for (var i = 0; i < 10; i++)
        {
            sky.Update(Viewer, Map, Bus, Matrix3x2.CreateTranslation(8f * i, 0), default, 0.1f, 8f);
            Assert.That(sky.Offset, Is.EqualTo(Vector2.Zero));
        }
    }

    [Test]
    public void DrivingChangingGridAndSwitchingMapDoNotPanSky()
    {
        var sky = new GridParallaxTransition();
        sky.Update(Viewer, Map, new EntityUid(3), Port, default, Frame);
        sky.Update(Viewer, Map, Bus, Matrix3x2.Identity, Port.Translation, Frame);
        Assert.That(sky.Offset, Is.EqualTo(Vector2.Zero));
        sky.Update(Viewer, Map, Bus, Matrix3x2.CreateTranslation(0.5f, 0), default, Frame);
        Assert.That(sky.Offset, Is.EqualTo(Vector2.Zero));
        sky.Update(Viewer, Map, Bus, Port, default, Frame);
        Assert.That(sky.Offset, Is.Not.EqualTo(Vector2.Zero));
        sky.Update(Viewer, new MapId(2), Bus, Matrix3x2.Identity, default, Frame);
        Assert.That(sky.Offset, Is.EqualTo(Vector2.Zero));
    }
}
// LuaM-end
