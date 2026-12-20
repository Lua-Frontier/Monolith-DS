using System.Numerics;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace Content.Client.Shuttles.UI;

// LuaM
public sealed partial class ShuttleMapControl
{
    internal (NoFlyFaction Faction, int Radius, Color? Tint, string? Caption)? NoFlyPreview; // LuaM

    internal int? SafeZonePreview; // LuaM

    private readonly NoFlyZoneRenderer _noFlyRenderer = new(); // LuaM

    /// <summary>
    /// Draws the circles of <see cref="MapRadiusIndicatorComponent"/> on the viewed map.
    /// </summary>
    private void DrawRadiusIndicators(DrawingHandleScreen handle, Matrix3x2 matty, Box2 viewBox)
    {
        // LuaM-start
        if (NoFlyPreview is { } preview)
            _noFlyRenderer.Draw(handle, MidPointVector, preview.Radius * MinimapScale, preview.Faction, Font, PixelSize, preview: true,
                custom: preview.Tint, caption: preview.Caption);
        if (SafeZonePreview is { } safeRadius)
            _noFlyRenderer.DrawSafeZonePreview(handle, MidPointVector, safeRadius * MinimapScale);
        // LuaM-end
        var indicators = EntManager.System<MapRadiusIndicatorSystem>();

        // Same viewer as the radar stealth check of the grids on this map.
        var viewerUid = _console ?? _shuttleEntity;
        MapCoordinates? viewer = viewerUid != null && EntManager.EntityExists(viewerUid)
            ? _xformSystem.GetMapCoordinates(viewerUid.Value)
            : null;

        var query = EntManager.EntityQueryEnumerator<MapRadiusIndicatorComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var indicator, out var xform))
        {
            if (xform.MapID != ViewingMap)
                continue;

            var center = indicators.GetCenter(uid, indicator, xform);
            if (!viewBox.Enlarged(indicator.Radius).Contains(center))
                continue;

            if (viewer is { } viewerCoords && indicators.IsHiddenFromLocalPlayer(uid, indicator, viewerCoords))
                continue;

            var localPos = Vector2.Transform(center, matty);
            var uiPos = ScalePosition(localPos with { Y = -localPos.Y });
            var radius = indicator.Radius * MinimapScale;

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
