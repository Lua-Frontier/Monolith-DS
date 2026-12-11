/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Collections.Concurrent;
using System.Numerics;

namespace Content.Shared._LuaM.Nebula;

// -- Форма туманности: скелет из конусных капсул (хребет, ветви, усики, отщепенцы) плюс рваный край из шума.
// -- Строится только из сида, радиуса и NebulaShape, поэтому сервер и клиенты получают одну и ту же зону
public sealed class NebulaForm
{
    public const int Curl = 1;
    public const int Serpent = 2;
    public const int Lobed = 3;
    public const int Cumulus = 4;

    public const float ZoneThreshold = 0.3f;

    private const int MaxCached = 1024;
    private const int HullSegments = 48;
    private const int HullSteps = 96;
    private const float NoiseScale = 1f / 1600f;
    private const float FineNoiseScale = 1f / 450f;
    private const float Roughness = 3.2f;
    private const float SoftRoughness = 1.1f;
    private const float Fill = 0.76f;

    private static readonly ConcurrentDictionary<(int Seed, float Radius, NebulaShape Shape), NebulaForm> Cache = new();

    private readonly Blob[] _blobs;
    private readonly Vector2 _noiseShift;
    private readonly float _roughness;
    private Vector2[]? _hull;
    private Vector2? _center;

    public readonly float Radius;
    public readonly Vector2 Anchor;

    private NebulaForm(Blob[] blobs, float radius, Vector2 anchor, Vector2 noiseShift, float roughness)
    {
        _blobs = blobs;
        _roughness = roughness;
        Radius = radius;
        Anchor = anchor;
        _noiseShift = noiseShift;
    }

    public static NebulaForm Get(int seed, float radius, NebulaShape shape)
    {
        var key = (seed, radius, shape);
        if (Cache.TryGetValue(key, out var form))
            return form;

        if (Cache.Count >= MaxCached)
            Cache.Clear();

        form = Create(seed, radius, shape);
        Cache[key] = form;
        return form;
    }

    public float Density(Vector2 p)
    {
        var sum = 0f;
        foreach (ref readonly var blob in _blobs.AsSpan())
        {
            if (p.X < blob.Min.X || p.X > blob.Max.X || p.Y < blob.Min.Y || p.Y > blob.Max.Y)
                continue;

            sum += blob.Kernel(p);
        }

        return sum <= 0f ? 0f : Shape(sum, p);
    }

    public bool InZone(Vector2 p) => Density(p) >= ZoneThreshold;

    public float Presence(Vector2 p) => Math.Clamp((Density(p) - 0.15f) / 0.6f, 0f, 1f);

    public float BodyDistance(Vector2 p)
    {
        var best = float.MaxValue;
        foreach (ref readonly var blob in _blobs.AsSpan())
        {
            var t = Math.Clamp(Vector2.Dot(p - blob.A, blob.Axis) * blob.InvLengthSq, 0f, 1f);
            best = MathF.Min(best, Vector2.Distance(p, blob.A + blob.Axis * t) - blob.MaxRadius);
        }

        return best;
    }

    public static float Gap(NebulaForm a, Vector2 offsetA, NebulaForm b, Vector2 offsetB)
    {
        var best = float.MaxValue;
        var shift = offsetA - offsetB;
        foreach (ref readonly var first in a._blobs.AsSpan())
        {
            var p1 = first.A + shift;
            var p2 = p1 + first.Axis;
            foreach (ref readonly var second in b._blobs.AsSpan())
            {
                var d = SegmentDistance(p1, p2, second.A, second.A + second.Axis) - first.MaxRadius - second.MaxRadius;
                best = MathF.Min(best, d);
            }
        }

        return best;
    }

    // -- Точка для значков: плотное место, ближайшее к центру масс облака
    public Vector2 Center
    {
        get
        {
            if (_center is { } cached)
                return cached;

            const int n = 48;
            var step = Radius * 2f / n;
            var samples = new float[n * n];
            var mass = Vector2.Zero;
            var weight = 0f;
            for (var i = 0; i < samples.Length; i++)
            {
                var p = new Vector2(-Radius + (i % n + 0.5f) * step, -Radius + (i / n + 0.5f) * step);
                var d = Density(p);
                samples[i] = d;
                mass += p * d;
                weight += d;
            }

            if (weight > 0f)
                mass /= weight;

            var center = Anchor;
            foreach (var threshold in new[] { 0.7f, ZoneThreshold })
            {
                var best = float.MaxValue;
                for (var i = 0; i < samples.Length; i++)
                {
                    if (samples[i] < threshold)
                        continue;

                    var p = new Vector2(-Radius + (i % n + 0.5f) * step, -Radius + (i / n + 0.5f) * step);
                    var distance = Vector2.DistanceSquared(p, mass);
                    if (distance >= best)
                        continue;

                    best = distance;
                    center = p;
                }

                if (best < float.MaxValue)
                    break;
            }

            _center = center;
            return center;
        }
    }

    // -- Звёздчатый контур зоны вокруг центра: для облёта кораблями
    public Vector2[] Hull
    {
        get
        {
            if (_hull != null)
                return _hull;

            var hull = new Vector2[HullSegments];
            var step = Radius / HullSteps;
            for (var i = 0; i < HullSegments; i++)
            {
                var angle = i * MathF.Tau / HullSegments;
                var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                var edge = step;
                for (var r = Radius; r > step; r -= step)
                {
                    if (!InZone(dir * r))
                        continue;

                    edge = r + step;
                    break;
                }

                hull[i] = dir * edge;
            }

            _hull = hull;
            return hull;
        }
    }

    // -- Сетка size x size поверх квадрата [-R, R], строка 0 сверху (+Y)
    public void Rasterize(int size, Span<float> output)
    {
        output.Clear();
        var cell = Radius * 2f / size;
        foreach (ref readonly var blob in _blobs.AsSpan())
        {
            var x0 = Math.Max((int) MathF.Floor((blob.Min.X + Radius) / cell - 0.5f), 0);
            var x1 = Math.Min((int) MathF.Ceiling((blob.Max.X + Radius) / cell - 0.5f), size - 1);
            var y0 = Math.Max((int) MathF.Floor((Radius - blob.Max.Y) / cell - 0.5f), 0);
            var y1 = Math.Min((int) MathF.Ceiling((Radius - blob.Min.Y) / cell - 0.5f), size - 1);
            for (var y = y0; y <= y1; y++)
            {
                var py = Radius - (y + 0.5f) * cell;
                var row = y * size;
                for (var x = x0; x <= x1; x++)
                {
                    output[row + x] += blob.Kernel(new Vector2(-Radius + (x + 0.5f) * cell, py));
                }
            }
        }

        for (var y = 0; y < size; y++)
        {
            var py = Radius - (y + 0.5f) * cell;
            var row = y * size;
            for (var x = 0; x < size; x++)
            {
                var sum = output[row + x];
                if (sum > 0f)
                    output[row + x] = Shape(sum, new Vector2(-Radius + (x + 0.5f) * cell, py));
            }
        }
    }

    private float Shape(float sum, Vector2 p)
    {
        var d = 1f - MathF.Exp(-1.25f * sum);
        var n = Fbm(p * NoiseScale + _noiseShift) * 0.6f + Fbm(p * FineNoiseScale - _noiseShift) * 0.4f;
        return Math.Clamp(d + (n - 0.5f) * _roughness * d * (1.3f - d), 0f, 1f);
    }

    public static NebulaForm Create(int seed, float radius, NebulaShape shape)
    {
        var rng = new Rng(seed ^ (shape.Form * 0x3C6EF372));
        var raw = new List<Raw>(64);
        switch (shape.Form)
        {
            case Curl:
                BuildCurl(raw, ref rng);
                break;
            case Lobed:
                BuildLobed(raw, ref rng);
                break;
            case Cumulus:
                BuildCumulus(raw, ref rng);
                break;
            default:
                BuildSerpent(raw, ref rng);
                break;
        }

        var soft = shape.Form == Cumulus;
        if (!soft)
        {
            AddBumps(raw, ref rng);
            AddPuffs(raw, ref rng);
        }

        var bend = soft ? 0f : shape.Bend * 0.5f;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        for (var i = 0; i < raw.Count; i++)
        {
            var r = raw[i];
            r.A = new Vector2(r.A.X, r.A.Y + bend * r.A.X * r.A.X);
            r.B = new Vector2(r.B.X, r.B.Y + bend * r.B.X * r.B.X);
            raw[i] = r;
            min = Vector2.Min(min, Vector2.Min(r.A - new Vector2(r.Ra), r.B - new Vector2(r.Rb)));
            max = Vector2.Max(max, Vector2.Max(r.A + new Vector2(r.Ra), r.B + new Vector2(r.Rb)));
        }

        var center = (min + max) * 0.5f;
        var extent = 0f;
        foreach (var r in raw)
        {
            extent = MathF.Max(extent, MathF.Max((r.A - center).Length() + r.Ra, (r.B - center).Length() + r.Rb));
        }

        var scale = radius * Fill / MathF.Max(extent, 0.01f);
        var (sin, cos) = MathF.SinCos(shape.Facing);
        Vector2 ToWorld(Vector2 p)
        {
            p = (p - center) * scale;
            return new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);
        }

        var blobs = new Blob[raw.Count];
        var anchor = Vector2.Zero;
        var thickest = 0f;
        for (var i = 0; i < raw.Count; i++)
        {
            var r = raw[i];
            var a = ToWorld(r.A);
            var b = ToWorld(r.B);
            blobs[i] = new Blob(a, b, r.Ra * scale, r.Rb * scale, r.Weight);
            if (r.Body && r.Ra + r.Rb > thickest)
            {
                thickest = r.Ra + r.Rb;
                anchor = (a + b) * 0.5f;
            }
        }

        var noiseShift = new Vector2(rng.Range(0f, 512f), rng.Range(0f, 512f));
        return new NebulaForm(blobs, radius, anchor, noiseShift, soft ? SoftRoughness : Roughness);
    }

    // -- Длинная извилистая змея с ветками и усиками
    private static void BuildSerpent(List<Raw> raw, ref Rng rng)
    {
        const int count = 10;
        var spine = new Vector2[count];
        var radii = new float[count];
        var a1 = rng.Range(0.12f, 0.22f);
        var f1 = rng.Range(0.7f, 1.3f) * MathF.PI;
        var p1 = rng.Range(0f, MathF.Tau);
        var a2 = rng.Range(0.03f, 0.07f);
        var f2 = rng.Range(2.2f, 3.2f) * MathF.PI;
        var p2 = rng.Range(0f, MathF.Tau);
        var width = rng.Range(0.15f, 0.21f);
        for (var i = 0; i < count; i++)
        {
            var u = i / (count - 1f);
            var x = -0.82f + 1.64f * u + rng.Range(-0.03f, 0.03f);
            spine[i] = new Vector2(x, a1 * MathF.Sin(f1 * x + p1) + a2 * MathF.Sin(f2 * x + p2));
            radii[i] = width * (0.3f + 0.7f * MathF.Sin(MathF.PI * (0.06f + 0.88f * u))) * rng.Range(0.8f, 1.2f);
        }

        AddChain(raw, spine, radii, 1.1f, true);
        AddEndTendrils(raw, ref rng, spine, radii);

        var branches = rng.Int(2, 4);
        for (var b = 0; b < branches; b++)
        {
            var index = rng.Int(2, count - 3);
            var tangent = Angle(spine[index + 1] - spine[index - 1]);
            var angle = tangent + rng.Sign() * rng.Range(0.6f, 1.3f);
            var tip = Grow(raw, ref rng, spine[index], ref angle, rng.Range(0.28f, 0.55f), radii[index] * rng.Range(0.6f, 0.85f), 0.055f, 4, 0.35f, 1f, true);
            if (rng.Next() < 0.6f)
            {
                var tendril = angle + rng.Range(-0.5f, 0.5f);
                Grow(raw, ref rng, tip, ref tendril, rng.Range(0.12f, 0.22f), 0.045f, 0.025f, 2, 0.5f, 0.6f, false);
            }
        }
    }

    // -- Большая вытянутая: узкий перешеек с одной стороны и веер лопастей с другой
    private static void BuildLobed(List<Raw> raw, ref Rng rng)
    {
        const int count = 8;
        var spine = new Vector2[count];
        var radii = new float[count];
        var amplitude = rng.Range(0.04f, 0.09f);
        var frequency = rng.Range(1.5f, 2.5f) * MathF.PI;
        var phase = rng.Range(0f, MathF.Tau);
        var neck = rng.Range(0.06f, 0.09f);
        var body = rng.Range(0.26f, 0.32f);
        for (var i = 0; i < count; i++)
        {
            var u = i / (count - 1f);
            var x = -0.95f + 1.15f * u;
            spine[i] = new Vector2(x, amplitude * MathF.Sin(frequency * x + phase));
            radii[i] = neck + (body - neck) * MathF.Pow(u * u * (3f - 2f * u), 1.3f) * rng.Range(0.9f, 1.1f);
        }

        AddChain(raw, spine, radii, 1.1f, true);
        var back = Angle(spine[0] - spine[1]);
        Grow(raw, ref rng, spine[0], ref back, rng.Range(0.12f, 0.2f), radii[0] * 0.8f, 0.025f, 2, 0.5f, 0.6f, false);

        var lobes = rng.Int(3, 4);
        var spread = rng.Range(1.4f, 2.2f);
        var forward = Angle(spine[count - 1] - spine[count - 2]);
        for (var k = 0; k < lobes; k++)
        {
            var side = k / (lobes - 1f) - 0.5f;
            var angle = forward + spread * side + rng.Range(-0.15f, 0.15f);
            var length = rng.Range(0.38f, 0.58f) * (1f - MathF.Abs(side) * 0.3f);
            var tip = Grow(raw, ref rng, spine[count - 1], ref angle, length, rng.Range(0.22f, 0.29f), rng.Range(0.11f, 0.16f), 4, 0.3f, 1f, true);
            if (rng.Next() < 0.5f)
            {
                var tendril = angle + rng.Range(-0.6f, 0.6f);
                Grow(raw, ref rng, tip, ref tendril, rng.Range(0.12f, 0.22f), 0.06f, 0.025f, 2, 0.5f, 0.6f, false);
            }
        }

        var sides = rng.Int(1, 2);
        for (var b = 0; b < sides; b++)
        {
            var index = rng.Int(1, count / 2);
            var angle = Angle(spine[index + 1] - spine[index - 1]) + rng.Sign() * rng.Range(0.7f, 1.4f);
            Grow(raw, ref rng, spine[index], ref angle, rng.Range(0.15f, 0.3f), radii[index] * 0.9f, 0.02f, 3, 0.45f, 0.85f, true);
        }
    }

    // -- Кучевое облако: слитые круглые клубы вокруг плотного ядра, без дуг и усиков
    private static void BuildCumulus(List<Raw> raw, ref Rng rng)
    {
        var squash = rng.Range(0.65f, 0.85f);
        var core = rng.Range(0.36f, 0.44f);
        raw.Add(new Raw(Vector2.Zero, Vector2.Zero, core, core, 1.3f, true));

        var lobes = rng.Int(5, 7);
        var start = rng.Range(0f, MathF.Tau);
        for (var k = 0; k < lobes; k++)
        {
            var dir = Direction(start + MathF.Tau * k / lobes + rng.Range(-0.35f, 0.35f));
            var at = new Vector2(dir.X, dir.Y * squash) * rng.Range(0.28f, 0.46f);
            var size = rng.Range(0.24f, 0.36f);
            raw.Add(new Raw(at, at, size, size, 1.1f, true));
        }

        var tufts = rng.Int(3, 5);
        for (var k = 0; k < tufts; k++)
        {
            var dir = Direction(rng.Range(0f, MathF.Tau));
            var at = new Vector2(dir.X, dir.Y * squash) * rng.Range(0.55f, 0.68f);
            var size = rng.Range(0.13f, 0.2f);
            raw.Add(new Raw(at, at, size, size, 0.9f, false));
        }
    }

    // -- Небольшая закрученная дуга
    private static void BuildCurl(List<Raw> raw, ref Rng rng)
    {
        const int count = 9;
        var spine = new Vector2[count];
        var radii = new float[count];
        var arc = rng.Range(0.55f, 0.62f);
        var start = rng.Range(0f, MathF.Tau);
        var span = rng.Range(1.6f, 2.5f) * rng.Sign();
        var width = rng.Range(0.18f, 0.24f);
        for (var i = 0; i < count; i++)
        {
            var u = i / (count - 1f);
            var angle = start + span * u;
            var rho = arc * (1f - 0.3f * u) * rng.Range(0.94f, 1.06f);
            spine[i] = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * rho;
            radii[i] = width * (0.35f + 0.65f * MathF.Sin(MathF.PI * (0.05f + 0.9f * u))) * rng.Range(0.85f, 1.15f);
        }

        AddChain(raw, spine, radii, 1.1f, true);
        AddEndTendrils(raw, ref rng, spine, radii);

        var branches = rng.Int(1, 2);
        for (var b = 0; b < branches; b++)
        {
            var index = rng.Int(2, count - 3);
            var angle = Angle(spine[index]) + rng.Range(-0.5f, 0.5f);
            Grow(raw, ref rng, spine[index], ref angle, rng.Range(0.2f, 0.35f), radii[index] * 0.7f, 0.03f, 3, 0.4f, 1f, true);
        }
    }

    private static void AddEndTendrils(List<Raw> raw, ref Rng rng, ReadOnlySpan<Vector2> spine, ReadOnlySpan<float> radii)
    {
        var last = spine.Length - 1;
        var back = Angle(spine[0] - spine[1]);
        Grow(raw, ref rng, spine[0], ref back, rng.Range(0.18f, 0.3f), radii[0] * 0.7f, 0.03f, 3, 0.5f, 0.65f, false);
        var forward = Angle(spine[last] - spine[last - 1]);
        Grow(raw, ref rng, spine[last], ref forward, rng.Range(0.18f, 0.3f), radii[last] * 0.7f, 0.03f, 3, 0.5f, 0.65f, false);
    }

    // -- Клубы по краям тела, чтобы контур был кучевым, а не гладким
    private static void AddBumps(List<Raw> raw, ref Rng rng)
    {
        var count = raw.Count;
        for (var i = 0; i < count; i++)
        {
            var source = raw[i];
            if (!source.Body || rng.Next() > 0.7f)
                continue;

            var axis = source.B - source.A;
            if (axis.LengthSquared() < 1e-6f)
                continue;

            var normal = Vector2.Normalize(new Vector2(-axis.Y, axis.X)) * rng.Sign();
            var t = rng.Next();
            var radius = source.Ra + (source.Rb - source.Ra) * t;
            var center = Vector2.Lerp(source.A, source.B, t) + normal * radius * rng.Range(0.5f, 0.85f);
            var size = radius * rng.Range(0.35f, 0.6f);
            var tail = center + Vector2.Normalize(axis) * size * rng.Range(-0.8f, 0.8f);
            raw.Add(new Raw(center, tail, size, size * rng.Range(0.6f, 1f), 0.9f, false));
        }
    }

    // -- Отдельные мелкие облачка рядом с телом
    private static void AddPuffs(List<Raw> raw, ref Rng rng)
    {
        var bodyCount = raw.Count;
        var puffs = rng.Int(3, 7);
        for (var i = 0; i < puffs; i++)
        {
            Raw source;
            var tries = 0;
            do
            {
                source = raw[rng.Int(0, bodyCount - 1)];
            } while (!source.Body && ++tries < 8);

            var t = rng.Next();
            var at = Vector2.Lerp(source.A, source.B, t);
            var radius = source.Ra + (source.Rb - source.Ra) * t;
            var dir = Direction(rng.Range(0f, MathF.Tau));
            var size = rng.Range(0.035f, 0.09f);
            var center = at + dir * (radius + rng.Range(0.04f, 0.14f) + size);
            var tail = center + Direction(rng.Range(0f, MathF.Tau)) * size * rng.Range(0f, 1.2f);
            raw.Add(new Raw(center, tail, size, size * rng.Range(0.6f, 1f), 1.4f, false));

            if (rng.Next() < 0.4f)
            {
                var near = center + Direction(rng.Range(0f, MathF.Tau)) * size * 1.6f;
                raw.Add(new Raw(near, near, size * 0.6f, size * 0.6f, 1.3f, false));
            }
        }
    }

    private static Vector2 Grow(
        List<Raw> raw,
        ref Rng rng,
        Vector2 start,
        ref float angle,
        float length,
        float startRadius,
        float endRadius,
        int steps,
        float wiggle,
        float weight,
        bool body)
    {
        var current = start;
        var radius = startRadius;
        for (var i = 1; i <= steps; i++)
        {
            angle += rng.Range(-wiggle, wiggle);
            var next = current + Direction(angle) * (length / steps);
            var nextRadius = startRadius + (endRadius - startRadius) * (i / (float) steps);
            raw.Add(new Raw(current, next, radius, nextRadius, weight, body));
            current = next;
            radius = nextRadius;
        }

        return current;
    }

    private static void AddChain(List<Raw> raw, ReadOnlySpan<Vector2> points, ReadOnlySpan<float> radii, float weight, bool body)
    {
        for (var i = 0; i + 1 < points.Length; i++)
        {
            raw.Add(new Raw(points[i], points[i + 1], radii[i], radii[i + 1], weight, body));
        }
    }

    private static float Angle(Vector2 v) => MathF.Atan2(v.Y, v.X);

    private static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));

    private static float SegmentDistance(Vector2 p1, Vector2 p2, Vector2 q1, Vector2 q2)
    {
        var d1 = p2 - p1;
        var d2 = q2 - q1;
        var r = p1 - q1;
        var a = d1.LengthSquared();
        var e = d2.LengthSquared();
        var f = Vector2.Dot(d2, r);
        float s, t;
        if (a <= 1e-6f && e <= 1e-6f)
            return r.Length();

        if (a <= 1e-6f)
        {
            s = 0f;
            t = Math.Clamp(f / e, 0f, 1f);
        }
        else
        {
            var c = Vector2.Dot(d1, r);
            if (e <= 1e-6f)
            {
                t = 0f;
                s = Math.Clamp(-c / a, 0f, 1f);
            }
            else
            {
                var b = Vector2.Dot(d1, d2);
                var denom = a * e - b * b;
                s = denom > 1e-6f ? Math.Clamp((b * f - c * e) / denom, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0f)
                {
                    t = 0f;
                    s = Math.Clamp(-c / a, 0f, 1f);
                }
                else if (t > 1f)
                {
                    t = 1f;
                    s = Math.Clamp((b - c) / a, 0f, 1f);
                }
            }
        }

        return Vector2.Distance(p1 + d1 * s, q1 + d2 * t);
    }

    private static float Fbm(Vector2 p)
    {
        var sum = 0f;
        var amplitude = 0.5f;
        for (var octave = 0; octave < 4; octave++)
        {
            sum += ValueNoise(p) * amplitude;
            p = p * 2.03f + new Vector2(17.1f, 9.4f);
            amplitude *= 0.5f;
        }

        return sum / 0.9375f;
    }

    private static float ValueNoise(Vector2 p)
    {
        var fx = MathF.Floor(p.X);
        var fy = MathF.Floor(p.Y);
        var ix = (int) fx;
        var iy = (int) fy;
        var tx = p.X - fx;
        var ty = p.Y - fy;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);
        var a = Lattice(ix, iy);
        var b = Lattice(ix + 1, iy);
        var c = Lattice(ix, iy + 1);
        var d = Lattice(ix + 1, iy + 1);
        return a + (b - a) * tx + (c - a) * ty + (a - b - c + d) * tx * ty;
    }

    private static float Lattice(int x, int y)
    {
        unchecked
        {
            var h = (uint) x * 0x9E3779B1u ^ (uint) y * 0x85EBCA77u;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            h ^= h >> 15;
            return (h >> 8) * (1f / 16777216f);
        }
    }

    private record struct Raw(Vector2 A, Vector2 B, float Ra, float Rb, float Weight, bool Body);

    private readonly struct Blob
    {
        public readonly Vector2 A;
        public readonly Vector2 Axis;
        public readonly Vector2 Min;
        public readonly Vector2 Max;
        public readonly float Ra;
        public readonly float Rd;
        public readonly float InvLengthSq;
        public readonly float Weight;
        public readonly float MaxRadius;

        public Blob(Vector2 a, Vector2 b, float ra, float rb, float weight)
        {
            A = a;
            Axis = b - a;
            Ra = ra;
            Rd = rb - ra;
            Weight = weight;
            MaxRadius = MathF.Max(ra, rb);
            var lengthSq = Axis.LengthSquared();
            InvLengthSq = lengthSq > 1e-6f ? 1f / lengthSq : 0f;
            Min = Vector2.Min(a, b) - new Vector2(MaxRadius);
            Max = Vector2.Max(a, b) + new Vector2(MaxRadius);
        }

        public float Kernel(Vector2 p)
        {
            var t = Math.Clamp(Vector2.Dot(p - A, Axis) * InvLengthSq, 0f, 1f);
            var r = Ra + Rd * t;
            var d2 = Vector2.DistanceSquared(p, A + Axis * t);
            var r2 = r * r;
            if (d2 >= r2)
                return 0f;

            var q = 1f - d2 / r2;
            return Weight * q * q;
        }
    }

    private struct Rng
    {
        private uint _state;

        public Rng(int seed)
        {
            _state = unchecked((uint) seed * 0x9E3779B9u ^ 0x85EBCA6Bu);
            if (_state == 0)
                _state = 1;
        }

        public float Next()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (_state >> 8) * (1f / 16777216f);
        }

        public float Range(float min, float max) => min + (max - min) * Next();

        public int Int(int min, int max) => Math.Min(min + (int) (Next() * (max - min + 1)), max);

        public float Sign() => Next() < 0.5f ? -1f : 1f;
    }
}
