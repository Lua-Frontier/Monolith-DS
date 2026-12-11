using System.Numerics;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;

namespace Content.Client.Shuttles.UI;

// LuaM
public enum MapGlyphKind : byte
{
    Self,
    Station,
    Ship,
    Unknown,
    Beacon,
    Debris,
    Exclusion,
}

public static class MapGlyphs
{
    private const float DebrisSize = 24f;

    public static MapGlyphKind Classify(IEntityManager entMan, EntityUid grid, EntityUid? self, bool hideLabel)
    {
        if (grid == self)
            return MapGlyphKind.Self;

        if (hideLabel)
            return MapGlyphKind.Unknown;

        entMan.TryGetComponent<IFFComponent>(grid, out var iff);
        if (entMan.HasComponent<ShuttleDeedComponent>(grid) || iff != null && (iff.Flags & IFFFlags.IsPlayerShuttle) != 0x0)
            return MapGlyphKind.Ship;

        if (entMan.HasComponent<StationMemberComponent>(grid) || entMan.HasComponent<Content.Shared._LuaM.Shuttles.SectorLandmarkComponent>(grid))
            return MapGlyphKind.Station;

        if (iff == null)
            return MapGlyphKind.Debris;

        if (entMan.TryGetComponent<MapGridComponent>(grid, out var mapGrid))
        {
            var size = mapGrid.LocalAABB.Size;
            if (MathF.Max(size.X, size.Y) < DebrisSize)
                return MapGlyphKind.Debris;
        }

        return MapGlyphKind.Ship;
    }

    public static void Append(List<Vector2> fill, List<Vector2> line, MapGlyphKind kind, Vector2 center, float radius, Vector2 forward)
    {
        switch (kind)
        {
            case MapGlyphKind.Self:
            {
                if (forward.LengthSquared() < 0.0001f)
                    forward = new Vector2(0f, -1f);

                forward = Vector2.Normalize(forward);
                var side = new Vector2(-forward.Y, forward.X);
                var size = radius * 1.2f;
                var tip = center + forward * size;
                var notch = center - forward * size * 0.35f;
                var left = center - forward * size * 0.75f + side * size * 0.62f;
                var right = center - forward * size * 0.75f - side * size * 0.62f;
                fill.Add(tip); fill.Add(left); fill.Add(notch);
                fill.Add(tip); fill.Add(notch); fill.Add(right);
                break;
            }
            case MapGlyphKind.Station:
                AddPolygon(fill, null, center, radius, 6, MathF.PI / 6f);
                break;
            case MapGlyphKind.Ship:
                AddPolygon(fill, null, center + new Vector2(0f, radius * 0.12f), radius, 3, -MathF.PI / 2f);
                break;
            case MapGlyphKind.Unknown:
                AddPolygon(null, line, center, radius, 6, MathF.PI / 6f);
                break;
            case MapGlyphKind.Beacon:
            case MapGlyphKind.Exclusion:
                AddPolygon(null, line, center, radius * 0.85f, 4, -MathF.PI / 2f);
                break;
            case MapGlyphKind.Debris:
                AddPolygon(fill, null, center, MathF.Max(1.5f, radius * 0.32f), 4, MathF.PI / 4f);
                break;
        }
    }

    private static void AddPolygon(List<Vector2>? fill, List<Vector2>? line, Vector2 center, float radius, int sides, float start)
    {
        var prev = center + new Vector2(MathF.Cos(start), MathF.Sin(start)) * radius;
        for (var i = 1; i <= sides; i++)
        {
            var angle = start + MathF.Tau * i / sides;
            var next = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            if (fill != null)
            {
                fill.Add(center);
                fill.Add(prev);
                fill.Add(next);
            }

            if (line != null)
            {
                line.Add(prev);
                line.Add(next);
            }

            prev = next;
        }
    }
}
