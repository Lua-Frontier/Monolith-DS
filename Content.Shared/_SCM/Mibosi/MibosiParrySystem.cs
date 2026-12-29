using System.Numerics;
using Content.Shared.Actions;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Item;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.GameStates;
using Robust.Shared.Network;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;
using Robust.Shared.Timing;

namespace Content.Shared._SCM.Mibosi;

[RegisterComponent, NetworkedComponent]
public sealed partial class MibosiKatanaComponent : Component;

public sealed partial class MibosiParryEvent : InstantActionEvent;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause, UnsavedComponent]
public sealed partial class MibosiGuardComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan EndTime;

    public EntityUid Katana;
}

// A second parry absorbs the returned shot, including a recursively traced beam.
[RegisterComponent, UnsavedComponent]
public sealed partial class MibosiDeflectedComponent : Component
{
    public EntityUid Defender;
}

[Serializable, NetSerializable]
public sealed class MibosiClashEvent(NetEntity user, Vector2 incoming, bool returned) : EntityEventArgs
{
    public readonly NetEntity User = user;
    public readonly Vector2 Incoming = incoming;
    public readonly bool Returned = returned;
}

public sealed partial class MibosiParrySystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedItemSystem _items = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private MobStateSystem _mobs = default!;
    [Dependency] private EntityQuery<MibosiGuardComponent> _guards = default!;

    public const float HalfAngle = MathF.PI / 3;
    private static readonly SoundSpecifier Clash = new SoundPathSpecifier("/Audio/Effects/clang.ogg");

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MibosiKatanaComponent, MibosiParryEvent>(OnParry);
        SubscribeLocalEvent<MibosiKatanaComponent, ItemUnwieldedEvent>(OnUnwield);
        SubscribeLocalEvent<MibosiGuardComponent, RefreshMovementSpeedModifiersEvent>(OnSpeed);
        SubscribeLocalEvent<MibosiGuardComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnParry(Entity<MibosiKatanaComponent> ent, ref MibosiParryEvent args)
    {
        var user = args.Performer;
        if (_net.IsClient || args.Handled || _guards.HasComp(user) || !CanGuard(user, ent.Owner))
            return;

        var guard = EnsureComp<MibosiGuardComponent>(user);
        guard.Katana = ent.Owner;
        _items.SetHeldPrefix(ent.Owner, "guard");
        guard.EndTime = _timing.CurTime + TimeSpan.FromSeconds(2);
        Dirty(user, guard);
        _movement.RefreshMovementSpeedModifiers(user);
        args.Handled = true;
    }

    private bool CanGuard(EntityUid user, EntityUid katana)
    {
        return _mobs.IsAlive(user) && MibosiSystem.IsOni(EntityManager, user) &&
               _hands.IsHolding(user, katana) &&
               TryComp<WieldableComponent>(katana, out var wieldable) && wieldable.Wielded;
    }

    private void OnUnwield(Entity<MibosiKatanaComponent> ent, ref ItemUnwieldedEvent args)
    {
        if (_net.IsServer && _guards.TryComp(args.User, out var guard) && guard.Katana == ent.Owner)
            RemComp<MibosiGuardComponent>(args.User);
    }

    private void OnSpeed(Entity<MibosiGuardComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ModifySpeed(0.5f);
    }

    private void OnShutdown(EntityUid uid, MibosiGuardComponent component, ref ComponentShutdown args) // SCM
    {
        if (_net.IsServer && !TerminatingOrDeleted(component.Katana) &&
            TryComp<WieldableComponent>(component.Katana, out var wield) && wield.Wielded)
            _items.SetHeldPrefix(component.Katana, wield.WieldedInhandPrefix);

        if (!TerminatingOrDeleted(uid))
            _movement.RefreshMovementSpeedModifiers(uid);
    }

    public override void Update(float frameTime)
    {
        if (_net.IsClient)
            return;

        var query = EntityQueryEnumerator<MibosiGuardComponent>();
        while (query.MoveNext(out var uid, out var guard))
        {
            if (_timing.CurTime >= guard.EndTime || !CanGuard(uid, guard.Katana))
                RemComp<MibosiGuardComponent>(uid);
        }
    }

    public bool Covers(EntityUid user, Vector2 incoming)
    {
        if (!_guards.TryComp(user, out var guard) || _timing.CurTime >= guard.EndTime ||
            (_net.IsServer && !CanGuard(user, guard.Katana)))
            return false;

        var facing = _transform.GetWorldRotation(user).ToWorldVec();
        var speed = incoming.Length();
        return speed > 0.0001f && Vector2.Dot(facing, -incoming) >= speed * MathF.Cos(HalfAngle);
    }

    // TriggerOnCollide can run on either side of the projectile collision handler.
    public bool IsParriedContact(EntityUid uid, EntityUid other)
    {
        if (!_guards.HasComp(other) || !TryComp(uid, out ProjectileComponent? projectile))
            return false;

        if (TryComp(uid, out MibosiDeflectedComponent? deflected) && deflected.Defender == other)
            return true;

        var velocity = projectile.RaycastResetVelocity ?? _physics.GetMapLinearVelocity(uid);
        return Covers(other, velocity - _physics.GetMapLinearVelocity(other));
    }

    public bool TryParryProjectile(Entity<ProjectileComponent, PhysicsComponent> ent, EntityUid user)
    {
        if (!_guards.HasComp(user))
            return false;

        var (uid, shot, body) = ent;
        if (TryComp(uid, out MibosiDeflectedComponent? deflected) && deflected.Defender == user)
            return true;

        var velocity = _physics.GetMapLinearVelocity(uid, body);
        var defenderVelocity = _physics.GetMapLinearVelocity(user);
        var incoming = (shot.RaycastResetVelocity ?? velocity) - defenderVelocity;
        if (!Covers(user, incoming))
            return false;

        if (_net.IsClient)
            return true;

        shot.RaycastResetVelocity = null;
        if (!ReturnShot(uid, user, incoming))
        {
            shot.ProjectileSpent = true;
            QueueDel(uid);
            return true;
        }

        var outgoing = AimAtSource(uid, shot.Shooter ?? shot.Weapon, incoming) * incoming.Length();
        _physics.SetLinearVelocity(uid, body.LinearVelocity + outgoing + defenderVelocity - velocity, body: body);
        _transform.SetWorldRotation(uid, outgoing.ToWorldAngle() + shot.Angle);
        shot.Shooter = user;
        shot.Weapon = user;
        shot.IgnoreShooter = true;
        Dirty(uid, shot);
        return true;
    }

    public void ParryHitscan(EntityUid beam, EntityUid user, in HitscanTraceEvent args)
    {
        if (_net.IsClient || !ReturnShot(beam, user, args.ShotDirection))
            return;

        var source = args.Shooter ?? args.Gun;
        var reflected = new HitscanTraceEvent
        {
            Gun = args.Gun,
            Shooter = user,
            Target = source,
            FromCoordinates = Transform(user).Coordinates,
            ShotDirection = AimAtSource(user, source, args.ShotDirection),
        };
        RaiseLocalEvent(beam, ref reflected);
    }

    private bool ReturnShot(EntityUid shot, EntityUid user, Vector2 incoming)
    {
        var returned = !HasComp<MibosiDeflectedComponent>(shot) && _random.Prob(0.5f);
        EnsureComp<MibosiDeflectedComponent>(shot).Defender = user;
        _audio.PlayPvs(Clash, user, AudioParams.Default.WithVariation(0.08f).WithVolume(-4));
        RaiseNetworkEvent(new MibosiClashEvent(GetNetEntity(user), Vector2.Normalize(incoming), returned),
            Filter.Pvs(user, entityManager: EntityManager));
        return returned;
    }

    private Vector2 AimAtSource(EntityUid origin, EntityUid? source, Vector2 incoming)
    {
        if (TryComp(source, out TransformComponent? target) && target.MapID == Transform(origin).MapID)
        {
            var delta = _transform.GetWorldPosition(target) - _transform.GetWorldPosition(origin);
            if (delta.LengthSquared() > 0.0001f)
                return Vector2.Normalize(delta);
        }

        return -Vector2.Normalize(incoming);
    }
}
