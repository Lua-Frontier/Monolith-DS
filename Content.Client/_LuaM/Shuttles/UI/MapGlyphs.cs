using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Shared._LuaM.Shuttles;
using Content.Shared._Mono.Company;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Client.Shuttles.UI;

// LuaM
public enum MapGlyphKind : byte
{
    Self,
    Station,
    Outpost,
    Ship,
    Unknown,
    Beacon,
    Debris,
    Exclusion,
    Planet,
    Event,
    Nebula,
    Star,
    Asteroids,
}

// -- категории списка и фильтра карты
public enum MapCategory : byte
{
    Station,
    Ship,
    Body,
    Anomaly,
    Unknown,
}

public static class MapGlyphs
{
    public static readonly Color PlanetColor = Color.FromHex("#C9A27A");
    public static readonly Color StarColor = Color.FromHex("#F0D27A");
    public static readonly Color SelectColor = Color.FromHex("#E3B341");

    // -- пастель планет: у каждой своя по имени
    private static readonly Color[] PlanetTones =
    {
        Color.FromHex("#D8B08A"),
        Color.FromHex("#9FB8C8"),
        Color.FromHex("#D07A55"),
        Color.FromHex("#B8C49A"),
        Color.FromHex("#C9A0B4"),
    };

    public static Color PlanetTone(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return PlanetColor;

        var hash = 0;
        foreach (var c in name)
            hash = hash * 31 + c;

        return PlanetTones[(hash & 0x7FFFFFFF) % PlanetTones.Length];
    }

    public static readonly MapCategory[] Categories =
    [
        MapCategory.Station,
        MapCategory.Ship,
        MapCategory.Body,
        MapCategory.Anomaly,
        MapCategory.Unknown,
    ];

    private const float DebrisSize = 24f;

    public static MapCategory Category(MapGlyphKind kind)
    {
        return kind switch
        {
            MapGlyphKind.Station or MapGlyphKind.Outpost => MapCategory.Station,
            MapGlyphKind.Self or MapGlyphKind.Ship => MapCategory.Ship,
            MapGlyphKind.Planet or MapGlyphKind.Beacon or MapGlyphKind.Star or MapGlyphKind.Asteroids or MapGlyphKind.Nebula => MapCategory.Body,
            MapGlyphKind.Event => MapCategory.Anomaly,
            _ => MapCategory.Unknown,
        };
    }

    // -- значок категории для фильтра и легенды
    public static MapGlyphKind CategoryGlyph(MapCategory category)
    {
        return category switch
        {
            MapCategory.Station => MapGlyphKind.Station,
            MapCategory.Ship => MapGlyphKind.Ship,
            MapCategory.Body => MapGlyphKind.Planet,
            MapCategory.Anomaly => MapGlyphKind.Event,
            _ => MapGlyphKind.Unknown,
        };
    }

    public static string CategoryName(MapCategory category)
    {
        return category switch
        {
            MapCategory.Station => "shuttle-map-category-station",
            MapCategory.Ship => "shuttle-map-category-ship",
            MapCategory.Body => "shuttle-map-category-body",
            MapCategory.Anomaly => "shuttle-map-category-anomaly",
            _ => "shuttle-map-category-unknown",
        };
    }

    // -- подписи по умолчанию: станции, небесные тела и аномалии
    public static bool Important(MapGlyphKind kind)
    {
        var category = Category(kind);
        return kind == MapGlyphKind.Self || category is MapCategory.Station or MapCategory.Body or MapCategory.Anomaly;
    }

    // -- значок берёт цвет подписи; свои цвета только у себя и у небесных тел
    public static Color? KindColor(MapGlyphKind kind, string? name = null)
    {
        return kind switch
        {
            MapGlyphKind.Self => HudPalette.Fg,
            MapGlyphKind.Planet or MapGlyphKind.Beacon => PlanetTone(name),
            MapGlyphKind.Star => StarColor,
            MapGlyphKind.Nebula => HudPalette.TextDim,
            _ => null,
        };
    }

    private static string[]? _shipWords;

    private static bool IsShipName(string name)
    {
        _shipWords ??= Loc.GetString("shuttle-map-ship-words").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var word in _shipWords)
        {
            if (name.StartsWith(word, StringComparison.CurrentCultureIgnoreCase))
                return true;
        }

        return false;
    }

    public static MapGlyphKind Classify(IEntityManager entMan, EntityUid grid, EntityUid? self, bool hideLabel)
    {
        if (grid == self)
            return MapGlyphKind.Self;

        if (hideLabel)
            return MapGlyphKind.Unknown;

        entMan.TryGetComponent<IFFComponent>(grid, out var iff);
        if (entMan.HasComponent<ShuttleDeedComponent>(grid) || iff != null && (iff.Flags & IFFFlags.IsPlayerShuttle) != 0x0)
            return MapGlyphKind.Ship;

        // -- круг поля с заданным центром ставит только маяк астероидного скопления; у станций круг вокруг себя
        if (entMan.TryGetComponent<MapRadiusIndicatorComponent>(grid, out var indicator) && indicator.Center != null)
            return MapGlyphKind.Asteroids;

        var still = entMan.TryGetComponent<PhysicsComponent>(grid, out var body) && body.BodyType == BodyType.Static;

        // -- пилотировать нельзя и ивенту, и автобусу; ивент стоит на якоре, автобус летает
        if (entMan.HasComponent<PreventPilotComponent>(grid))
            return still ? MapGlyphKind.Event : MapGlyphKind.Ship;

        // -- неподвижный грид с IFF: станция или аванпост; корабль-точка интереса узнаётся по слову в имени
        if (still && iff != null)
        {
            if (IsShipName(entMan.GetComponent<MetaDataComponent>(grid).EntityName))
                return MapGlyphKind.Ship;

            return entMan.TryGetComponent<SectorLandmarkComponent>(grid, out var landmark) && landmark.Station
                ? MapGlyphKind.Station
                : MapGlyphKind.Outpost;
        }

        if (iff == null)
            return MapGlyphKind.Debris;

        // -- без компании это бесхозный корпус: в неопознанные, как обломки
        if (!entMan.HasComponent<CompanyComponent>(grid))
            return MapGlyphKind.Debris;

        if (entMan.TryGetComponent<MapGridComponent>(grid, out var mapGrid))
        {
            var size = mapGrid.LocalAABB.Size;
            if (MathF.Max(size.X, size.Y) < DebrisSize)
                return MapGlyphKind.Debris;
        }

        return MapGlyphKind.Ship;
    }

    // -- набор «Контур»: тонкий контур 1,5, внутри пусто; координаты в клетке 14x14, центр 7,7
    private static readonly float[] ShipShape = [7, 2, 11.8f, 12.2f, 7, 9.6f, 2.2f, 12.2f];
    private static readonly float[] StationShape = [2.75f, 2.75f, 11.25f, 2.75f, 11.25f, 11.25f, 2.75f, 11.25f];
    private static readonly float[] PlanetShape = [5.3f, 1.75f, 8.7f, 1.75f, 12.25f, 5.3f, 12.25f, 8.7f, 8.7f, 12.25f, 5.3f, 12.25f, 1.75f, 8.7f, 1.75f, 5.3f];
    private static readonly float[] StarShape = [7, 1, 8.2f, 5.8f, 13, 7, 8.2f, 8.2f, 7, 13, 5.8f, 8.2f, 1, 7, 5.8f, 5.8f];
    private static readonly float[] RockShapeA = [3, 1.5f, 5.5f, 4, 3, 6.5f, 0.5f, 4];
    private static readonly float[] RockShapeB = [10.5f, 4.5f, 13, 7, 10.5f, 9.5f, 8, 7];
    private static readonly float[] RockShapeC = [4.5f, 9, 7, 11.5f, 4.5f, 14, 2, 11.5f];
    private static readonly float[] EventShape = [7, 2, 12.6f, 12.25f, 1.4f, 12.25f];
    private static readonly float[] UnknownShape = [7, 1.5f, 12.5f, 7, 7, 12.5f, 1.5f, 7];

    // -- значки строятся каждый кадр: точки обводки в общих буферах, без выделений памяти
    private const int StrokeMaxPoints = 8;
    private static readonly Vector2[] StrokePoints = new Vector2[StrokeMaxPoints];
    private static readonly Vector2[] StrokeLeft = new Vector2[StrokeMaxPoints];
    private static readonly Vector2[] StrokeRight = new Vector2[StrokeMaxPoints];

    public static void Append(List<Vector2> fill, MapGlyphKind kind, Vector2 center, float radius, Vector2 forward)
    {
        center = new Vector2(MathF.Round(center.X), MathF.Round(center.Y));
        switch (kind)
        {
            case MapGlyphKind.Self:
            case MapGlyphKind.Ship:
            {
                if (forward.LengthSquared() < 0.0001f)
                    forward = new Vector2(0f, -1f);

                // -- свой корабль залит целиком, чужой только контуром
                var turn = MathF.Atan2(forward.X, -forward.Y);
                if (kind == MapGlyphKind.Self)
                    Fan(fill, center, radius, turn, ShipShape);
                Stroke(fill, center, radius, 1.5f, turn, ShipShape);
                break;
            }
            case MapGlyphKind.Station:
            case MapGlyphKind.Outpost:
                Stroke(fill, center, radius, 1.5f, 0f, StationShape);
                break;
            case MapGlyphKind.Planet:
            case MapGlyphKind.Beacon:
                Stroke(fill, center, radius, 1.5f, 0f, PlanetShape);
                break;
            case MapGlyphKind.Star:
                Stroke(fill, center, radius, 1.7f, 0f, StarShape);
                break;
            case MapGlyphKind.Asteroids:
                Stroke(fill, center, radius, 1.2f, 0f, RockShapeA);
                Stroke(fill, center, radius, 1.2f, 0f, RockShapeB);
                Stroke(fill, center, radius, 1.2f, 0f, RockShapeC);
                break;
            case MapGlyphKind.Event:
                Stroke(fill, center, radius, 1.5f, 0f, EventShape);
                break;
            case MapGlyphKind.Nebula:
                AddPolygon(fill, center + new Vector2(-radius * 0.4f, radius * 0.15f), radius * 0.45f, 12, 0f);
                AddPolygon(fill, center + new Vector2(radius * 0.05f, -radius * 0.2f), radius * 0.55f, 12, 0f);
                AddPolygon(fill, center + new Vector2(radius * 0.5f, radius * 0.2f), radius * 0.4f, 12, 0f);
                break;
            default:
                Stroke(fill, center, radius, 1.5f, 0f, UnknownShape);
                break;
        }
    }

    private static Vector2 Cell(Vector2 center, float radius, float x, float y, float sin, float cos)
    {
        var p = new Vector2((x - 7f) / 7f * radius, (y - 7f) / 7f * radius);
        return center + new Vector2(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);
    }

    // -- выпуклый многоугольник веером по точкам клетки
    private static void Fan(List<Vector2> fill, Vector2 center, float radius, float turn, float[] xy)
    {
        var (sin, cos) = MathF.SinCos(turn);
        var first = Cell(center, radius, xy[0], xy[1], sin, cos);
        var prev = Cell(center, radius, xy[2], xy[3], sin, cos);
        for (var i = 4; i + 1 < xy.Length; i += 2)
        {
            var next = Cell(center, radius, xy[i], xy[i + 1], sin, cos);
            fill.Add(first); fill.Add(prev); fill.Add(next);
            prev = next;
        }
    }

    // -- замкнутая линия заданной толщины по точкам клетки, острые стыки (митра)
    private static void Stroke(List<Vector2> fill, Vector2 center, float radius, float width, float turn, float[] xy)
    {
        var count = xy.Length / 2;
        var points = StrokePoints;
        var (sin, cos) = MathF.SinCos(turn);
        for (var i = 0; i < count; i++)
            points[i] = Cell(center, radius, xy[i * 2], xy[i * 2 + 1], sin, cos);

        var half = width * 0.5f * radius / 7f;
        for (var i = 0; i < count; i++)
        {
            var prev = points[(i - 1 + count) % count];
            var next = points[(i + 1) % count];
            var dirIn = Vector2.Normalize(points[i] - prev);
            var dirOut = Vector2.Normalize(next - points[i]);
            var nIn = new Vector2(-dirIn.Y, dirIn.X);
            var nOut = new Vector2(-dirOut.Y, dirOut.X);
            var miter = nIn + nOut;
            miter = miter.LengthSquared() < 0.0001f ? nIn : Vector2.Normalize(miter);
            var length = half / MathF.Max(0.25f, Vector2.Dot(miter, nIn));
            StrokeLeft[i] = points[i] + miter * length;
            StrokeRight[i] = points[i] - miter * length;
        }

        for (var i = 0; i < count; i++)
        {
            var j = (i + 1) % count;
            fill.Add(StrokeLeft[i]); fill.Add(StrokeLeft[j]); fill.Add(StrokeRight[j]);
            fill.Add(StrokeLeft[i]); fill.Add(StrokeRight[j]); fill.Add(StrokeRight[i]);
        }
    }

    private static void AddPolygon(List<Vector2> fill, Vector2 center, float radius, int sides, float start)
    {
        var prev = center + new Vector2(MathF.Cos(start), MathF.Sin(start)) * radius;
        for (var i = 1; i <= sides; i++)
        {
            var angle = start + MathF.Tau * i / sides;
            var next = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
            fill.Add(center);
            fill.Add(prev);
            fill.Add(next);
            prev = next;
        }
    }
}
