/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Vehicles.Components;

// -- Порт GridVehicleMover из RMC-14: машина двигается кинематически, проверяя корпус пробами по пути
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class GridVehicleMoverComponent : Component
{
    [DataField]
    public float MaxSpeed = 6f;

    // SCM-start
    public float ModuleSpeedMultiplier = 1f;
    public float ModuleAccelerationMultiplier = 1f;
    public float EffectiveMaxSpeed => MaxSpeed * ModuleSpeedMultiplier;
    // SCM-end

    [DataField]
    public float MaxReverseSpeed = 3f;

    [DataField]
    public float Acceleration = 5f;

    [DataField]
    public float ReverseAcceleration = 4f;

    [DataField]
    public float Deceleration = 12f;

    [DataField]
    public float MaxRotationSpeedDegrees = 120f;

    [DataField]
    public float RotationAccelerationDegrees = 240f;

    [DataField]
    public float RotationDecelerationDegrees = 300f;

    // -- Гусеничная техника разворачивается на месте с этой скоростью; 0 — только на ходу, как колёсная
    [DataField]
    public float PivotRotationSpeedDegrees;

    // SCM-start
    [DataField]
    public bool SelectHeadingAtRest;
    // SCM-end

    [DataField]
    public float AlignmentAssistDegrees = 8f;

    [DataField]
    public float AlignmentAssistMaxSpeed = 1.5f;

    [DataField]
    public float ProbeStep = 0.2f;

    [DataField]
    public float RamMinSpeed = 3f;

    [DataField]
    public float RamStructureDamage = 12f;

    [DataField]
    public float RamHullDamage = 2f;

    [DataField]
    public float MobRamDamage = 2.5f;

    [DataField]
    public float MobRamSpeedMultiplier = 0.9f;

    [DataField]
    public float MobCollisionHullDamage = 4f;

    [DataField]
    public float MobKnockdownTime = 1.5f;

    [DataField]
    public float MobThrowDistancePerSpeed = 0.3f;

    [DataField]
    public float MobThrowMinDistance = 1.5f;

    [DataField]
    public float MobThrowMaxDistance = 4f;

    // -- Тяжёлая машина сносит деревья и валуны на малой скорости и почти не теряет ход
    [DataField]
    public float CrushMinSpeedScale = 1f;

    [DataField]
    public float? CrushSpeedRetention;

    [DataField]
    public float CrushHullDamageScale = 1f;

    [DataField]
    public float MobThrowMinSpeed = 6f;

    [DataField]
    public float MobThrowSideRatio = 0.6f;

    [DataField]
    public float FullSpeedIntegrityFraction = 0.7f;

    [DataField]
    public float SpeedAtZeroIntegrity = 0.6f;

    [DataField]
    public float DriftMinSpeed;

    [DataField]
    public float DriftGripDegrees = 70f;

    [DataField]
    public float DriftRecoverDegrees = 240f;

    [DataField]
    public float DriftMaxDegrees = 50f;

    [DataField]
    public float DriftDrag = 10f;

    // Ручник ограничивает тягу в обоих направлениях и плавно гасит превышение скорости.
    [DataField]
    public float HandbrakeDeceleration = 5f;

    [DataField]
    public float HandbrakeAccelerationScale = 0.7f;

    [DataField]
    public float HandbrakeSpeedScale = 0.55f;

    [DataField]
    public float HandbrakeDriftMinSpeed = 3.5f;

    [AutoNetworkedField]
    public bool Handbrake;

    // SCM-start
    // У наблюдателей нет ввода водителя, поэтому передаём состояние рабочего тормоза.
    [AutoNetworkedField]
    public bool Braking;
    // SCM-end

    // -- Ограничитель скорости водителя, доля от MaxSpeed
    [DataField, AutoNetworkedField]
    public float SpeedLimit = 1f;

    [DataField]
    public float MinSpeedLimit = 0.1f;

    [AutoNetworkedField]
    public float CurrentSpeed;

    // -- Угол заноса: насколько нос машины ушёл от направления движения
    [AutoNetworkedField]
    public float DriftDegrees;

    [AutoNetworkedField]
    public float AngularVelocityDegrees;

    [AutoNetworkedField]
    public bool IsMoving;

    [AutoNetworkedField]
    public bool Floating;

    // SCM-start
    [AutoNetworkedField]
    public bool HoverThrusting;

    public float EngineLoad => Floating
        ? (HoverThrusting ? 1f : 0f)
        : EffectiveMaxSpeed > 0f ? Math.Clamp(MathF.Abs(CurrentSpeed) / EffectiveMaxSpeed, 0f, 1f) : 0f;
    // SCM-end

    [ViewVariables]
    public Dictionary<EntityUid, TimeSpan> HitCooldowns = new();

    // -- Класс массы решает, что машина сносит на ходу и кого сдвигает при ударе
    [DataField]
    public VehicleWeightClass WeightClass = VehicleWeightClass.Light;

    // SCM-start
    /// <summary>Metres of water that drown the engine when the entire hull is immersed.</summary>
    [DataField] public float StallDepth = 1f;

    /// <summary>Fraction of top speed lost per metre when fording.</summary>
    [DataField] public float WaterDrag = 0.8f;
    // SCM-end

    // -- На малой скорости машина толкает машину своего класса и легче, а не упирается в неё
    [DataField]
    public bool CanPushVehicles = true;

    [DataField]
    public float PushMaxSpeed = 1.5f;

    // SCM — Скорость от удара хранится в мировых осях, в том числе при смене грида.
    [AutoNetworkedField]
    public Vector2 ImpactVelocity;

    [AutoNetworkedField]
    public float ImpactSpinDegrees;
}

// Редкие изменения контактов не нужно передавать с каждым обновлением скорости.
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleRamContactsComponent : Component
{
    [AutoNetworkedField]
    public float SmashSlowMultiplier = 1f;

    [AutoNetworkedField]
    public TimeSpan SmashSlowUntil;

    [AutoNetworkedField]
    public Dictionary<NetEntity, TimeSpan> Hits = new(); // SCM: откатываем контакты и с мобами, и с препятствиями

    // Повторная проверка тупика должна откатываться вместе с позой водителя.
    [AutoNetworkedField]
    public NetEntity UnstickGrid;

    [AutoNetworkedField]
    public Vector2 UnstickCheckedPosition;

    [AutoNetworkedField]
    public Angle UnstickCheckedRotation;

    [AutoNetworkedField]
    public TimeSpan UnstickRetryAt;
}

[Serializable, NetSerializable]
public enum VehicleWeightClass : byte
{
    Weak,
    Light,
    Medium,
    Heavy,
}
