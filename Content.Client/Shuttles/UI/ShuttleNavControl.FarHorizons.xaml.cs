using System.Numerics;
using Content.Client._LuaM.StarSystem; // LuaM
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Content.Shared.Shuttles.Components;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes; // LuaM
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    // LuaM-start
    private StarScopeSprite? _starScopeSprite;

    protected override void ExitedTree()
    {
        _starScopeSprite?.Dispose();
        _starScopeSprite = null;
        base.ExitedTree();
    }
    // LuaM-end

    private readonly List<BlipData> _beaconBlips = new();

    private void DrawStarSystem(DrawingHandleScreen handle, Matrix3x2 worldToShuttle, Matrix3x2 shuttleToView, EntityUid? mapUid)
    {
        if (!EntManager.TryGetComponent<StarSystemMapComponent>(mapUid, out var starSystem) ||
            starSystem.StarSystem == null)
            return;

        var worldToView = worldToShuttle * shuttleToView;
        var viewScale = MathF.Sqrt((worldToView.M11 * worldToView.M11) + (worldToView.M12 * worldToView.M12));

        var centre = StarScopeSprite.DisplayCentre(EntManager, mapUid, starSystem.StarSystem.Star.Position); // LuaM
        var starPos = Vector2.Transform(centre, worldToView);
        var starRadius = Star.NAV_PIXEL_SIZE * starSystem.StarSystem.Star.VisualRadius * viewScale; // LuaM

        // LuaM-start: the stellar body stays below planets, grids and contacts.
        // Match the bright Proteus band to Vela's visible disk on the mass scanner only.
        // Accounts for the shared 1.65x scale and the faint outer dust beyond the band.
        if (starSystem.StarSystem.Star.Shader == "ProteusStar" && starSystem.StarSystem.AsteroidBelt != null)
            starRadius *= 3.2f;
        else if (starSystem.StarSystem.Star.Shader == "SupernovaStar")
            starRadius *= 2f;

        _starScopeSprite ??= new StarScopeSprite(IoCManager.Resolve<IPrototypeManager>());
        _starScopeSprite.Draw(handle, starSystem.StarSystem, starPos, starRadius,
            MathF.Atan2(worldToView.M12, worldToView.M11), new UIBox2(Vector2.Zero, PixelSize));
        // LuaM-end

        // WOLFGATE(PlanetScan): worlds draw as their own planet sprite, at a size that reads as a world.
        if (WgDrawScopePlanets(handle, starSystem.StarSystem, worldToView, mapUid)) return;

        foreach (var planet in starSystem.StarSystem.Planets)
        {
            var planetPos = Vector2.Transform(planet.Position, worldToView);
            var planetRadius = Planet.NAV_PIXEL_SIZE * planet.Radius * viewScale;
            handle.DrawCircle(planetPos, planetRadius, Color.Gray.WithAlpha(0.5f));
        }
    }

    // code stolen from IFF beacon rendering code for grids
    private void DrawIFFBeacons(DrawingHandleScreen handle, Matrix3x2 worldToView, MapCoordinates mapPos, EntityUid? mapUid)
    {
//        if (!ShowIFF || mapUid == null) // Commented by LuaM: IFF off hides only the labels
        if (mapUid == null) // LuaM
            return;

        _beaconBlips.Clear();

        var uiXCentre = (int)Width / 2;
        var uiYCentre = (int)Height / 2;
        var blipSize = RadarBlipSize * 0.7f;

        var query = EntManager.AllEntityQueryEnumerator<IFFComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var iff, out var xform))
        {
            if (xform.MapUid != mapUid ||
                EntManager.HasComponent<MapGridComponent>(uid) ||
                (iff.Flags & IFFFlags.Hide) != 0x0)
                continue;

            if (_shuttles.GetIFFLabel(uid, component: iff) is not { } label)
                continue;

            var color = _shuttles.GetIFFColor(uid, self: false, iff);
            var worldPos = _transform.GetWorldPosition(uid);
            // LuaM-start: project the star label with the sprite, retaining the actual beacon coordinates.
            var isStar = EntManager.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == Star.STAR_ENTITY;
            var displayPos = isStar ? StarScopeSprite.DisplayCentre(EntManager, mapUid, worldPos) : worldPos;
            var anchor = Vector2.Transform(displayPos, worldToView);
            var uiPosition = anchor / UIScale;
            // LuaM-end

            var uiXOffset = uiPosition.X - uiXCentre;
            var uiYOffset = uiPosition.Y - uiYCentre;
            var uiDistance = (int)Math.Sqrt(Math.Pow(uiXOffset, 2) + Math.Pow(uiYOffset, 2));
            if (uiDistance == 0) // LuaM: div by zero fix
                uiDistance = 1;
            var uiX = uiXCentre * uiXOffset / uiDistance;
            var uiY = uiYCentre * uiYOffset / uiDistance;

            var isOutsideRadarCircle = uiDistance > Math.Abs(uiX) && uiDistance > Math.Abs(uiY);
            if (isOutsideRadarCircle)
            {
                uiPosition = new Vector2(
                    x: uiXCentre * uiXOffset / uiDistance * 0.95f + uiXCentre,
                    y: uiYCentre * uiYOffset / uiDistance * 0.95f + uiYCentre
                );
            }

            // WOLFGATE(PlanetScan): a world on the scope has its sprite and hover scan instead of a blip and label.
            if (!isOutsideRadarCircle && WgIsScopePlanet(uid, uiPosition)) continue;

// LuaM-start: beacons are scope contacts, the label goes through the shared layout
            var distance = Vector2.Distance(worldPos, mapPos.Position);
            var beaconName = label.Split('\n')[0];
            var beacon = AddScopeContact(anchor, distance, beaconName, color, color, ScopeKind.Station,
                isStar && ShowIFF ? ScopeMarker.Star : ScopeMarker.Beacon);
            beacon.Coords = worldPos;
            beacon.ShowLabel = ShowIFF;
            if (!ShowIFF)
                continue;

            var tagOffset = new Vector2(blipSize, -handle.GetDimensions(Font, beaconName, 0.9f).Y * 0.5f);
            WgBeginTag(uiPosition * UIScale, (uiPosition + tagOffset) * UIScale);
            WgDrawPlanetSignalTag(handle, uid, uiPosition, tagOffset, beaconName); // WOLFGATE(PlanetSignals): what a world holds, over its name.
        }
// LuaM-end
// LuaM-commented-start
//          NfAddBlipToList(_beaconBlips, isOutsideRadarCircle, uiPosition, uiXCentre, uiYCentre, color);
//
//          var distance = Vector2.Distance(worldPos, mapPos.Position);
//          var displayedDistance = distance < 50f ? $"{distance:0.0}" : distance < 1000 ? $"{distance:0}" : $"{distance / 1000:0.0}k";
//
//          var lines = Loc.GetString("shuttle-console-iff-label", ("name", label), ("distance", displayedDistance)).Split('\n');
//          var mainLabel = lines[0];
//
//          var labelOffset = new Vector2(blipSize, -handle.GetDimensions(Font, mainLabel, 0.9f).Y * 0.5f);
//          handle.DrawString(Font, (uiPosition + labelOffset) * UIScale, mainLabel, UIScale * 0.9f, color);
//          WgBeginTag(uiPosition * UIScale, (uiPosition + labelOffset) * UIScale); // LuaM: без раскладки тегов RadarLabels
//          WgDrawPlanetSignalTag(handle, uid, uiPosition, labelOffset, mainLabel); // WOLFGATE(PlanetSignals): what a world holds, over its name.
//
//          if (!ShowIFFDetailed)
//              continue;
//
//          var stackOffset = labelOffset.Y + handle.GetDimensions(Font, mainLabel, 0.9f).Y;
//
//          if (lines.Length > 1)
//          {
//              handle.DrawString(Font, (uiPosition + new Vector2(labelOffset.X, stackOffset)) * UIScale, lines[1], UIScale * 0.7f, color);
//              stackOffset += handle.GetDimensions(Font, lines[1], 0.7f).Y;
//          }
//
//          var coordsText = $"({worldPos.X:0.0}, {worldPos.Y:0.0})";
//          handle.DrawString(Font, (uiPosition + new Vector2(labelOffset.X, stackOffset)) * UIScale, coordsText, UIScale * 0.7f, color);
//      }
//
//      NfDrawBlips(handle, _beaconBlips);
// LuaM-commented-end
    }
}
