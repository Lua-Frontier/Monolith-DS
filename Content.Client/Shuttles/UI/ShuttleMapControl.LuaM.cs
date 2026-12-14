using System.Numerics;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.Graphics;
using Robust.Shared.Map;

namespace Content.Client.Shuttles.UI;

// LuaM
public sealed partial class ShuttleMapControl
{
    internal NoFlyFaction? NoFlyPreview; // LuaM

    private readonly NoFlyZoneRenderer _noFlyRenderer = new(); // LuaM

    /// <summary>
    /// Draws the circles of <see cref="MapRadiusIndicatorComponent"/> on the viewed map.
    /// </summary>
    private void DrawRadiusIndicators(DrawingHandleScreen handle, Matrix3x2 matty, Box2 viewBox)
    {
        // LuaM-start
        if (NoFlyPreview is { } faction)
            _noFlyRenderer.Draw(handle, MidPointVector, NoFlyZoneComponent.Radius * MinimapScale, faction, preview: true);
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
                var accent = _noFlyRenderer.Draw(handle, uiPos, radius, zone.Faction);
                var label = Loc.GetString(zone.Faction == NoFlyFaction.Tsf ? "no-fly-tsf" : "no-fly-nordfall");
                var size = handle.GetDimensions(_font, label, 1f);
                var pos = uiPos - size / 2;
                var padding = new Vector2(6, 3);
                handle.DrawRect(new UIBox2(pos - padding, pos + size + padding), Color.Black.WithAlpha(0.78f));
                handle.DrawLine(pos - padding, pos - padding + new Vector2(0, size.Y + 6), accent);
                handle.DrawString(_font, pos, label, accent);
                continue;
            }
            // LuaM-end
            handle.DrawCircle(uiPos, radius, indicator.Color.WithAlpha(indicator.FillAlpha));
            handle.DrawCircle(uiPos, radius, (indicator.OutlineColor ?? indicator.Color).WithAlpha(indicator.OutlineAlpha), filled: false);
        }
    }
}
