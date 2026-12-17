using Robust.Shared.Timing;

namespace Content.Shared._LuaM.Performance;

// LuaM-start
/// <summary>Staggers periodic work without changing the interval between subsequent updates.</summary>
public static class TickSpread
{
    // At 30 Hz these groups first run on ticks 3, 8 and 12. Power nets also run on tick 23.
    public const float ExposureDelay = 0.09f;
    public const float PowerDelay = 0.26f;
    public const float GridDelay = 0.39f;
    // LuaM-end

    public static int Period(IGameTiming timing, float seconds)
    {
        return Math.Max(1, (int) MathF.Round(seconds * timing.TickRate));
    }

    public static bool Due(EntityUid uid, GameTick tick, int period)
    {
        return period <= 1 || (uint) uid.Id % (uint) period == tick.Value % (uint) period;
    }

    // LuaM-start
    /// <summary>
    /// A fixed share of the interval for this entity, from zero up to but not including the whole. Taken off the first
    /// update, it keeps creatures that spawned on one tick (a round start) from updating on one tick ever after.
    /// </summary>
    public static TimeSpan Offset(EntityUid uid, TimeSpan interval)
    {
        // Fibonacci hashing: ids of mobs spawned in a row differ by however many parts and items each one has.
        var hash = unchecked((uint) uid.Id * 2654435769u);
        // Truncate rather than rounding up to the whole interval for a hash close to uint.MaxValue.
        return TimeSpan.FromTicks((long) (interval.Ticks * (hash / (uint.MaxValue + 1.0))));
    }
    // LuaM-end
}
