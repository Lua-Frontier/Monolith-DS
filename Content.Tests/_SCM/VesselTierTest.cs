using System;
using Content.Shared._SCM.Shipyard;
using NUnit.Framework;

namespace Content.Tests._SCM;

[TestFixture]
public sealed class VesselTierTest
{
    [TestCase("TSF")]
    [TestCase("PDV")]
    public void FactionProgression(string faction)
    {
        var first = new VesselTier(faction, 1, 6);
        var second = new VesselTier(faction, 2, 3);
        var third = new VesselTier(faction, 3, 2);
        var hour = TimeSpan.FromHours(1);
        var late = TimeSpan.FromMinutes(150);
        Assert.That(first.ActiveLimit(hour - TimeSpan.FromSeconds(1)), Is.EqualTo(3));
        Assert.That(first.ActiveLimit(hour), Is.EqualTo(6));
        Assert.That(second.TimeLocked(hour - TimeSpan.FromSeconds(1)), Is.True);
        Assert.That(second.TimeLocked(hour), Is.False);
        Assert.That(third.TimeLocked(late - TimeSpan.FromSeconds(1)), Is.True);
        Assert.That(third.TimeLocked(late), Is.False);
        Assert.That(third.RequiresWar, Is.False);
        Assert.That(new VesselTier(faction, 4, 1).RequiresWar, Is.True);
    }

    [Test]
    public void OtherPoolsKeepTheirLimits()
    {
        Assert.That(new VesselTier("PDV", 0, 1, "Commander").ActiveLimit(TimeSpan.Zero), Is.EqualTo(1));
        Assert.That(new VesselTier("Mieyo", 1, 6).ActiveLimit(TimeSpan.Zero), Is.EqualTo(6));
        Assert.That(new VesselTier("USSP", 3, 2).TimeLocked(TimeSpan.Zero), Is.False);
        Assert.That(new VesselTier("VG", 4, 1).RequiresWar, Is.False);
    }
}
