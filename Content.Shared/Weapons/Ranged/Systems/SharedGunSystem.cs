using Content.Shared.Silicons.Borgs.Components; // LuaM
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Shared.ActionBlocker;
using Content.Shared.Actions;
using Content.Shared.Administration.Logs;
using Content.Shared.Audio;
using Content.Shared.Buckle.Components; // Frontier: firing when buckled in space
using Content.Shared.CombatMode;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Examine;
using Content.Shared.Gravity;
using Content.Shared.Hands;
using Content.Shared.Hands.Components;
using Content.Shared.Item;
using Content.Shared.Mech.Components; // Delta-V: Felinids in duffelbags can't shoot.
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Tag;
using Content.Shared.Throwing;
using Content.Shared.Timing;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Whitelist;
using Content.Shared._RMC14.Weapons.Ranged.Prediction;
using Content.Shared.Weapons.Hitscan.Events;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using Robust.Shared.Spawners; // Mono
using Content.Goobstation.Common.Weapons.Multishot; // GoobStation

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem : EntitySystem
{
    [Dependency] private   ActionBlockerSystem _actionBlockerSystem = default!;
    [Dependency] protected IGameTiming Timing = default!;
    [Dependency] protected SharedMapSystem MapManager = default!;
    [Dependency] private   INetManager _netManager = default!;
    [Dependency] protected IPrototypeManager ProtoManager = default!;
    [Dependency] protected IRobustRandom Random = default!;
    [Dependency] protected ISharedAdminLogManager Logs = default!;
    [Dependency] protected DamageableSystem Damageable = default!;
    [Dependency] protected ExamineSystemShared Examine = default!;
    [Dependency] private   ItemSlotsSystem _slots = default!;
    [Dependency] private   RechargeBasicEntityAmmoSystem _recharge = default!;
    [Dependency] protected SharedActionsSystem Actions = default!;
    [Dependency] protected SharedAppearanceSystem Appearance = default!;
    [Dependency] protected SharedAudioSystem Audio = default!;
    [Dependency] private   SharedCombatModeSystem _combatMode = default!;
    [Dependency] protected SharedContainerSystem Containers = default!;
    [Dependency] private   SharedGravitySystem _gravity = default!;
    [Dependency] protected SharedPointLightSystem Lights = default!;
    [Dependency] protected SharedPopupSystem PopupSystem = default!;
    [Dependency] protected SharedPhysicsSystem Physics = default!;
    [Dependency] protected SharedProjectileSystem Projectiles = default!;
    [Dependency] protected SharedTransformSystem TransformSystem = default!;
    [Dependency] protected TagSystem TagSystem = default!;
    [Dependency] protected ThrowingSystem ThrowingSystem = default!;
    [Dependency] private   UseDelaySystem _useDelay = default!;
    [Dependency] private EntityWhitelistSystem _whitelistSystem = default!;
    [Dependency] protected SharedGunPredictionSystem _gunPrediction = default!;

    protected EntityQuery<PhysicsComponent> _physQuery; // Mono
    protected EntityQuery<ProjectileComponent> _projQuery; // Mono
    private EntityQuery<AutoShootGunComponent> _autoShootGunQuery; // Mono

    private const float InteractNextFire = 0.3f;
    private const double SafetyNextFire = 0.5;
    private const float EjectOffset = 0.4f;
    protected const string AmmoExamineColor = "yellow";
    protected const string AmmoExamineSpecialColor = "orange"; // Mono
    protected const string FireRateExamineColor = "yellow";
    public const string ModeExamineColor = "cyan";

    private float _lastFrameTime = 0.05f;

    public override void Initialize()
    {
        SubscribeAllEvent<RequestShootEvent>(OnShootRequest);
        SubscribeAllEvent<RequestStopShootEvent>(OnStopShootRequest);
        SubscribeLocalEvent<GunComponent, MeleeHitEvent>(OnGunMelee);

        // Ammo providers
        InitializeBallistic();
        InitializeBattery();
        InitializeCartridge();
        InitializeChamberMagazine();
        InitializeMagazine();
        InitializeRevolver();
        InitializeBasicEntity();
        InitializeClothing();
        InitializeContainer();
        InitializeSolution();
        InitializeGunExamine(); // Emberfall

        // Interactions
        SubscribeLocalEvent<GunComponent, GetVerbsEvent<AlternativeVerb>>(OnAltVerb);
        SubscribeLocalEvent<GunComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<GunComponent, CycleModeEvent>(OnCycleMode);
        SubscribeLocalEvent<GunComponent, HandSelectedEvent>(OnGunSelected);
        SubscribeLocalEvent<GunComponent, MapInitEvent>(OnMapInit);

        InitializeHolders(); // DeltaV

        _physQuery = GetEntityQuery<PhysicsComponent>(); // Mono
        _projQuery = GetEntityQuery<ProjectileComponent>(); // Mono
        _autoShootGunQuery = GetEntityQuery<AutoShootGunComponent>();
    }

    private void OnMapInit(Entity<GunComponent> gun, ref MapInitEvent args)
    {
#if DEBUG
        if (gun.Comp.NextFire > Timing.CurTime)
            Log.Warning($"Initializing a map that contains an entity that is on cooldown. Entity: {ToPrettyString(gun)}");

        DebugTools.Assert((gun.Comp.AvailableModes & gun.Comp.SelectedMode) != 0x0);
#endif

        RefreshModifiers((gun, gun));
    }

    private void OnGunMelee(EntityUid uid, GunComponent component, MeleeHitEvent args)
    {
        if (!TryComp<MeleeWeaponComponent>(uid, out var melee))
            return;

        if (melee.NextAttack > component.NextFire)
        {
            component.NextFire = melee.NextAttack;
            DirtyField(uid, component, nameof(GunComponent.NextFire));
        }
    }

    private void OnShootRequest(RequestShootEvent msg, EntitySessionEventArgs args)
    {
        // Goobstation - Multishot - Ensures that guns shooting at same time.
        var gunUid = GetEntity(msg.Gun);

        if (HasComp<MultishotComponent>(gunUid) && !HasComp<BorgChassisComponent>(args.SenderSession.AttachedEntity)) // LuaM
            return;
        // Goobstation - End
        var user = args.SenderSession.AttachedEntity;

        if (user == null || !_combatMode.IsInCombatMode(user))
            return;

        if (TryComp<MechPilotComponent>(user.Value, out var mechPilot))
            user = mechPilot.Mech;

        if (!TryGetGun(user.Value, out var ent, out var gun) ||
            HasComp<ItemComponent>(user))
            return;

        if (ent != GetEntity(msg.Gun))
            return;

        gun.ShootCoordinates = GetCoordinates(msg.Coordinates);
        // Goob edit start
        var potentialTarget = GetEntity(msg.Target);
        if (gun.Target == null || !gun.BurstActivated || !gun.LockOnTargetBurst)
            gun.Target = potentialTarget;
        // Goob edit end
        AttemptShoot(user.Value, ent, gun);
    }

    public List<(EntityUid Entity, ProjectileComponent Component)>? ShootRequested(
        NetEntity gun,
        NetCoordinates coordinates,
        NetEntity? target,
        List<int>? shot,
        ICommonSession session)
    {
        var gunUid = GetEntity(gun);
        var user = session.AttachedEntity;

        if (user == null ||
            !_combatMode.IsInCombatMode(user) ||
            !TryGetGun(user.Value, out var ent, out var gunComp))
        {
            return null;
        }

        if (ent != gunUid)
            return null;

        gunComp.ShootCoordinates = GetCoordinates(coordinates);
        gunComp.Target = GetEntity(target);

        AttemptShoot(user.Value, ent, gunComp);

        // Check if shooting was successful by checking if ammo was consumed
        // This is a workaround since AttemptShoot returns void
        if (gunComp.ShotCounter == 0)
            return null;

        var projectiles = new List<(EntityUid Entity, ProjectileComponent Component)>();
        if (shot != null)
        {
            foreach (var id in shot)
            {
                var entity = new EntityUid(id);
                if (_projQuery.TryComp(entity, out var projectile))
                    projectiles.Add((entity, projectile));
            }
        }

        return projectiles;
    }

    private void OnStopShootRequest(RequestStopShootEvent ev, EntitySessionEventArgs args)
    {
        var gunUid = GetEntity(ev.Gun);

        var user = args.SenderSession.AttachedEntity;

        if (user == null)
            return;

        if (TryComp<MechPilotComponent>(user.Value, out var mechPilot))
            user = mechPilot.Mech;

        if (!TryGetGun(user.Value, out var ent, out var gun))
            return;

        if (ent != gunUid)
            return;

        StopShooting(gunUid, gun);
    }

    public bool CanShoot(GunComponent component)
    {
        if (component.NextFire > Timing.CurTime)
            return false;

        return true;
    }

    public bool TryGetGun(EntityUid entity, out EntityUid gunEntity, [NotNullWhen(true)] out GunComponent? gunComp)
    {
        gunEntity = default;
        gunComp = null;

        if (TryComp<MechComponent>(entity, out var mech) &&
            mech.CurrentSelectedEquipment.HasValue &&
            TryComp<GunComponent>(mech.CurrentSelectedEquipment.Value, out var mechGun))
        {
            gunEntity = mech.CurrentSelectedEquipment.Value;
            gunComp = mechGun;
            return true;
        }

        // LuaM-start
        var luamGun = new Content.Shared._LuaM.Weapons.LuaMGetGunEvent();
        RaiseLocalEvent(entity, ref luamGun);
        if (luamGun.Gun is { } overrideGun && TryComp(overrideGun, out GunComponent? overrideComp))
        {
            gunEntity = overrideGun;
            gunComp = overrideComp;
            return true;
        }

        if (luamGun.BlockFallback)
            return false;
        // LuaM-end

        if (TryComp(entity, out HandsComponent? hands) &&
            hands.ActiveHandEntity is { } held &&
            TryComp(held, out GunComponent? gun))
        {
            gunEntity = held;
            gunComp = gun;
            return true;
        }

        // Mono edit - you can use gloves as guns now because its fucking amazing.
        if (_inventory.TryGetSlotEntity(entity, "gloves", out var gloves) &&
            TryComp<GunComponent>(gloves, out var glovesGun))
        {
            gunEntity = gloves.Value;
            gunComp = glovesGun;
            return true;
        }

        // LuaM-start: use the installed module at the same priority as a glove gun.
        if (TryComp<Content.Shared._LuaM.Clothing.ModsuitModules.ModsuitSocketsComponent>(gloves, out var mount) &&
            mount.ActiveGun is { } module && TryComp<GunComponent>(module, out var moduleGun))
        {
            gunEntity = module;
            gunComp = moduleGun;
            return true;
        }
        // LuaM-end

        // Last resort is check if the entity itself is a gun.
        if (TryComp(entity, out gun))
        {
            gunEntity = entity;
            gunComp = gun;
            return true;
        }

        return false;
    }

    // LuaM-start
    // -- Башня крутится на сервере, клиент часто ошибается в предсказании выстрела с едущей машины: звук и вспышку пушки на технике даёт сервер всем, вместе со стрелком
    protected bool IsVehicleMounted(EntityUid gun, out EntityUid vehicle)
    {
        vehicle = gun;
        if (!HasComp<Content.Shared._LuaM.Vehicles.Components.HardpointItemComponent>(gun))
            return false;

        var parent = Transform(gun).ParentUid;
        while (parent.IsValid() && HasComp<Content.Shared._LuaM.Vehicles.Components.HardpointSlotsComponent>(parent))
        {
            vehicle = parent;
            parent = Transform(parent).ParentUid;
        }

        return vehicle != gun;
    }
    // LuaM-end

    // LuaM-start
    protected void SetBurstState(EntityUid uid, GunComponent gun, bool activated, int shots)
    {
        if (gun.BurstActivated != activated)
        {
            gun.BurstActivated = activated;
            DirtyField(uid, gun, nameof(GunComponent.BurstActivated));
        }

        if (gun.BurstShotsCount != shots)
        {
            gun.BurstShotsCount = shots;
            DirtyField(uid, gun, nameof(GunComponent.BurstShotsCount));
        }
    }
    // LuaM-end

    // LuaM-start
    // Потеря доступа к оружию прерывает и уже начатую очередь. Время следующего выстрела сохраняется.
    public void InterruptShooting(EntityUid uid, GunComponent gun)
    {
        gun.ShootCoordinates = null;
        gun.Target = null;
        if (gun.ShotCounter == 0 && !gun.BurstActivated && gun.BurstShotsCount == 0)
            return;

        gun.ShotCounter = 0;
        DirtyField(uid, gun, nameof(GunComponent.ShotCounter));
        SetBurstState(uid, gun, false, 0);
    }
    // LuaM-end

    private void StopShooting(EntityUid uid, GunComponent gun)
    {
        if (gun.ShotCounter == 0)
            return;

        gun.ShotCounter = 0;
        gun.ShootCoordinates = null;
        if (!gun.LockOnTargetBurst || !gun.BurstActivated) // Goob edit
            gun.Target = null;
        Dirty(uid, gun);
    }

    /// <summary>
    /// Frontier - Sets the targeted entity of the gun. Should be called before attempting to shoot to avoid shooting over the target.
    /// </summary>
    public void SetTarget(GunComponent gun, EntityUid target)
    {
        gun.Target = target;
    }

    /// <summary>
    /// Attempts to shoot at the target coordinates. Resets the shot counter after every shot.
    /// </summary>
    public void AttemptShoot(EntityUid user, EntityUid gunUid, GunComponent gun, EntityCoordinates toCoordinates)
    {
        gun.ShootCoordinates = toCoordinates;
        AttemptShoot(user, gunUid, gun);
        gun.ShotCounter = 0;
        DirtyField(gunUid, gun, nameof(GunComponent.ShotCounter));
    }

    // Goobstation - Crawling turret fix
    public void AttemptShoot(EntityUid user, EntityUid gunUid, GunComponent gun, EntityCoordinates toCoordinates, EntityUid target)
    {
        gun.Target = target;
        gun.ShootCoordinates = toCoordinates;
        AttemptShoot(user, gunUid, gun);
        gun.ShotCounter = 0;
    }

    /// <summary>
    /// Shoots by assuming the gun is the user at default coordinates.
    /// </summary>
    public void AttemptShoot(EntityUid gunUid, GunComponent gun)
    {
        var coordinates = new EntityCoordinates(gunUid, gun.DefaultDirection);
        gun.ShootCoordinates = coordinates;
        AttemptShoot(gunUid, gunUid, gun);
        gun.ShotCounter = 0;
    }

    /// <summary>
    /// Mono - attempts to shoot at the target coordinates for specified duration, or refreshes duration if already shooting.
    /// </summary>
    public void AttemptShots(EntityUid user, EntityUid gunUid, GunComponent gun, EntityCoordinates toCoordinates, TimeSpan duration)
    {
        gun.ShootCoordinates = toCoordinates;
        var autoShoot = EnsureComp<AutoShootGunComponent>(gunUid);
        if (autoShoot.RemainingTime < duration)
            autoShoot.RemainingTime = duration;
    }

    protected void AttemptShoot(EntityUid user, EntityUid gunUid, GunComponent gun)
    {
        if (_autoShootGunQuery.TryComp(gunUid, out var auto) && !auto.CanFire && auto.RemainingTime <= TimeSpan.Zero) // Frontier // Mono
            return; // Frontier

        if (gun.FireRateModified <= 0f ||
            !_actionBlockerSystem.CanAttack(user))
        {
            return;
        }

        var toCoordinates = gun.ShootCoordinates;

        if (toCoordinates == null)
            return;

        // LuaM-start: coordinates and a burst lock can independently outlive a floor change.
        // Validate both before advancing the cooldown or taking ammunition.
        var shotMap = Transform(user).MapID;
        if (shotMap == MapId.Nullspace || TransformSystem.GetMapId(toCoordinates.Value) != shotMap ||
            gun.Target is { } aimed && (!TryComp(aimed, out TransformComponent? aimedXform) || aimedXform.MapID != shotMap))
        {
            InterruptShooting(gunUid, gun);
            return;
        }
        // LuaM-end

        var curTime = Timing.CurTime;

        // check if anything wants to prevent shooting
        var prevention = new ShotAttemptedEvent
        {
            User = user,
            Used = (gunUid, gun)
        };
        RaiseLocalEvent(gunUid, ref prevention);
        if (prevention.Cancelled)
            return;

        RaiseLocalEvent(user, ref prevention);
        if (prevention.Cancelled)
            return;

        // Need to do this to play the clicking sound for empty automatic weapons
        // but not play anything for burst fire.
        if (gun.NextFire > curTime)
            return;

        var fireRate = TimeSpan.FromSeconds(1f / gun.FireRateModified);

        if (gun.SelectedMode == SelectiveFire.Burst || gun.BurstActivated)
            fireRate = TimeSpan.FromSeconds(1f / gun.BurstFireRate);

        // Mono
        var rateMulEv = new QueryFireRateMultiplierEvent(1f);
        RaiseLocalEvent(gunUid, ref rateMulEv);
        fireRate *= rateMulEv.ReloadTimeMul;

        // First shot
        // Previously we checked shotcounter but in some cases all the bullets got dumped at once
        // curTime - fireRate is insufficient because if you time it just right you can get a 3rd shot out slightly quicker.
        if (gun.NextFire < curTime - TimeSpan.FromSeconds(0.2)) // Mono - hack to let guns properly fire faster than tickrate because shotCounter is weird
            gun.NextFire = curTime;

        var lastFire = gun.NextFire;
        var catchupTime = curTime - gun.NextFire;
        var shots = (int) Math.Max(Math.Floor(catchupTime.TotalSeconds / fireRate.TotalSeconds), 1);
        gun.NextFire += fireRate * shots;

        // NextFire has been touched regardless so need to dirty the gun.
        DirtyField(gunUid, gun, nameof(GunComponent.NextFire));

        // Get how many shots we're actually allowed to make, due to clip size or otherwise.
        // Don't do this in the loop so we still reset NextFire.
        if (!gun.BurstActivated)
        {
            switch (gun.SelectedMode)
            {
                case SelectiveFire.SemiAuto:
                    shots = Math.Min(shots, 1 - gun.ShotCounter);
                    break;
                case SelectiveFire.Burst:
                    shots = Math.Min(shots, gun.ShotsPerBurstModified - gun.ShotCounter);
                    break;
                case SelectiveFire.FullAuto:
                    break;
                default:
                    throw new ArgumentOutOfRangeException($"No implemented shooting behavior for {gun.SelectedMode}!");
            }
        }
        else
        {
            shots = Math.Min(shots, gun.ShotsPerBurstModified - gun.ShotCounter);
            shots = Math.Min(shots, gun.ShotsPerBurstModified - gun.BurstShotsCount); // LuaM
        }

        var attemptEv = new AttemptShootEvent(user, null);
        RaiseLocalEvent(gunUid, ref attemptEv);

        if (attemptEv.Cancelled)
        {
            if (attemptEv.Message != null)
            {
                PopupSystem.PopupClient(attemptEv.Message, gunUid, user);
            }
            if (!gun.LockOnTargetBurst || gun.ShootCoordinates == null) // Goobstation
                gun.Target = null;
            SetBurstState(gunUid, gun, false, 0); // LuaM: gun.BurstActivated = false; gun.BurstShotsCount = 0 > SetBurstState
            gun.ShotCounter = 0;
            DirtyField(gunUid, gun, nameof(GunComponent.ShotCounter)); // LuaM
            gun.NextFire = attemptEv.KeepCooldown ? lastFire : TimeSpan.FromSeconds(Math.Max(lastFire.TotalSeconds + SafetyNextFire, gun.NextFire.TotalSeconds)); // LuaM
            return;
        }

        var fromCoordinates = Transform(user).Coordinates;
        // LuaM-start
        var luamOrigin = new Content.Shared._LuaM.Weapons.LuaMGetShootOriginEvent(gunUid, toCoordinates.Value);
        RaiseLocalEvent(user, ref luamOrigin);
        if (luamOrigin.Origin is { } luamFrom)
            fromCoordinates = luamFrom;
        toCoordinates = luamOrigin.Target;
        // LuaM-end
        // Remove ammo
        var ev = new TakeAmmoEvent(shots, new List<(EntityUid? Entity, IShootable Shootable)>(), fromCoordinates, user, true); // Frontier: add intent to fire

        // Listen it just makes the other code around it easier if shots == 0 to do this.
        if (shots > 0)
            RaiseLocalEvent(gunUid, ev);

        DebugTools.Assert(ev.Ammo.Count <= shots);
        DebugTools.Assert(shots >= 0);
        UpdateAmmoCount(gunUid);

        // Even if we don't actually shoot update the ShotCounter. This is to avoid spamming empty sounds
        // where the gun may be SemiAuto or Burst.
        gun.ShotCounter += shots;
        DirtyField(gunUid, gun, nameof(GunComponent.ShotCounter));

        if (ev.Ammo.Count <= 0)
        {
            // triggers effects on the gun if it's empty
            var emptyGunShotEvent = new OnEmptyGunShotEvent();
            RaiseLocalEvent(gunUid, ref emptyGunShotEvent);

            if (!gun.LockOnTargetBurst || gun.ShootCoordinates == null) // Goobstation
                gun.Target = null;
            SetBurstState(gunUid, gun, false, 0); // LuaM: gun.BurstActivated = false; gun.BurstShotsCount = 0 > SetBurstState
            gun.ShotCounter = 0;
            gun.NextFire += TimeSpan.FromSeconds(gun.BurstCooldown);

            // Play empty gun sounds if relevant
            // If they're firing an existing clip then don't play anything.
            if (shots > 0)
            {
                if (ev.Reason != null && Timing.IsFirstTimePredicted)
                {
                    PopupSystem.PopupCursor(ev.Reason);
                }

                // Don't spam safety sounds at gun fire rate, play it at a reduced rate.
                // May cause prediction issues? Needs more tweaking
                gun.NextFire = TimeSpan.FromSeconds(Math.Max(lastFire.TotalSeconds + SafetyNextFire, gun.NextFire.TotalSeconds));
                Audio.PlayPredicted(gun.SoundEmpty, gunUid, user);
                return;
            }

            return;
        }

        // Handle burstfire
        // LuaM-start: the burst state is networked through SetBurstState
        if (gun.SelectedMode == SelectiveFire.Burst || gun.BurstActivated)
        {
            var burstShots = gun.BurstShotsCount + shots;
            if (burstShots >= gun.ShotsPerBurstModified)
            {
                gun.NextFire += TimeSpan.FromSeconds(gun.BurstCooldown);
                if (!gun.LockOnTargetBurst || gun.ShootCoordinates == null) // Goobstation
                    gun.Target = null;
                SetBurstState(gunUid, gun, false, 0);
                gun.ShotCounter = 0;
            }
            else
            {
                SetBurstState(gunUid, gun, true, burstShots);
            }
        }
        // LuaM-end

        // Shoot confirmed - sounds also played here in case it's invalid (e.g. cartridge already spent).
        Shoot(gunUid, gun, ev.Ammo, fromCoordinates, toCoordinates.Value, out var userImpulse, user, throwItems: attemptEv.ThrowItems);
        var shotEv = new GunShotEvent(user, ev.Ammo, toCoordinates.Value); // Mono - pass coordinates
        RaiseLocalEvent(gunUid, ref shotEv);

        CauseImpulse(toCoordinates.Value, (gunUid, gun), ev.Ammo.Count);
        UpdateAmmoCount(gunUid); //GoobStation - Multishot
    }

    public void Shoot(
        EntityUid gunUid,
        GunComponent gun,
        EntityUid ammo,
        EntityCoordinates fromCoordinates,
        EntityCoordinates toCoordinates,
        out bool userImpulse,
        EntityUid? user = null,
        bool throwItems = false)
    {
        var shootable = EnsureShootable(ammo);
        Shoot(gunUid, gun, new List<(EntityUid? Entity, IShootable Shootable)>(1) { (ammo, shootable) }, fromCoordinates, toCoordinates, out userImpulse, user, throwItems);
    }

    public abstract void Shoot(
        EntityUid gunUid,
        GunComponent gun,
        List<(EntityUid? Entity, IShootable Shootable)> ammo,
        EntityCoordinates fromCoordinates,
        EntityCoordinates toCoordinates,
        out bool userImpulse,
        EntityUid? user = null,
        bool throwItems = false);

    public virtual void ShootProjectile(EntityUid uid, Vector2 direction, Vector2 gunVelocity, EntityUid gunUid, EntityUid? user = null, float speed = 20f,
                                        float offset = 0f) // Mono - add offset
    {
        var physics = _physQuery.CompOrNull(uid) ?? EnsureComp<PhysicsComponent>(uid);
        Physics.SetBodyStatus(uid, physics, BodyStatus.InAir);

        // LuaM-start
        var projectile = _projQuery.CompOrNull(uid) ?? EnsureComp<ProjectileComponent>(uid);
        var targetVelocity = gunVelocity + direction.Normalized() * (speed * projectile.SpeedMultiplier);
        // LuaM-end
        Physics.SetLinearVelocity(uid, targetVelocity, body: physics);
        // Mono
        if (offset != 0f)
        {
            var bulletXform = Transform(uid);
            var offsetVec = targetVelocity * offset * _lastFrameTime;
            offsetVec = (-TransformSystem.GetWorldRotation(bulletXform.ParentUid)).RotateVec(offsetVec);
            TransformSystem.SetCoordinates(uid, bulletXform.Coordinates.Offset(offsetVec));
        }

        Projectiles.SetShooter(uid, projectile, user ?? gunUid);
        projectile.Weapon = gunUid;

        TransformSystem.SetWorldRotation(uid, direction.ToWorldAngle() + projectile.Angle);
    }

    // Mono - handle hitscan
    public virtual void ShootHitscan(EntityUid uid, EntityCoordinates? fromCoordinates, Vector2 direction, EntityUid gunUid, EntityUid? user = null, EntityUid? target = null)
    {
        if (fromCoordinates is null)
            return;

        var hitscanEv = new HitscanTraceEvent
        {
            FromCoordinates = fromCoordinates.Value,
            ShotDirection = direction.Normalized(),
            Gun = gunUid,
            Shooter = user,
            Target = target,
        };
        RaiseLocalEvent(uid, ref hitscanEv);
    }

    // Mono
    public bool TryNextShootPrototype(Entity<GunComponent?> gun, [NotNullWhen(true)] out EntityPrototype? proto)
    {
        proto = null;
        if (!Resolve(gun, ref gun.Comp))
            return false;

        var checkEv = new CheckShootPrototypeEvent();
        RaiseLocalEvent(gun, ref checkEv);
        proto = checkEv.ShootPrototype;

        return proto != null;
    }

    // Mono
    public EntityPrototype GetBulletPrototype(EntityPrototype cartridge)
    {
        if (cartridge.TryComp<CartridgeAmmoComponent>(out var cartComp, Factory))
        {
            return ProtoManager.Index(cartComp.Prototype);
        }
        return cartridge;
    }

    // Mono
    public DamageSpecifier GetNextDamage(Entity<GunComponent?> gun)
    {
        if (!TryNextShootPrototype(gun, out var shoot))
            return new();

        return GetBulletDamage(shoot);
    }

    // Mono
    public DamageSpecifier GetBulletDamage(EntityPrototype bullet)
    {
        var shoot = GetBulletPrototype(bullet);
        if (shoot.TryComp<HitscanBasicDamageComponent>(out var hitscan, Factory))
            return hitscan.Damage;
        if (shoot.TryComp<ProjectileComponent>(out var proj, Factory))
            return proj.Damage;
        return new();
    }

    // Mono - used for multiple-per-frame projectile offset
    public override void Update(float frameTime)
    {
        _lastFrameTime = frameTime;
    }

    protected abstract void Popup(string message, EntityUid? uid, EntityUid? user);

    /// <summary>
    /// Call this whenever the ammo count for a gun changes.
    /// </summary>
    protected virtual void UpdateAmmoCount(EntityUid uid, bool prediction = true) {}

    protected void SetCartridgeSpent(EntityUid uid, CartridgeAmmoComponent cartridge, bool spent)
    {
        if (cartridge.Spent != spent)
            DirtyField(uid, cartridge, nameof(CartridgeAmmoComponent.Spent));

        cartridge.Spent = spent;

        if (cartridge.DeleteOnSpawn) // Mono - No need to update appearance if cartridge is getting deleted anyways
            return;

        if (cartridge.AutoTimedDespawn != 0 && !IsInGunOrMagazine(uid)) // LuaM: casings left in guns/magazines don't despawn
            EnsureComp<TimedDespawnComponent>(uid).Lifetime = cartridge.AutoTimedDespawn;
        // End mono

        Appearance.SetData(uid, AmmoVisuals.Spent, spent);
    }

    // LuaM
    /// <summary>
    /// Whether the cartridge sits in a gun's chamber or cylinder, or in a magazine, speedloader or ammo box.
    /// Spent casings there must not despawn: the gun would keep pointing at a deleted entity and jam for good.
    /// </summary>
    public bool IsInGunOrMagazine(EntityUid uid)
    {
        if (!Containers.TryGetContainingContainer((uid, null, null), out var container))
            return false;

        var owner = container.Owner;
        return HasComp<GunComponent>(owner)
            || HasComp<BallisticAmmoProviderComponent>(owner)
            || HasComp<RevolverAmmoProviderComponent>(owner)
            || HasComp<ContainerAmmoProviderComponent>(owner);
    }

    /// <summary>
    /// Whether the cartridge stays in a gun that doesn't autocycle (bolt-action, pump) after the shot.
    /// A caseless round there is kept until the gun is cycled, otherwise the gun would fire again without cycling.
    /// </summary>
    public bool KeepsSpentInGun(EntityUid uid)
    {
        if (!Containers.TryGetContainingContainer((uid, null, null), out var container))
            return false;

        var owner = container.Owner;
        return TryComp<BallisticAmmoProviderComponent>(owner, out var ballistic) && !ballistic.AutoCycle
            || TryComp<ChamberMagazineAmmoProviderComponent>(owner, out var chamber) && !chamber.AutoCycle;
    }
    // End LuaM

    /// <summary>
    /// Drops a single cartridge / shell
    /// </summary>
    protected void EjectCartridge(
        EntityUid entity,
        Angle? angle = null,
        bool playSound = true)
    {
        // LuaM-start: a spent caseless round kept in the gun until cycling leaves no casing behind
        if (TryComp<CartridgeAmmoComponent>(entity, out var caseless) && caseless.Spent && caseless.DeleteOnSpawn)
        {
            if (_netManager.IsServer)
                Del(entity);

            return;
        }
        // LuaM-end

        // TODO: Sound limit version.
        var offsetPos = Random.NextVector2(EjectOffset);
        var xform = Transform(entity);

        var coordinates = xform.Coordinates;
        coordinates = coordinates.Offset(offsetPos);

        TransformSystem.SetLocalRotation(entity, Random.NextAngle(), xform);
        TransformSystem.SetCoordinates(entity, xform, coordinates);

        // decides direction the casing ejects and only when not cycling
        if (angle != null)
        {
            Angle ejectAngle = angle.Value;
            ejectAngle += 3.7f; // 212 degrees; casings should eject slightly to the right and behind of a gun
            ThrowingSystem.TryThrow(entity, ejectAngle.ToVec().Normalized() / 100, 5f);
        }
        if (playSound && TryComp<CartridgeAmmoComponent>(entity, out var cartridge))
        {
            Audio.PlayPvs(cartridge.EjectSound, entity, AudioParams.Default.WithVariation(SharedContentAudioSystem.DefaultVariation).WithVolume(-1f));
        }
    }

    protected IShootable EnsureShootable(EntityUid uid)
    {
        if (TryComp<CartridgeAmmoComponent>(uid, out var cartridge))
            return cartridge;

        if (TryComp<HitscanAmmoComponent>(uid, out var hitscanAmmo))
            return hitscanAmmo;

        return EnsureComp<AmmoComponent>(uid);
    }

    protected void RemoveShootable(EntityUid uid)
    {
        RemCompDeferred<CartridgeAmmoComponent>(uid);
        RemCompDeferred<AmmoComponent>(uid);
    }

    protected void MuzzleFlash(EntityUid gun, AmmoComponent component, Angle worldAngle, EntityUid? user = null)
    {
        var attemptEv = new GunMuzzleFlashAttemptEvent();
        RaiseLocalEvent(gun, ref attemptEv);
        if (attemptEv.Cancelled)
            return;

        // Mono - muzzle flash checks gun
        var sprite = component.MuzzleFlash;
        if (TryComp<GunComponent>(gun, out var gunComp) && gunComp.MuzzleFlash != null)
            sprite = gunComp.MuzzleFlash;

        if (sprite == null)
            return;

        var ev = new MuzzleFlashEvent(GetNetEntity(gun), sprite, worldAngle);
        CreateEffect(gun, ev, user);
    }

    // mono
    protected void MuzzleFlash(EntityUid gun, EntProtoId? muzzle, Angle worldAngle, EntityUid? user = null)
    {
        var attemptEv = new GunMuzzleFlashAttemptEvent();
        RaiseLocalEvent(gun, ref attemptEv);
        if (attemptEv.Cancelled)
            return;

        if (muzzle == null)
            return;

        var ev = new MuzzleFlashEvent(GetNetEntity(gun), muzzle, worldAngle);
        CreateEffect(gun, ev, user);
    }

    // Mono - rewritten
    public void CauseImpulse(EntityCoordinates toCoordinates, Entity<GunComponent> ent, float scale)
    {
        var totalImpulse = ent.Comp.Recoil * scale;
        var selfXform = Transform(ent);

        var impulseCoord = new EntityCoordinates(ent, Vector2.Zero);

        if (Containers.TryGetContainingContainer(ent.Owner, out var container))
            impulseCoord = TransformSystem.WithEntityId(impulseCoord, container.Owner);
        else if (selfXform.Anchored && selfXform.ParentUid != selfXform.MapUid)
            return; // LuaM: impulseCoord = TransformSystem.WithEntityId(impulseCoord, selfXform.ParentUid) > return, anchored guns (ship weapons) don't push their ship

        var toEnt = impulseCoord.EntityId;
        if (!_physQuery.TryComp(toEnt, out var toBody))
            return;

        // velocity is in world-aligned coordinates so get vec based off that
        var worldSource = TransformSystem.GetWorldPosition(toEnt);
        var worldTarget = TransformSystem.ToWorldPosition(toCoordinates);
        var dirVec = worldTarget - worldSource;
        dirVec.Normalize();

        var pos = impulseCoord.Position;
        pos = (pos - toBody.LocalCenter) * ent.Comp.RecoilRotation + toBody.LocalCenter;
        Physics.ApplyLinearImpulse(toEnt, -dirVec * totalImpulse, pos);
    }

    public void RefreshModifiers(Entity<GunComponent?> gun, EntityUid? User = null) // GoobStation change - User for NoWieldNeeded
    {
        if (!Resolve(gun, ref gun.Comp))
            return;

        var comp = gun.Comp;
        var ev = new GunRefreshModifiersEvent(
            (gun, comp),
            comp.SoundGunshot,
            comp.CameraRecoilScalar,
            comp.AngleIncrease,
            comp.AngleDecay,
            comp.MaxAngle,
            comp.MinAngle,
            comp.ShotsPerBurst,
            comp.FireRate,
            comp.ProjectileSpeed,
            User // GoobStation change - User for NoWieldNeeded
        );

        // Begin DeltaV additions
        // Raise an event at the user of the gun so they have a chance to modify the gun's details.
        if (gun.Comp.Holder != null)
        {
            RaiseLocalEvent(gun.Comp.Holder.Value, ref ev);
        }
        // End DeltaV additions

        RaiseLocalEvent(gun, ref ev);

        if (comp.SoundGunshotModified != ev.SoundGunshot)
        {
            comp.SoundGunshotModified = ev.SoundGunshot;
            DirtyField(gun, nameof(GunComponent.SoundGunshotModified));
        }

        if (!MathHelper.CloseTo(comp.CameraRecoilScalarModified, ev.CameraRecoilScalar))
        {
            comp.CameraRecoilScalarModified = ev.CameraRecoilScalar;
            DirtyField(gun, nameof(GunComponent.CameraRecoilScalarModified));
        }

        if (!comp.AngleIncreaseModified.EqualsApprox(ev.AngleIncrease))
        {
            comp.AngleIncreaseModified = ev.AngleIncrease;
            DirtyField(gun, nameof(GunComponent.AngleIncreaseModified));
        }

        if (!comp.AngleDecayModified.EqualsApprox(ev.AngleDecay))
        {
            comp.AngleDecayModified = ev.AngleDecay;
            DirtyField(gun, nameof(GunComponent.AngleDecayModified));
        }

        if (!comp.MaxAngleModified.EqualsApprox(ev.MaxAngle))
        {
            comp.MaxAngleModified = ev.MaxAngle;
            DirtyField(gun, nameof(GunComponent.MaxAngleModified));
        }

        if (!comp.MinAngleModified.EqualsApprox(ev.MinAngle))
        {
            comp.MinAngleModified = ev.MinAngle;
            DirtyField(gun, nameof(GunComponent.MinAngleModified));
        }

        if (comp.ShotsPerBurstModified != ev.ShotsPerBurst)
        {
            comp.ShotsPerBurstModified = ev.ShotsPerBurst;
            DirtyField(gun, nameof(GunComponent.ShotsPerBurstModified));
        }

        if (!MathHelper.CloseTo(comp.FireRateModified, ev.FireRate))
        {
            comp.FireRateModified = ev.FireRate;
            DirtyField(gun, nameof(GunComponent.FireRateModified));
        }

        if (!MathHelper.CloseTo(comp.ProjectileSpeedModified, ev.ProjectileSpeed))
        {
            comp.ProjectileSpeedModified = ev.ProjectileSpeed;
            DirtyField(gun, nameof(GunComponent.ProjectileSpeedModified));
        }
    }

    public void SetFireRate(GunComponent component, float fireRate) // Goobstation
    {
        component.FireRate = fireRate;
    }

    public void SetUseKey(GunComponent component, bool useKey) // Goobstation
    {
        component.UseKey = useKey;
    }

    public void SetSoundGunshot(GunComponent component, SoundSpecifier? sound) // Goobstation
    {
        component.SoundGunshot = sound;
    }

    protected abstract void CreateEffect(EntityUid gunUid, MuzzleFlashEvent message, EntityUid? user = null);

    public bool GunPrediction => _gunPrediction?.GunPrediction ?? false;

    public abstract void PlayImpactSound(EntityUid otherEntity, DamageSpecifier? modifiedDamage, SoundSpecifier? weaponSound, bool forceWeaponSound, Robust.Shared.Player.Filter? filter = null, Entity<ProjectileComponent, PhysicsComponent>? projectile = null);

    /// <summary>
    /// Used for animated effects on the client.
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class HitscanEvent : EntityEventArgs
    {
        public List<(NetCoordinates coordinates, Angle angle, SpriteSpecifier Sprite, float Distance)> Sprites = new();
    }
}

/// <summary>
/// Raised when a chamber-mag gun's bolt is opened or closed.
/// </summary>
public record struct BoltStateChangedEvent(EntityUid User, bool Closed); //Mono

/// <summary>
///     Raised directed on the gun before firing to see if the shot should go through.
/// </summary>
/// <remarks>
///     Handling this in server exclusively will lead to mispredicts.
/// </remarks>
/// <param name="User">The user that attempted to fire this gun.</param>
/// <param name="Cancelled">Set this to true if the shot should be cancelled.</param>
/// <param name="ThrowItems">Set this to true if the ammo shouldn't actually be fired, just thrown.</param>
[ByRefEvent]
public record struct AttemptShootEvent(EntityUid User, string? Message, bool Cancelled = false, bool ThrowItems = false)
{
    public bool KeepCooldown; // LuaM: a cancelled shot that was never fired keeps the reload, e.g. a turret still turning
}

/// <summary>
///     Raised directed on the gun after firing.
/// </summary>
/// <param name="User">The user that fired this gun.</param>
[ByRefEvent]
public record struct GunShotEvent(EntityUid User, List<(EntityUid? Uid, IShootable Shootable)> Ammo, EntityCoordinates ToCoordinates); // Mono - pass coordinates

public enum EffectLayers : byte
{
    Unshaded,
}

[Serializable, NetSerializable]
public enum AmmoVisuals : byte
{
    Spent,
    AmmoCount,
    AmmoMax,
    HasAmmo, // used for generic visualizers. c# stuff can just check ammocount != 0
    MagLoaded,
    BoltClosed,
}
