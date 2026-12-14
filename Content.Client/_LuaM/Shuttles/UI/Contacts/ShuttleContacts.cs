using System.Numerics;
using Content.Shared._Mono.Company;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Prototypes;

namespace Content.Client.Shuttles.UI;

// LuaM: what the radar and the sector map share about a contact: its kind, how much its label matters and its company
public static class ShuttleContacts
{
    // -- контакты с такой важностью подписаны всегда и не прячутся за корабли
    public const int ImportantPriority = 70;

    // -- дальше этого контур и порты гаснут, остаётся значок
    public const float DetailRange = 3000f;

    // -- мельче этого контур не рисуется, вместо него точка
    public const float MinOutlinePixels = 2f;

    public static int Priority(MapGlyphKind kind, bool hostile, bool selected)
    {
        if (selected)
            return 100;

        return kind switch
        {
            MapGlyphKind.Self => 90,
            MapGlyphKind.Station => 80,
            MapGlyphKind.Outpost => 78,
            MapGlyphKind.Planet => 76,
            MapGlyphKind.Event => 74,
            MapGlyphKind.Beacon => 75,
            MapGlyphKind.Star => 76,
            MapGlyphKind.Asteroids => 73,
            MapGlyphKind.Exclusion => 72,
            MapGlyphKind.Ship => hostile ? 60 : 50,
            MapGlyphKind.Unknown => hostile ? 55 : 30,
            _ => 0,
        };
    }

    // -- grids nobody flies (event grids, stations, debris) run cold, so detection leaves them a blip at any range;
    //    with their IFF label on they still get their outline within the detail range. Player ships keep their stealth
    public static bool OutlineCold(IEntityManager entMan, EntityUid grid, Vector2 gridPos, Vector2 viewer)
    {
        if (Vector2.DistanceSquared(gridPos, viewer) > DetailRange * DetailRange)
            return false;

        if (entMan.HasComponent<ShuttleDeedComponent>(grid))
            return false;

        return !entMan.TryGetComponent<IFFComponent>(grid, out var iff) || (iff.Flags & IFFFlags.IsPlayerShuttle) == 0x0;
    }

    // -- враждебный по цвету подписи IFF: красный
    public static bool IsHostile(Color color)
    {
        return color.R > 0.6f && color.G < 0.45f && color.B < 0.45f;
    }

    public static bool HasLabel(MapGlyphKind kind, bool selected)
    {
        return selected || kind != MapGlyphKind.Debris;
    }

    public static bool TryGetCompany(IEntityManager entMan, IPrototypeManager protoMan, EntityUid grid, out CompanyPrototype company)
    {
        company = default!;
        return entMan.TryGetComponent(grid, out CompanyComponent? comp)
               && !string.IsNullOrEmpty(comp.CompanyName)
               && comp.CompanyName != CompanyPrototype.NoCompany.Id
               && protoMan.TryIndex(comp.CompanyName, out company!);
    }
}
