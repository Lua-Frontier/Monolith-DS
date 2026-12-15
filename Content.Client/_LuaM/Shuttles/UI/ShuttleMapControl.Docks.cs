using System.Numerics;
using Content.Shared.Shuttles.BUIStates;
using Robust.Client.Graphics;

namespace Content.Client.Shuttles.UI;

// LuaM: порты у гридов, нарисованных на карте контуром; данные те же, что у NAV
public sealed partial class ShuttleMapControl
{
    // -- издалека порты не рисуются, чтобы не закрывать края грида
    private const float MapDockMinScale = 0.625f / 3f;

    private readonly RadarPrimitiveBatch _mapDocks = new(DrawPrimitiveTopology.TriangleList);
    private readonly Vector2[] _mapDockQuad = new Vector2[4];

    public Func<NetEntity, List<DockingPortState>?>? DockSource;

    private void AddMapDocks(EntityUid grid, Matrix3x2 gridToView)
    {
        if (DockSource == null || MinimapScale < MapDockMinScale * UIScale)
            return;

        if (DockSource(EntManager.GetNetEntity(grid)) is not { } docks)
            return;

        var half = Math.Clamp(0.6f * MinimapScale, 1.5f * UIScale, 3f * UIScale);
        foreach (var state in docks)
        {
            var position = Vector2.Transform(state.Coordinates.Position, gridToView);
            if (position.X < -half || position.Y < -half || position.X > PixelSize.X + half || position.Y > PixelSize.Y + half)
                continue;

            _mapDockQuad[0] = position + new Vector2(-half, -half);
            _mapDockQuad[1] = position + new Vector2(half, -half);
            _mapDockQuad[2] = position + new Vector2(half, half);
            _mapDockQuad[3] = position + new Vector2(-half, half);
            _mapDocks.AddFan(Color.ToSrgb(state.HighlightedRadarColor).WithAlpha(0.8f), _mapDockQuad);
        }
    }
}
