using System.Collections.Generic;
using System.Numerics;
using Content.Client._SCM.Decals;
using Content.Shared.Decals;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using static Content.Shared.Decals.DecalGridComponent;

namespace Content.Tests._SCM;

[TestFixture]
public sealed class DecalPickerTest
{
    private static readonly EntityUid Grid = new(1);
    private static readonly Vector2 Center = new(0.5f);

    [Test]
    public void CyclesInDrawOrderInBothDirections()
    {
        var picker = new DecalPicker(id => id != "missing");
        var chunk = new DecalChunk();
        var chunks = new Dictionary<Vector2i, DecalChunk> { [default] = chunk };
        var first = new Decal { ZIndex = 5 };
        var second = new Decal { ZIndex = 5 };
        var last = new Decal { ZIndex = -1 };
        chunk.Decals.Add(10, second);
        chunk.Decals.Add(8, new Decal { Id = "missing", ZIndex = 6 });
        chunk.Decals.Add(20, first);
        chunk.Decals.Add(30, last);

        Assert.That(picker.Pick(Grid, chunks, Center), Is.SameAs(first));
        Assert.That(picker.Pick(Grid, chunks, Center, -1), Is.SameAs(last));
        Assert.That(picker.Pick(Grid, chunks, Center, 1), Is.SameAs(first));
        Assert.That(picker.Pick(Grid, chunks, Center, 1), Is.SameAs(second));
        Assert.That(picker.Pick(Grid, chunks, Center), Is.SameAs(second));

        chunk.Decals.Remove(10);
        Assert.That(picker.Pick(Grid, chunks, Center), Is.SameAs(first));
        chunk.Decals.Clear();
        Assert.That(picker.Pick(Grid, chunks, Center), Is.Null);
    }

    [Test]
    public void SelectionDoesNotLeakAcrossGridsOrSessions()
    {
        var picker = new DecalPicker(_ => true);
        var lower = new Decal();
        var upper = new Decal();
        var chunk = new DecalChunk { Decals = { [0] = lower, [1] = upper } };
        var chunks = new Dictionary<Vector2i, DecalChunk> { [default] = chunk };

        Assert.That(picker.Pick(Grid, chunks, Center, 1), Is.SameAs(lower));
        Assert.That(picker.Pick(new EntityUid(2), chunks, Center), Is.SameAs(upper));
        Assert.That(picker.Pick(Grid, chunks, Center, 1), Is.SameAs(lower));
        Assert.That(picker.Pick(Grid, chunks, Center + Vector2.One), Is.Null);
        Assert.That(picker.Pick(Grid, chunks, Center), Is.SameAs(upper));
        Assert.That(picker.Pick(Grid, chunks, Center, 1), Is.SameAs(lower));
        picker.Reset();
        Assert.That(picker.Pick(Grid, chunks, Center), Is.SameAs(upper));
    }

    [TestCase(-32)]
    [TestCase(0)]
    [TestCase(32)]
    public void SelectsAcrossChunkCornersWithoutLeavingThePickRadius(int corner)
    {
        var picker = new DecalPicker(_ => true);
        var cursor = new Vector2(corner);
        var sample = new Decal { Coordinates = cursor - Center };
        var chunk = new DecalChunk { Decals = { [0] = sample } };
        var chunks = new Dictionary<Vector2i, DecalChunk>
        {
            [SharedDecalSystem.GetChunkIndices(sample.Coordinates)] = chunk,
        };

        Assert.That(picker.Pick(Grid, chunks, cursor), Is.SameAs(sample));
        Assert.That(picker.Pick(Grid, chunks, cursor + new Vector2(0.5f, 0)), Is.SameAs(sample));
        Assert.That(picker.Pick(Grid, chunks, cursor + new Vector2(0.4f, 0.4f)), Is.Null);
    }
}
