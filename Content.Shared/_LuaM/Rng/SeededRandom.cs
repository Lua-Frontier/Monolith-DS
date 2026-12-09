using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Utility;

namespace Content.Shared._LuaM.Rng;

/// <summary>
/// Helpers for a seeded <see cref="System.Random"/> that keep the same sequence as the engine's obsolete extensions.
/// </summary>
public static class SeededRandom
{
    public static float NextFloat(System.Random random)
    {
        return random.Next() * 4.6566128752458E-10f;
    }

    public static float NextFloat(System.Random random, float minValue, float maxValue)
    {
        return NextFloat(random) * (maxValue - minValue) + minValue;
    }

    public static bool Prob(System.Random random, double chance)
    {
        return random.NextDouble() < chance;
    }

    public static Angle NextAngle(System.Random random)
    {
        return NextFloat(random) * MathF.Tau;
    }

    public static Angle NextAngle(System.Random random, Angle minAngle, Angle maxAngle)
    {
        DebugTools.Assert(minAngle < maxAngle);
        return minAngle + (maxAngle - minAngle) * random.NextDouble();
    }

    public static Vector2 NextPolarVector2(System.Random random, float minMagnitude, float maxMagnitude)
    {
        return NextAngle(random).RotateVec(new Vector2(NextFloat(random, minMagnitude, maxMagnitude), 0));
    }

    public static double NextGaussian(System.Random random, double mean = 0, double deviation = 1)
    {
        var a = random.NextDouble();
        var b = random.NextDouble();
        var stdNormal = Math.Sqrt(-2.0 * Math.Log(a)) * Math.Sin(2.0 * Math.PI * b);
        return mean + deviation * stdNormal;
    }

    public static void Shuffle<T>(System.Random random, IList<T> list)
    {
        var n = list.Count;
        while (n > 1)
        {
            n -= 1;
            var k = random.Next(n + 1);
            (list[k], list[n]) = (list[n], list[k]);
        }
    }

    public static T Pick<T>(System.Random random, ICollection<T> collection)
    {
        var index = random.Next(collection.Count);
        var i = 0;
        foreach (var t in collection)
        {
            if (i++ == index)
                return t;
        }

        throw new InvalidOperationException();
    }

    public static T PickAndTake<T>(System.Random random, ICollection<T> collection)
    {
        var picked = Pick(random, collection);
        collection.Remove(picked);
        return picked;
    }

    public static Tile GetVariantTile(ITileDefinition tileDef, System.Random random)
    {
        return new Tile(tileDef.TileId, variant: (byte) random.Next(0, tileDef.Variants));
    }
}
