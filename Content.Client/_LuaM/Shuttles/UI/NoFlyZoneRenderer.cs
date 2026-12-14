/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

internal sealed class NoFlyZoneRenderer
{
    // Match the Arcturus and Helios map overlays.
    private static readonly Color Tsf = Color.FromHex("#047ABD");
    private static readonly Color Nordfall = Color.FromHex("#DE9E59");
    private static readonly Color TsfEdge = Color.FromHex("#66D5FF");
    private readonly RadarPrimitiveBatch _batch = new(DrawPrimitiveTopology.TriangleList);

    public Color Draw(DrawingHandleScreen handle, Vector2 center, float radius, NoFlyFaction faction, bool preview = false)
    {
        var tsf = faction == NoFlyFaction.Tsf;
        var tint = tsf ? Tsf : Nordfall;
        var edge = tsf ? TsfEdge : Nordfall;
        if (radius < 1f || !float.IsFinite(radius))
            return edge;

        // Keep the outside edge at the actual FTL limit. All trim is in screen pixels.
        var marks = Math.Clamp((int) (radius / 90f), 1, 16) * 8;
        var steps = marks * 12;
        var depth = MathF.Min(10f, radius * 0.12f);
        var width = MathF.Min(2f, depth / 2);

        // Both factions use the HeliosFortress opacity, with stronger directional marks.
        var accents = preview ? null : _batch.Get(edge.WithAlpha(0.65f));
        var rim = _batch.Get(edge.WithAlpha(preview ? 0.45f : 0.15f));
        var band = _batch.Get(tint.WithAlpha(0.06f));
        var fill = _batch.Get(tint.WithAlpha(0.015f));
        var a = Vector2.UnitX;

        for (var i = 0; i < steps; i++)
        {
            var angle = (i + 1) * MathF.Tau / steps;
            var b = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var outerA = center + a * radius;
            var outerB = center + b * radius;
            fill.Add(center);
            fill.Add(outerA);
            fill.Add(outerB);

            if (!preview || i % 4 < 2)
                Quad(rim, outerA, outerB, outerB - b * width, outerA - a * width);

            if (i % 12 is >= 2 and < 10)
                Quad(band, outerA, outerB, outerB - b * depth, outerA - a * depth);

            if (accents != null && i % 12 == 0 && radius >= 24f)
            {
                var tangent = new Vector2(-a.Y, a.X);
                var start = outerA - a * width;
                var tip = start - a * depth;
                if (tsf)
                {
                    Quad(accents, start - tangent * 3, start - tangent, tip - tangent, tip - tangent * 3);
                    Quad(accents, start + tangent, start + tangent * 3, tip + tangent * 3, tip + tangent);
                }
                else
                {
                    var wing = tangent * depth * 0.8f;
                    var inset = a * width * 1.5f;
                    Quad(accents, start - wing, tip, tip + inset, start - wing + inset);
                    Quad(accents, tip, start + wing, start + wing + inset, tip + inset);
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
