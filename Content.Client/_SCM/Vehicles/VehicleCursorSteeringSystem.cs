using Content.Shared._SCM.Vehicles;
using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.CombatMode;
using Robust.Client.GameObjects; // SCM
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Vehicles;

public sealed partial class VehicleCursorSteeringSystem : EntitySystem
{
    [Dependency] private SharedCombatModeSystem _combat = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private EntityUid? _vehicle;
    private Angle? _lastHeading;
    private TimeSpan _lastSent;

    // SCM-start
    public override void Initialize()
    {
        base.Initialize();
        // Курсу и башне нужна камера того же кадра, что и положение машины.
        UpdatesAfter.Add(typeof(EyeSystem));
    }
    // SCM-end

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (_player.LocalEntity is not { } user ||
            !TryComp<VehicleOccupantComponent>(user, out var rider) ||
            !TryComp<VehicleSeatsComponent>(rider.Vehicle, out var seats) || seats.Driver != user ||
            !seats.CursorSteering)
        {
            _vehicle = null;
            _lastHeading = null;
            return;
        }

        var vehicle = rider.Vehicle;
        Angle? heading = null;
        if ((seats.FlightControls || _combat.IsInCombatMode(user)) && _input.MouseScreenPosition.IsValid) // SCM
        {
            var target = _eye.PixelToMap(_input.MouseScreenPosition);
            var position = _transform.GetMapCoordinates(vehicle);
            var delta = target.Position - position.Position;
            if (position.MapId == target.MapId && delta.LengthSquared() > 0.25f)
                heading = delta.ToWorldAngle();
        }

        // Send only the world heading, at most 20 Hz. Refresh a stationary cursor before it expires.
        var elapsed = _timing.RealTime - _lastSent;
        if (_vehicle == vehicle && heading is { } next && _lastHeading is { } previous &&
            (elapsed.TotalSeconds < 0.05 ||
             (elapsed.TotalSeconds < 0.25 && Math.Abs(Angle.ShortestDistance(previous, next).Degrees) < 0.5)))
            return;

        if (heading == null && _lastHeading == null)
            return;

        _vehicle = vehicle;
        _lastHeading = heading;
        _lastSent = _timing.RealTime;
        RaisePredictiveEvent(new VehicleSteeringEvent(GetNetEntity(vehicle), (float?) heading?.Theta));
    }
}
