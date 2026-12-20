/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using System.Text;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

internal sealed class NoFlyZoneRenderer
{
    // Match the Arcturus and Helios map overlays.
    private static readonly Color Tsf = Color.FromHex("#047ABD");
    private static readonly Color Nordfall = Color.FromHex("#DE9E59");
    private static readonly Color TsfEdge = Color.FromHex("#66D5FF");
    private static readonly Color NordfallEdge = Color.FromHex("#FFBF71");
    private static readonly Color MedicalEdge = Color.FromHex("#A4F5FF");
    private static readonly Color MmcEdge = Color.FromHex("#FFD267");
    private static readonly Color CamelotGold = Color.FromHex("#CCAA55");
    private readonly RadarPrimitiveBatch _batch = new(DrawPrimitiveTopology.TriangleList);

    public Color Draw(DrawingHandleScreen handle, Vector2 center, float radius, NoFlyFaction faction,
        Font font, Vector2 viewport, bool preview = false, Color? custom = null, string? caption = null) // LuaM
    {
        var style = faction == NoFlyFaction.Tsf ? StationRingStyle.Tsf : StationRingStyle.Nordfall;
        var edge = Draw(handle, center, radius, style, null, preview, custom); // LuaM
        if (radius >= 80f && float.IsFinite(radius))
            DrawPerimeterText(handle, center, radius, font, viewport, edge, caption ?? Loc.GetString("no-fly-perimeter")); // LuaM
        return edge;
    }

    private static readonly Color SafeZonePreview = Color.FromHex("#89FFBD");

    public void DrawSafeZonePreview(DrawingHandleScreen handle, Vector2 center, float radius)
    {
        if (!float.IsFinite(radius) || radius <= 0)
            return;

        var steps = Math.Clamp((int) (radius / 3), 24, 256);
        for (var i = 0; i < steps; i++)
        {
            var angle = MathF.Tau * i / steps;
            var end = angle + MathF.Tau * 0.6f / steps;
            handle.DrawLine(center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius,
                center + new Vector2(MathF.Cos(end), MathF.Sin(end)) * radius, SafeZonePreview);
        }

        handle.DrawLine(center - Vector2.UnitX * 9, center + Vector2.UnitX * 9, SafeZonePreview);
        handle.DrawLine(center - Vector2.UnitY * 9, center + Vector2.UnitY * 9, SafeZonePreview);
    }

    public void DrawIndicator(DrawingHandleScreen handle, Vector2 center, float radius,
        Color fill, Color outline, bool asteroidField)
    {
        if (!asteroidField || radius < 10f)
        {
            handle.DrawCircle(center, radius, fill);
            handle.DrawCircle(center, radius, outline, filled: false);
            return;
        }

        // Keep the field clear of false radar contacts. Confine the fragments to the rim.
        var groups = Math.Clamp((int) (radius / 22f), 4, 48);
        var steps = groups * 16;
        var rim = _batch.Get(outline.WithAlpha(outline.A * 2.4f));
        var band = _batch.Get(outline.WithAlpha(outline.A * 0.65f));
        var fragments = _batch.Get(outline.WithAlpha(outline.A * 3.8f));
        var surface = _batch.Get(fill);
        var depth = MathF.Min(7f, radius * 0.12f);
        var a = Vector2.UnitX;
        for (var i = 0; i < steps; i++)
        {
            var angle = (i + 1) * MathF.Tau / steps;
            var b = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var outerA = center + a * radius;
            var outerB = center + b * radius;
            surface.Add(center);
            surface.Add(outerA);
            surface.Add(outerB);
            Quad(rim, outerA, outerB, outerB - b * 1.3f, outerA - a * 1.3f);

            if (radius >= 24f && i % 16 is >= 2 and < 14)
                Quad(band, outerA - a * 1.3f, outerB - b * 1.3f, outerB - b * depth, outerA - a * depth);

            if (radius >= 48f && i % 16 == 0)
            {
                var group = i / 16;
                var scale = MathF.Min(1f, radius / 72f);
                var tangent = new Vector2(-a.Y, a.X);
                var p = outerA - a * (2f + 6f * scale);
                var size = 0.8f + group * 3 % 5 * 0.08f;
                DrawRock(fragments, group, p, tangent, a, scale * size);

                var side = group % 2 == 0 ? 1f : -1f;
                var offset = tangent * (9f * side) - a * (group % 3 - 1) * 2f;
                DrawRock(fragments, group + 2, p + offset * scale, a, tangent, scale * (0.4f + group % 3 * 0.08f));
                if (group % 3 == 0)
                    DrawRock(fragments, group + 1, p - tangent * (9f * side * scale), tangent, a, scale * 0.32f);
            }

            a = b;
        }

        _batch.Draw(handle);
    }

    // Convex silhouettes in screen pixels. Keep the pattern stable between frames.
    private static readonly Vector2[][] RockShapes =
    [
        [new(-5, -1), new(-3, -4), new(1, -5), new(5, -2), new(4, 2), new(0, 4), new(-4, 3)],
        [new(-6, 0), new(-2, -3), new(3, -3), new(5, 1), new(1, 4), new(-4, 2)],
        [new(-4, -3), new(1, -5), new(4, -1), new(3, 4), new(-2, 5), new(-5, 1)],
        [new(-5, -2), new(0, -4), new(5, -1), new(3, 3), new(-3, 4)],
    ];

    private static void DrawRock(List<Vector2> vertices, int index, Vector2 center, Vector2 x, Vector2 y, float scale)
    {
        var shape = RockShapes[index % RockShapes.Length];
        Vector2 Point(Vector2 v) => center + (x * v.X + y * v.Y) * scale;

        var first = Point(shape[0]);
        var previous = Point(shape[1]);
        for (var i = 2; i < shape.Length; i++)
        {
            var next = Point(shape[i]);
            vertices.Add(first);
            vertices.Add(previous);
            vertices.Add(next);
            previous = next;
        }
    }

    public void DrawStation(DrawingHandleScreen handle, Vector2 center, float radius, StationRingStyle style,
        MapRadiusIndicatorComponent station, Font font, Vector2 viewport)
    {
        var edge = Draw(handle, center, radius, style, station);
        // LuaM-start
        if (radius < 80f || !float.IsFinite(radius))
            return;

        var key = style switch
        {
            StationRingStyle.Colossus => "safe-zone-perimeter",
            StationRingStyle.Tsf => "station-perimeter-tsf",
            StationRingStyle.Nordfall => "station-perimeter-vanguard",
            StationRingStyle.Medical => "station-perimeter-medical",
            StationRingStyle.Mmc => "station-perimeter-mmc",
            StationRingStyle.Camelot => "station-perimeter-camelot",
            _ => null,
        };

        if (key != null)
            DrawPerimeterText(handle, center, radius, font, viewport, edge, Loc.GetString(key));
        // LuaM-end
    }

    private static void DrawPerimeterText(DrawingHandleScreen handle, Vector2 center, float radius,
        Font font, Vector2 viewport, Color color, string text) // LuaM
    {
        // Leave the outer rail and the inward-facing chevrons clear.
        const float scale = 0.9f;
        const float tracking = 1f;
        var path = radius - 30f;
        var length = handle.GetDimensions(font, text, scale).X + (text.Length - 1) * tracking;
        if (length <= 0 || length > path * 2.5f)
            return;

        // Center each arc within its half-circle. Reverse the lower arcs so they read upright.
        var copies = Math.Clamp((int) (MathF.PI * path / (length + 100f)), 1, 24);
        var original = handle.GetTransform();
        try
        {
            for (var side = -1; side <= 1; side += 2)
            for (var i = 0; i < copies; i++)
            {
                var mid = side * MathF.PI * (i + 0.5f) / copies;
                var anchor = center + new Vector2(MathF.Cos(mid), MathF.Sin(mid)) * path;
                var margin = length / 2 + 16f;
                if (anchor.X < -margin || anchor.Y < -margin ||
                    anchor.X > viewport.X + margin || anchor.Y > viewport.Y + margin)
                    continue;

                var offset = -length / 2;
                foreach (var rune in text.EnumerateRunes())
                {
                    if (font.GetCharMetrics(rune, scale) is not { } metrics)
                        continue;

                    var half = metrics.Advance / 2f;
                    var angle = mid - side * (offset + half) / path;
                    offset += metrics.Advance + tracking;
                    if (rune.Value == ' ')
                        continue;

                    var position = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * path;
                    var rotation = Matrix3x2.CreateRotation(angle - side * MathF.PI / 2);
                    rotation.Translation = position;
                    handle.SetTransform(rotation * original);
                    var baseline = new Vector2(-half, 5f);
                    font.DrawCharOutline(handle, rune, baseline, scale, TextOutline.Default);
                    font.DrawChar(handle, rune, baseline, scale, color);
                }
            }
        }
        finally
        {
            handle.SetTransform(original);
        }
    }

    private Color Draw(DrawingHandleScreen handle, Vector2 center, float radius, StationRingStyle style,
        MapRadiusIndicatorComponent? station, bool preview = false, Color? custom = null) // LuaM
    {
        var tsf = style == StationRingStyle.Tsf;
        var restricted = station == null;
        var tint = custom ?? station?.Color ?? (tsf ? Tsf : Nordfall); // LuaM
        var edge = style switch
        {
            StationRingStyle.Medical => MedicalEdge,
            StationRingStyle.Mmc => MmcEdge,
            StationRingStyle.Camelot => CamelotGold,
            StationRingStyle.Colossus => station?.OutlineColor ?? tint,
            _ => custom ?? (tsf ? TsfEdge : NordfallEdge), // LuaM
        };
        var outline = station?.OutlineColor ?? edge;
        if (radius < 1f || !float.IsFinite(radius))
            return edge;

        // Keep the outside edge at the actual FTL limit. All trim is in screen pixels.
        var marks = Math.Clamp((int) (radius / (restricted ? 90f : 140f)), 1, 16) * 8;
        var steps = marks * 12;
        var safeZone = style == StationRingStyle.Colossus;
        var decorated = safeZone || style is StationRingStyle.Medical or StationRingStyle.Mmc or StationRingStyle.Camelot;
        var depth = MathF.Min(restricted ? 13f : decorated ? 10f : 7f, radius * 0.14f);
        var width = MathF.Min(restricted ? 2.5f : 1.5f, depth / 3);

        var accents = preview ? null : _batch.Get(edge.WithAlpha(restricted ? 0.98f : decorated ? 0.92f : 0.72f));
        var rim = _batch.Get(outline.WithAlpha(station?.OutlineAlpha ?? (preview ? 0.6f : 0.88f)));
        var band = _batch.Get(tint.WithAlpha(safeZone ? 0.95f : restricted ? 0.24f : decorated ? 0.2f : 0.11f));
        var opacity = station?.FillAlpha ?? 0.045f;
        var fill = opacity > 0 ? _batch.Get(tint.WithAlpha(opacity)) : null;
        var a = Vector2.UnitX;

        for (var i = 0; i < steps; i++)
        {
            var angle = (i + 1) * MathF.Tau / steps;
            var b = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var outerA = center + a * radius;
            var outerB = center + b * radius;
            fill?.Add(center);
            fill?.Add(outerA);
            fill?.Add(outerB);

            if (!preview || i % 4 < 2)
                Quad(rim, outerA, outerB, outerB - b * width, outerA - a * width);

            var sector = i % 12;
            if (radius >= 24f && sector is >= 2 and < 10)
            {
                var innerA = outerA - a * depth;
                var innerB = outerB - b * depth;
                if (safeZone)
                    Quad(band, innerA, innerB, innerB + b * width, innerA + a * width);
                else
                    Quad(band, outerA - a * width, outerB - b * width, innerB, innerA);

                // Broken inner rail for restricted areas, short paired dashes for TSF stations.
                if (accents != null && (restricted || tsf && sector is 3 or 8))
                    Quad(accents, innerA, innerB, innerB + b * width * 0.55f, innerA + a * width * 0.55f);
            }

            if (accents != null && i % 12 == 0 && radius >= 24f)
            {
                var tangent = new Vector2(-a.Y, a.X);
                var start = outerA - a * width;
                var tip = outerA - a * depth;
                if (decorated)
                {
                    DrawStationMark(accents, style, outerA, a, tangent, depth, i / 12);
                }
                else if (tsf)
                {
                    Quad(accents, start - tangent * 3, start - tangent, tip - tangent, tip - tangent * 3);
                    Quad(accents, start + tangent, start + tangent * 3, tip + tangent * 3, tip + tangent);
                }
                else
                {
                    var wing = tangent * depth * 0.8f;
                    var inset = a * width;
                    Quad(accents, start - wing, tip, tip + inset, start - wing + inset);
                    Quad(accents, tip, start + wing, start + wing + inset, tip + inset);
                    if (restricted)
                    {
                        var offset = a * depth * 0.45f;
                        Quad(accents, start - wing - offset, tip - offset, tip + inset - offset, start - wing + inset - offset);
                        Quad(accents, tip - offset, start + wing - offset, start + wing + inset - offset, tip + inset - offset);
                    }
                }
            }

            a = b;
        }

        _batch.Draw(handle);
        if (preview)
        {
            handle.DrawCircle(center, 5f, edge, filled: false);
            handle.DrawLine(center - Vector2.UnitX * 10, center + Vector2.UnitX * 10, edge);
            handle.DrawLine(center - Vector2.UnitY * 10, center + Vector2.UnitY * 10, edge);
        }

        return edge;
    }

    private static void DrawStationMark(List<Vector2> vertices, StationRingStyle style, Vector2 outer,
        Vector2 normal, Vector2 tangent, float depth, int index)
    {
        // Scale the symbols down on the sector overview, keeping them inside the perimeter.
        var origin = outer - normal * depth * 0.65f;
        var x = tangent * (depth / 10f);
        var y = normal * (depth / 10f);

        void Stroke(Vector2 from, Vector2 to, Vector2 halfWidth)
        {
            Quad(vertices, origin + from - halfWidth, origin + to - halfWidth,
                origin + to + halfWidth, origin + from + halfWidth);
        }

        switch (style)
        {
            case StationRingStyle.Medical when index % 2 == 0:
                Stroke(-5 * x, 5 * x, 1.5f * y);
                Stroke(-5 * y, 5 * y, 1.5f * x);
                break;
            case StationRingStyle.Medical:
                Stroke(-8 * x, -3 * x, y);
                Stroke(-3 * x, -x + 5 * y, x);
                Stroke(-x + 5 * y, x - 4 * y, x);
                Stroke(x - 4 * y, 3 * x, x);
                Stroke(3 * x, 8 * x, y);
                break;
            case StationRingStyle.Mmc:
                for (var i = -1; i <= 1; i++)
                {
                    var offset = i * 5 * x;
                    Stroke(offset - 2 * x - 4 * y, offset + 2 * x + 4 * y, 1.5f * x);
                }
                break;
            case StationRingStyle.Colossus:
                // Open shield with a central stripe, pointing toward the station.
                Stroke(-5 * x + 4 * y, 5 * x + 4 * y, y);
                for (var side = -1; side <= 1; side += 2)
                {
                    var flank = side * 4 * x;
                    Stroke(flank + 4 * y, flank - 2 * y, x);
                    Stroke(flank - 2 * y, -6 * y, x);
                }
                Stroke(2 * y, -2 * y, x);
                break;
            case StationRingStyle.Camelot:
                Quad(vertices, origin + 5 * y, origin + 4 * x, origin - 5 * y, origin - 4 * x);
                Stroke(-9 * x, -5 * x, y);
                Stroke(5 * x, 9 * x, y);
                break;
        }
    }

    private static void Quad(List<Vector2> vertices, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        vertices.Add(a);
        vertices.Add(b);
        vertices.Add(c);
        vertices.Add(a);
        vertices.Add(c);
        vertices.Add(d);
    }
}
