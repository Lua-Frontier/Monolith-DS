/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared.Atmos;
using Content.Shared._LuaM.Nebula;

namespace Content.Server._LuaM.Nebula;

public readonly record struct NebulaGas(Gas Main, Gas Trace, int Percent)
{
    // Weather travels between fields. The seed fixes the roll, weather enriches the mix.
    public static NebulaGas Sample(int seed, bool weather)
    {
        var roll = (uint) seed % 100;
        return roll switch
        {
            < 25 => new(Gas.Nitrogen, Gas.Oxygen, 22),
            < 45 => new(Gas.CarbonDioxide, Gas.Nitrogen, 30),
            < 65 => new(Gas.Nitrogen, Gas.Plasma, 35),
            < 80 when !weather => new(Gas.Oxygen, Gas.NitrousOxide, 30),
            < 90 when !weather => new(Gas.Nitrogen, Gas.Plasma, 50),
            < 98 when !weather => new(Gas.Plasma, Gas.Tritium, 5),
            < 88 => new(Gas.Plasma, Gas.Tritium, 10),
            _ => new(Gas.Nitrogen, Gas.Frezon, weather ? 8 : 3),
        };
    }

    public static float Rate(float density, float speed, bool weather)
    {
        const float edge = NebulaForm.ZoneThreshold;
        var depth = Math.Clamp((density - edge) / (1f - edge), 0f, 1f);
        return (2f + 8f * depth) * (weather ? 2f : 1f) / (1f + speed / 5f);
    }

    public static float Transfer(float available, GasMixture air, float limit, float rate)
    {
        if (air.Volume <= 0 || air.Pressure >= limit)
            return 0;

        var room = limit * air.Volume / (Atmospherics.R * MathF.Max(Atmospherics.T20C, air.Temperature));
        return MathF.Max(0, MathF.Min(MathF.Min(rate, available), room - air.TotalMoles));
    }

    public void AddTo(GasMixture mix, float amount)
    {
        var trace = amount * Percent / 100f;
        mix.AdjustMoles(Main, amount - trace);
        mix.AdjustMoles(Trace, trace);
    }
}
