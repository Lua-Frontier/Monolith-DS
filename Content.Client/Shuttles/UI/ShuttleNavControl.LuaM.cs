using System.Numerics;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace Content.Client.Shuttles.UI;

// LuaM
public partial class ShuttleNavControl
{
    private readonly NoFlyZoneRenderer _noFlyRenderer = new(); // LuaM

    /// <summary>
    /// Draws the circles of <see cref="MapRadiusIndicatorComponent"/> on the radar.
    /// </summary>
    private void DrawRadiusIndicators(DrawingHandleScreen handle, Matrix3x2 worldToView, Vector2 radarPos, EntityUid? mapUid)
    {
        if (mapUid == null)
            return;

        var indicators = EntManager.System<MapRadiusIndicatorSystem>();
        var viewScale = MathF.Sqrt((worldToView.M11 * worldToView.M11) + (worldToView.M12 * worldToView.M12));
        var radarRange = MaxRadarRangeVector.Length();

        var query = EntManager.EntityQueryEnumerator<MapRadiusIndicatorComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var indicator, out var xform))
        {
            if (xform.MapUid != mapUid)
                continue;

            var center = indicators.GetCenter(uid, indicator, xform);
            if (Vector2.Distance(center, radarPos) > indicator.Radius + radarRange)
                continue;

            if (indicators.IsHiddenFromLocalPlayer(uid, indicator, new MapCoordinates(radarPos, xform.MapID)))
                continue;

            var uiPos = Vector2.Transform(center, worldToView);
            var radius = indicator.Radius * viewScale;

            // LuaM-start
            if (EntManager.TryGetComponent<NoFlyZoneComponent>(uid, out var zone))
            {
                _noFlyRenderer.Draw(handle, uiPos, radius, zone.Faction, Font, PixelSize,
                    custom: zone.Faction == NoFlyFaction.Admin ? indicator.Color : null, caption: zone.Caption);
                continue;
            }

            if (indicator.StationFaction is { } stationFaction)
            {
                _noFlyRenderer.DrawStation(handle, uiPos, radius, stationFaction, indicator, Font, PixelSize);
                continue;
            }

            var (fill, outline) = indicators.GetColors(uid, indicator);
            _noFlyRenderer.DrawIndicator(handle, uiPos, radius, fill, outline, indicator.Center != null);
            // LuaM-end
        }
    }
}
