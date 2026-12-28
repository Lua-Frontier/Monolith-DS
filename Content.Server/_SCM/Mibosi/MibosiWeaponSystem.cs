using System.Numerics;
using Content.Server._SCM.Concussion;
using Content.Shared._SCM.Mibosi;
using Content.Shared.ActionBlocker;
using Content.Shared.Actions;
using Content.Shared.Camera;
using Content.Shared.Damage;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Physics;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Mibosi;

public sealed partial class MibosiWeaponSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private ActionContainerSystem _containers = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedCameraRecoilSystem _camera = default!;
    [Dependency] private ConcussionSystem _concussion = default!;
    [Dependency] private SharedContainerSystem _storage = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedMeleeWeaponSystem _melee = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ThrowingSystem _throwing = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private static readonly EntProtoId Shockwave = "ExplosionEffectGrenadeShockWave";
    private static readonly EntProtoId Embers = "ExplosionEffectGrenadeEmbers";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MibosiWeaponComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MibosiWeaponComponent, ItemWieldedEvent>(OnWield);
        SubscribeLocalEvent<MibosiWeaponComponent, ItemUnwieldedEvent>(OnUnwield);

        SubscribeLocalEvent<MibosiKanaboComponent, MibosiDashEvent>(OnDash);
        SubscribeLocalEvent<MibosiKanaboComponent, MibosiSweepEvent>(OnSweep);
        SubscribeLocalEvent<MibosiDashComponent, ThrowDoHitEvent>(OnHit);
        SubscribeLocalEvent<MibosiDashComponent, StopThrowEvent>(OnStop);
        SubscribeLocalEvent<MibosiDashComponent, ThrownEvent>(OnRethrown);
    }

    private void OnMapInit(Entity<MibosiWeaponComponent> ent, ref MapInitEvent args)
    {
        foreach (var action in ent.Comp.Actions)
            _containers.AddAction(ent.Owner, action);
    }

    private void OnWield(Entity<MibosiWeaponComponent> ent, ref ItemWieldedEvent args)
    {
        if (MibosiSystem.IsOni(EntityManager, args.User))
            _actions.GrantContainedActions(args.User, ent.Owner);
    }

    private void OnUnwield(Entity<MibosiWeaponComponent> ent, ref ItemUnwieldedEvent args)
    {
        _actions.RemoveProvidedActions(args.User, ent.Owner);
        if (TryComp(args.User, out MibosiDashComponent? dash) && dash.Weapon == ent.Owner)
            dash.Cancelled = true;
    }

    private bool CanStrike(EntityUid user, EntityUid weapon)
    {
        return MibosiSystem.IsOni(EntityManager, user) &&
               _mobs.IsAlive(user) &&
               !_storage.IsEntityInContainer(user) &&
               _hands.IsHolding(user, weapon, out _) &&
               TryComp(weapon, out WieldableComponent? wield) && wield.Wielded &&
               _blocker.CanUseHeldEntity(user, weapon);
    }

    private bool TryAim(EntityUid weapon, WorldTargetActionEvent args, out Vector2 delta)
    {
        delta = default;
        var user = args.Performer;
        if (args.Handled || !CanStrike(user, weapon) || HasComp<ThrownItemComponent>(user) ||
            !args.Target.IsValid(EntityManager))
            return false;

        var here = _transform.GetMapCoordinates(user);
        var target = _transform.ToMapCoordinates(args.Target);
        delta = target.Position - here.Position;
        var length = delta.LengthSquared();
        return target.MapId == here.MapId && float.IsFinite(length) && length > 0.0001f;
    }

    private void OnDash(Entity<MibosiKanaboComponent> ent, ref MibosiDashEvent args)
    {
        var user = args.Performer;
        if (!TryAim(ent.Owner, args, out var delta) || !_blocker.CanMove(user))
            return;

        var direction = Vector2.Normalize(delta);
        var distance = Math.Min(delta.Length(), ent.Comp.DashRange);
        _throwing.TryThrow(user, direction * distance, ent.Comp.DashSpeed,
            pushbackRatio: 0, recoil: false, animated: false, playSound: false, doSpin: false);
        if (!HasComp<ThrownItemComponent>(user))
            return;

        // A running Oni must land at the same point as a stationary one.
        _physics.SetLinearVelocity(user, direction * ent.Comp.DashSpeed);
        var dash = EnsureComp<MibosiDashComponent>(user);
        dash.Weapon = ent.Owner;
        dash.Direction = direction;
        dash.Cancelled = false;
        args.Handled = true;
    }

    private void OnHit(Entity<MibosiDashComponent> ent, ref ThrowDoHitEvent args)
    {
        // End the throw on the next tick. Changing fixtures inside a collision is unsafe.
        _physics.SetLinearVelocity(ent.Owner, Vector2.Zero);
        args.Component.LandTime = _timing.CurTime;
        Dirty(ent.Owner, args.Component);
    }

    private void OnRethrown(Entity<MibosiDashComponent> ent, ref ThrownEvent args)
    {
        // A different throw replaced the dash. Its landing must not trigger our impact.
        RemComp<MibosiDashComponent>(ent.Owner);
    }

    private void OnStop(Entity<MibosiDashComponent> ent, ref StopThrowEvent args)
    {
        var (user, dash) = ent;
        RemComp<MibosiDashComponent>(user);
        _physics.SetLinearVelocity(user, Vector2.Zero);
        if (dash.Cancelled || !TryComp(dash.Weapon, out MibosiKanaboComponent? kanabo) ||
            !CanStrike(user, dash.Weapon))
            return;

        Strike((dash.Weapon, kanabo), user, dash.Direction, slam: true);
    }

    private void OnSweep(Entity<MibosiKanaboComponent> ent, ref MibosiSweepEvent args)
    {
        if (!TryAim(ent.Owner, args, out var delta))
            return;

        Strike(ent, args.Performer, Vector2.Normalize(delta), slam: false);
        args.Handled = true;
    }

    private void Strike(Entity<MibosiKanaboComponent> weapon, EntityUid user, Vector2 direction, bool slam)
    {
        if (!TryComp(weapon.Owner, out MeleeWeaponComponent? melee))
            return;

        var comp = weapon.Comp;
        var origin = _transform.GetMapCoordinates(user);
        var local = (-_transform.GetWorldRotation(Transform(user).ParentUid)).RotateVec(direction);
        _melee.DoLunge(user, weapon.Owner, comp.SweepAngle, local, slam ? melee.Animation : melee.WideAnimation, predicted: false);
        _audio.PlayPvs(melee.HitSound, Transform(user).Coordinates);

        // GetDamage includes the grip, species and active rage modifiers once.
        var damage = _melee.GetDamage(weapon.Owner, user, melee);
        if (slam)
        {
            damage *= comp.DashDamageMultiplier;
            Spawn(Shockwave, origin);
            Spawn(Embers, origin);
            _camera.KickCamera(user, -direction * 0.25f);
        }

        const CollisionGroup walls = CollisionGroup.Impassable | CollisionGroup.InteractImpassable | CollisionGroup.HighImpassable;
        var minDot = Math.Cos(comp.SweepAngle.Theta / 2);
        foreach (var (uid, mob) in _lookup.GetEntitiesInRange<MobStateComponent>(origin, comp.Radius, LookupFlags.Uncontained))
        {
            if (uid == user || TerminatingOrDeleted(uid) || _mobs.IsDead(uid, mob))
                continue;

            var delta = _transform.GetWorldPosition(uid) - origin.Position;
            var outward = delta.LengthSquared() > 0.0001f ? Vector2.Normalize(delta) : direction;
            if (!slam && Vector2.Dot(direction, outward) < minDot)
                continue;

            if (!_interaction.InRangeUnobstructed(origin, uid, comp.Radius, walls) ||
                !_blocker.CanAttack(user, uid, (weapon.Owner, melee)))
                continue;

            if (slam)
            {
                _camera.KickCamera(uid, outward * 0.32f);
            }
            else
            {
                _concussion.Concuss(uid, 0.75f, comp.ConcussionDuration, comp.ConcussionDuration, comp.Ringing, blur: true);
                _throwing.TryThrow(uid, outward * comp.ThrowDistance, 10f, user,
                    pushbackRatio: 0, recoil: false, compensateFriction: true, doSpin: false);
            }

            _damage.TryChangeDamage(uid, new DamageSpecifier(damage), origin: user, tool: weapon.Owner);
        }
    }
}
