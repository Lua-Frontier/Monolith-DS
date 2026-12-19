/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using System.Collections.Generic;
using System.Linq;
using Content.Server._LuaM.Nebula;
using Content.Shared.Atmos;
using NUnit.Framework;

namespace Content.Tests._LuaM;

[TestFixture]
public sealed class NebulaMiningTest
{
    [Test]
    public void CompositionAndYield()
    {
        var safeRare = 0;
        var riskyRare = 0;
        var mixtures = new HashSet<NebulaGas>();
        for (var seed = 0; seed < 100; seed++)
        {
            var safe = NebulaGas.Sample(seed, false);
            var risky = NebulaGas.Sample(seed, true);
            mixtures.Add(safe);
            mixtures.Add(risky);
            if (safe.Trace is Gas.Tritium or Gas.Frezon)
                safeRare++;
            if (risky.Trace is Gas.Tritium or Gas.Frezon)
                riskyRare++;
        }

        Assert.That(mixtures.Select(gas => (gas.Main, gas.Trace)).Distinct().Count(), Is.EqualTo(6));
        Assert.That(riskyRare, Is.GreaterThan(safeRare));
        foreach (var gas in mixtures)
        {
            var mix = new GasMixture();
            gas.AddTo(mix, 10);
            gas.AddTo(mix, 5);
            Assert.That(mix.TotalMoles, Is.EqualTo(15).Within(0.001));
            Assert.That(mix.GetMoles(gas.Trace), Is.EqualTo(0.15 * gas.Percent).Within(0.001));
        }
    }

    [TestCase(0.3f, 0, false, 2)]
    [TestCase(1, 0, false, 10)]
    [TestCase(1, 0, true, 20)]
    [TestCase(1, 5, true, 10)]
    public void Flow(float density, float speed, bool weather, float expected)
    {
        Assert.That(NebulaGas.Rate(density, speed, weather), Is.EqualTo(expected).Within(0.001));
    }

    [Test]
    public void SharedPipeRespectsAvailableGasAndPressure()
    {
        var air = new GasMixture(30f) { Temperature = Atmospherics.T20C };
        var first = NebulaGas.Transfer(60, air, 4500, 40);
        Assert.That(first, Is.EqualTo(40));
        air.AdjustMoles(Gas.Nitrogen, first);
        Assert.That(NebulaGas.Transfer(2, air, 4500, 40), Is.EqualTo(2));
        air.AdjustMoles(Gas.Nitrogen, NebulaGas.Transfer(60 - first, air, 4500, 40));
        Assert.That(air.Pressure, Is.EqualTo(4500).Within(0.01));
        Assert.That(NebulaGas.Transfer(20, air, 4500, 40), Is.LessThan(0.001));
    }
}
