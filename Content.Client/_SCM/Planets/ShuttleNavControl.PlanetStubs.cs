using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.Map;

// -- SCM: упрощённые замены помощников радара Wolfgate (RadarLabels, RadarMenu, Cockpit), которые нужны планетным слоям радара; модули не переносим
namespace Content.Client.Shuttles.UI;

public partial class ShuttleNavControl
{
    private Vector2 _scmTagBelow;
    private Vector2 _scmTagAbove;

    private void WgBeginTag(Vector2 anchor, Vector2 position, int priority = 0, bool always = false, int? key = null)
    {
        _scmTagBelow = position;
        _scmTagAbove = position;
    }

    private void WgTagLine(DrawingHandleScreen handle, string text, float scale, Color color)
    {
        handle.DrawString(Font, _scmTagBelow, text, scale, color);
        _scmTagBelow.Y += handle.GetDimensions(Font, text, scale).Y;
    }

    private void WgTagAbove(DrawingHandleScreen handle, string text, float scale, Color color)
    {
        _scmTagAbove.Y -= handle.GetDimensions(Font, text, scale).Y;
        handle.DrawString(Font, _scmTagAbove, text, scale, color);
    }

    private bool WgOpenWorldMenu(EntityUid body)
    {
        return false;
    }

    private bool WgOpenRadarMenu(Vector2 relative)
    {
        return false;
    }

    private bool WgContactShown(EntityUid grid)
    {
        return true;
    }

    public bool WgCockpitTryGetWorldToView(out Matrix3x2 worldToView, out MapId map)
    {
        worldToView = default;
        map = MapId.Nullspace;
        if (_coordinates == null || _rotation == null ||
            !EntManager.TryGetComponent<TransformComponent>(_coordinates.Value.EntityId, out var xform) ||
            xform.MapID == MapId.Nullspace)
            return false;

        var centre = _transform.ToMapCoordinates(_coordinates.Value).Offset(_rotation.Value.RotateVec(Offset));
        var worldToShuttle = Matrix3Helpers.CreateTranslation(-centre.Position) * Matrix3Helpers.CreateRotation(-_rotation.Value);
        var shuttleToView = Matrix3x2.CreateScale(new Vector2(MinimapScale, -MinimapScale)) * Matrix3x2.CreateTranslation(MidPointVector);
        worldToView = worldToShuttle * shuttleToView;
        map = xform.MapID;
        return true;
    }
}
