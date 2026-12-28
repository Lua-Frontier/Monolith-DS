/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared.Damage; // SCM
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Vehicles.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class HardpointSlotsComponent : Component
{
    [DataField(required: true)]
    public string Family = string.Empty;

    [DataField(required: true)]
    public List<HardpointSlot> Slots = new();

    // SCM-start
    [DataField] public Dictionary<string, EntProtoId>? Loadout;
    [DataField] public float PlowMultiplier = 1f;
    [DataField] public float DemolitionDps;

    public float ActivePlowMultiplier = 1f;
    public EntityUid? PlowTarget;
    public TimeSpan LastPlowContact;
    public TimeSpan NextDemolition;
    // SCM-end

    [ViewVariables]
    public List<(EntityUid Holder, HardpointSlot Slot, EntityUid? Item)>? SlotCache;
}

[DataDefinition]
public sealed partial class HardpointSlot
{
    [DataField(required: true)]
    public string Id = string.Empty;

    [DataField("hardpointType", required: true)]
    public HardpointType Type;

    [DataField]
    public string? VisualLayer;

    [DataField]
    public EntProtoId? StartingItem;

    [DataField]
    public float InsertDelay = 2f;
}

[Serializable, NetSerializable]
public enum HardpointType : byte
{
    Turret,
    Cannon,
    Launcher,
    RoofAttachment,
    FrontAttachment,
    Wheel,
    // SCM-start
    Armor,
    Support,
    // SCM-end
}

[RegisterComponent, NetworkedComponent]
public sealed partial class HardpointItemComponent : Component
{
    [DataField("hardpointType", required: true)]
    public HardpointType Type;

    [DataField(required: true)]
    public string Family = string.Empty;

    // SCM-start
    [DataField] public string[] AdditionalFamilies = [];
    [DataField] public DamageModifierSet? ArmorModifiers;
    [DataField] public float ExplosionCoefficient = 1f;
    [DataField] public float WearFraction;
    [DataField] public float SpeedMultiplier = 1f;
    [DataField] public float AccelerationMultiplier = 1f;
    [DataField] public float FireRateMultiplier = 1f;
    [DataField] public float GunnerPvsBonus;
    // SCM-end

    [DataField]
    public string? VisualState;

    // SCM-start
    // Отдельный спрайт модуля. При его отсутствии используется штатная раскраска башни.
    [DataField] public string? VisualSprite;
    // SCM-end

    public EntityUid? BurstShooter; // SCM

    // -- Дуло в пикселях от центра спрайта башни для каждого ракурса, ось Y вверх
    [DataField]
    public Dictionary<Direction, Vector2> MuzzleOffsets = new();

    [DataField]
    public string? AmmoType;

    [DataField]
    public float SpotlightRadiusMultiplier = 1f;

    [DataField]
    public float StructureDamageMultiplier = 1f;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleAmmoBoxComponent : Component
{
    [DataField(required: true)]
    public string AmmoType = string.Empty;

    [DataField, AutoNetworkedField]
    public int Amount = 500;

    [DataField]
    public float LoadDelay = 3f;

    [DataField]
    public SoundSpecifier? LoadSound = new SoundPathSpecifier("/Audio/Weapons/Guns/MagIn/lmg_magin.ogg");
}

// SCM-start
[Serializable, NetSerializable]
public enum VehicleTurretMode : byte
{
    Locked,
    Manual,
    Autonomous, // SCM
}
// SCM-end

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleTurretComponent : Component
{
    [DataField]
    public string TurretSlot = "turret";

    [DataField]
    public float RotationSpeedDegrees = 180f;

    [DataField]
    public float FireGraceDegrees = 2f;

    [DataField]
    public float AimDeadzoneDegrees = 1.5f;

    [DataField]
    public float AimReverseDelay = 0.06f;

    [DataField]
    public float FadedAlpha = 0.6f; // SCM

    [DataField]
    public Dictionary<Direction, Vector2> PixelOffsets = new();

    // SCM-start
    // A built-in mount has a sprite but no removable item or weapon slot.
    [DataField]
    public string? FixedState;

    [DataField]
    public float PivotHeightPixels;

    [DataField]
    public Dictionary<Direction, Vector2>? WeaponPixelOffsets;
    // SCM-end

    [DataField]
    public float MuzzleLength = 0.5f;

    [DataField]
    public string Sprite = "_SCM/Structures/Vehicles/Humvee/humvee.rsi";

    // SCM: относительно корпуса в покое, относительно грида при наведении.
    [DataField, AutoNetworkedField]
    public Angle Rotation;

    [ViewVariables]
    public Vector2? AimOffset;

    // SCM-start
    [AutoNetworkedField]
    public VehicleTurretMode Mode;

    public bool Manned => Mode == VehicleTurretMode.Manual;
    public bool Tracking => Mode != VehicleTurretMode.Locked;

    // Сервер хранит исходные модули для освобождения рук и остановки очереди при демонтаже.
    public EntityUid? MannedTurret; // Для встроенной установки хранится сама рукоятка.
    public EntityUid? ActiveGun;
    // SCM-end

    [DataField, AutoNetworkedField]
    public HardpointType SelectedWeapon = HardpointType.Cannon;
}

[Serializable, NetSerializable]
public enum VehicleVisuals : byte
{
    Damaged,
    Layer,
}
