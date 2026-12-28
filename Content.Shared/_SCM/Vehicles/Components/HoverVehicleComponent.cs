using System.Numerics; // SCM
using Robust.Shared.GameStates;

namespace Content.Shared._SCM.Vehicles.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class HoverVehicleComponent : Component
{
    [DataField]
    public float Thrust = 4f;

    [DataField]
    public float MaxSpeed = 12f;

    // SCM-start
    // Время торможения с полной скорости. Параметры заноса в полёте общие с настройками Sport.
    [DataField] public float BrakeDuration = 1.15f;
    [DataField] public float DriftMinSpeed = 9f;
    [DataField] public float DriftGripDegrees = 82f;
    [DataField] public float DriftMaxDegrees = 50f;
    [DataField] public float DriftRecoverDegrees = 240f;
    [DataField] public float DriftDrag = 10f;

    public float BrakeDeceleration(float topSpeed) => topSpeed / MathF.Max(0.1f, BrakeDuration);
    // SCM-end

    [DataField]
    public float RotationSpeedDegrees = 120f;

    // SCM-start
    [DataField] public bool InertialSteering;
    [DataField] public float CoastDeceleration;
    [DataField] public float LiftHeight;
    [DataField] public float LiftDuration = 1.5f;
    [DataField] public float ExhaustWidth = 0.55f;
    [DataField] public float? ExhaustSideWidth;
    [DataField] public Dictionary<Direction, List<Vector2>> ExhaustPixels = new();

    // Клиентская фаза подъёма. Физический корпус не отрывается от карты.
    public float LiftProgress;
    public float Lift => LiftProgress * LiftProgress * (3f - 2f * LiftProgress);
    // SCM-end
}
