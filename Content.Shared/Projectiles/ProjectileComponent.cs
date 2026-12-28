using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using System.Numerics;

namespace Content.Shared.Projectiles;

[RegisterComponent, NetworkedComponent] // SCM
public sealed partial class ProjectileComponent : Component
{
    /// <summary>
    ///     The angle of the fired projectile.
    /// </summary>
    [DataField] // SCM
    public Angle Angle;

    // SCM-start
    [DataField]
    public float SpeedMultiplier = 1f;

    // Проверять тонкие препятствия между шагами физики и ниже общего порога скорости.
    [DataField]
    public bool AlwaysRaycast;

    // Вторичный снаряд наследует оружие для учёта попаданий, но появляется в точке разрыва.
    [DataField]
    public bool IsFragment;
    // SCM-end

    /// <summary>
    ///     The effect that appears when a projectile collides with an entity.
    /// </summary>
    [DataField, ViewVariables(VVAccess.ReadWrite)]
    public EntProtoId? ImpactEffect;

    /// <summary>
    ///     User that shot this projectile.
    /// </summary>
    [DataField] // SCM
    public EntityUid? Shooter;

    /// <summary>
    ///     Weapon used to shoot.
    /// </summary>
    [DataField] // SCM
    public EntityUid? Weapon;

    /// <summary>
    ///     The projectile spawns inside the shooter most of the time, this prevents entities from shooting themselves.
    /// </summary>
    [DataField] // SCM
    public bool IgnoreShooter = true;

    /// <summary>
    ///     The amount of damage the projectile will do.
    /// </summary>
    [DataField(required: true)] [ViewVariables(VVAccess.ReadWrite)]
    public DamageSpecifier Damage = new();

    /// <summary>
    ///     If the projectile should be deleted on collision.
    /// </summary>
    [DataField]
    public bool DeleteOnCollide = true;

    /// <summary>
    ///     Ignore all damage resistances the target has.
    /// </summary>
    [DataField]
    public bool IgnoreResistances = false;

    /// <summary>
    ///     Get that juicy FPS hit sound.
    /// </summary>
    [DataField]
    public SoundSpecifier? SoundHit;

    /// <summary>
    ///     Force the projectiles sound to play rather than potentially playing the entity's sound.
    /// </summary>
    [DataField]
    public bool ForceSound = false;

    /// <summary>
    ///     Whether this projectile will only collide with entities if it was shot from a gun (if <see cref="Weapon"/> is not null).
    /// </summary>
    [DataField]
    public bool OnlyCollideWhenShot = false;

    /// <summary>
    ///     If true, the projectile has hit enough targets and should no longer interact with further collisions pending deletion.
    /// </summary>
    [DataField] // Mono - networked // SCM
    public bool ProjectileSpent;

    /// <summary>
    ///     When a projectile has this threshold set, it will continue to penetrate entities until the damage dealt reaches this threshold.
    /// </summary>
    [DataField]
    public FixedPoint2 PenetrationThreshold = FixedPoint2.Zero;

    /// <summary>
    ///     If set, the projectile will not penetrate objects that lack the ability to take these damage types.
    /// </summary>
    [DataField]
    public List<string>? PenetrationDamageTypeRequirement;

    // SCM-start
    [DataField]
    public bool PenetrateMobs;

    /// <summary>
    ///     When set, everything is passed through like mobs with <see cref="PenetrateMobs"/>, even when the hit
    ///     does not destroy it, except armor thicker than this value or armor that cannot be pierced.
    ///     Wall tiers carry the thickness: 3, 5, 10, 15, outposts 20.
    /// </summary>
    [DataField]
    public int? PenetrateMaxThickness;

    // Server-only. Keep target IDs so multiple fixtures cannot consume extra hits.
    public EntityUid? PiercedStructure;
    public EntityUid? FirstPiercedMob;
    public EntityUid? SecondPiercedMob;
    // SCM-end

    /// <summary>
    ///     Tracks the amount of damage dealt for penetration purposes.
    /// </summary>
    [DataField]
    public FixedPoint2 PenetrationAmount = FixedPoint2.Zero;

    /// <summary>
    ///     Mono: Determines either should be entity deleted on collision if damage == null or not.
    /// </summary>
    [DataField]
    public bool NoDamageDelete = true;

    // Goobstation Start
    [DataField]
    public float ArmorPenetration;
    // Goobstation End

    /// <summary>
    ///     Mono - Needed for hack to allow us to work properly when raycasting through continuous batches of wall.
    /// </summary>
    [DataField]
    public Vector2? RaycastResetVelocity = null;

    // Mono
    [DataField]
    public float LinearDampening = 0f;

    // SCM
    /// <summary>
    ///     Server only: the projectile system moves this shot instead of the physics solver, its path is clear.
    /// </summary>
    [ViewVariables]
    public bool FreeFlight;
}
