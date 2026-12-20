// HEAVILY EDITED
// if wizden ever does something to this system we're FUCKED
// regards.

using System.Xml.Schema;
using Content.Shared._White;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Mobs.Systems; // LuaM
using Content.Shared.Movement.Events; // LuaM
using Content.Shared.Movement.Systems;
using Content.Shared.Stunnable; // LuaM
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Content.Shared.Rotation;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network; // LuaM
using Robust.Shared.Player; // LuaM
using Robust.Shared.Timing; // LuaM
using Robust.Shared.Physics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Random;
using Robust.Shared.Toolshed.Commands.Values;

namespace Content.Shared.Standing;

public sealed partial class StandingStateSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!; // WD EDIT
    [Dependency] private SharedBuckleSystem _buckle = default!; // WD EDIT
    [Dependency] private SharedTransformSystem _transform = default!; // Mono
    [Dependency] private IRobustRandom _random = default!; // Mono
    [Dependency] private MobStateSystem _mobState = default!; // LuaM
    [Dependency] private INetManager _net = default!; // LuaM
    // LuaM-start
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ISharedPlayerManager _player = default!;

    private static readonly TimeSpan LocalDownSoundCooldown = TimeSpan.FromSeconds(0.5);
    private TimeSpan _lastLocalDownSound;
    // LuaM-end

    // If StandingCollisionLayer value is ever changed to more than one layer, the logic needs to be edited.
    private const int StandingCollisionLayer = (int) CollisionGroup.MidImpassable;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<StandingStateComponent, AttemptMobCollideEvent>(OnMobCollide);
        SubscribeLocalEvent<StandingStateComponent, AttemptMobTargetCollideEvent>(OnMobTargetCollide);
        SubscribeLocalEvent<StandingStateComponent, PreventCollideEvent>(PreventCollide); // Mono
        SubscribeLocalEvent<StandingStateComponent, RefreshFrictionModifiersEvent>(OnRefreshFriction); // LuaM
        SubscribeLocalEvent<StandingStateComponent, TileFrictionEvent>(OnTileFriction); // LuaM
    }

    private void OnMobTargetCollide(Entity<StandingStateComponent> ent, ref AttemptMobTargetCollideEvent args)
    {
        if (!ent.Comp.Standing)
        {
            args.Cancelled = true;
        }
    }

    private void OnMobCollide(Entity<StandingStateComponent> ent, ref AttemptMobCollideEvent args)
    {
        if (!ent.Comp.Standing)
        {
            args.Cancelled = true;
        }
    }

    // LuaM-start: a body on the floor slides to a stop like in Nebula; knockdown keeps its own slide
    private bool SlidesWhileDown(Entity<StandingStateComponent> ent)
    {
        return ent.Comp.CurrentState != StandingState.Standing && !HasComp<KnockedDownComponent>(ent);
    }

    private void OnRefreshFriction(Entity<StandingStateComponent> ent, ref RefreshFrictionModifiersEvent args)
    {
        if (!SlidesWhileDown(ent))
            return;

        args.ModifyFriction(ent.Comp.DownFrictionMod);
        args.ModifyAcceleration(ent.Comp.DownFrictionMod);
    }

    private void OnTileFriction(Entity<StandingStateComponent> ent, ref TileFrictionEvent args)
    {
        if (SlidesWhileDown(ent))
            args.Modifier *= ent.Comp.DownFrictionMod;
    }
    // LuaM-end

    public bool IsDown(EntityUid uid, StandingStateComponent? standingState = null)
    {
        if (!Resolve(uid, ref standingState, false))
            return false;

        return standingState.CurrentState is StandingState.Lying or StandingState.GettingUp;
    }

    public bool Down(EntityUid uid,
        bool playSound = true,
        bool dropHeldItems = true,
        bool force = true,
        StandingStateComponent? standingState = null,
        AppearanceComponent? appearance = null,
        HandsComponent? hands = null)
    {
        // TODO: This should actually log missing comps...
        if (!Resolve(uid, ref standingState, false))
            return false;

        // Optional component.
        Resolve(uid, ref appearance, ref hands, false);

        if (standingState.CurrentState is StandingState.Lying or StandingState.GettingUp)
            return true;

        // This is just to avoid most callers doing this manually saving boilerplate
        // 99% of the time you'll want to drop items but in some scenarios (e.g. buckling) you don't want to.
        // We do this BEFORE downing because something like buckle may be blocking downing but we want to drop hand items anyway
        // and ultimately this is just to avoid boilerplate in Down callers + keep their behavior consistent.
        if (dropHeldItems && hands != null)
        {
            var ev = new DropHandItemsEvent();
            RaiseLocalEvent(uid, ref ev, false);
        }

        if (!force)
        {
            var msg = new DownAttemptEvent();
            RaiseLocalEvent(uid, msg, false);

            if (msg.Cancelled)
                return false;
        }

        standingState.CurrentState = StandingState.Lying;
        Dirty(uid, standingState);
        RaiseLocalEvent(uid, new DownedEvent(), false);

        // Seemed like the best place to put it
        _appearance.SetData(uid, RotationVisuals.RotationState, RotationState.Horizontal, appearance);

        // Change collision masks to allow going under certain entities like flaps and tables
        if (TryComp(uid, out FixturesComponent? fixtureComponent))
        {
            foreach (var (key, fixture) in fixtureComponent.Fixtures)
            {
                if ((fixture.CollisionMask & StandingCollisionLayer) == 0)
                    continue;

                standingState.ChangedFixtures.Add(key);
                _physics.SetCollisionMask(uid, key, fixture, fixture.CollisionMask & ~StandingCollisionLayer, manager: fixtureComponent);
            }
        }
        // check if component was just added or streamed to client
        // if true, no need to play sound - mob was down before player could seen that
        if (standingState.LifeStage <= ComponentLifeStage.Starting)
            return true;

        if (playSound)
            PlayDownSound(uid, standingState); // LuaM

        _movement.RefreshMovementSpeedModifiers(uid); // WD EDIT
        _movement.RefreshFrictionModifiers(uid); // LuaM
        _movement.RefreshWeightlessModifiers(uid); // Mono edit
        return true;
    }

    // LuaM-start
    // -- Сервер играет звук всем, кроме упавшего; упавший слышит его у себя сразу: при предсказании или когда падение пришло с сервера
    private void PlayDownSound(EntityUid uid, StandingStateComponent standingState)
    {
        if (_net.IsServer)
        {
            _audio.PlayPredicted(standingState.DownSound, uid, uid);
            return;
        }

        if (uid != _player.LocalEntity || !_timing.IsFirstTimePredicted)
            return;

        // -- Серверное состояние догоняет уже предсказанное падение и может вызвать Down ещё раз
        var now = _timing.RealTime;
        if (now - _lastLocalDownSound < LocalDownSoundCooldown)
            return;

        _lastLocalDownSound = now;
        _audio.PlayPredicted(standingState.DownSound, uid, uid);
    }
    // LuaM-end

    public bool Stand(EntityUid uid,
        StandingStateComponent? standingState = null,
        AppearanceComponent? appearance = null,
        bool force = false)
    {
        // TODO: This should actually log missing comps...
        if (!Resolve(uid, ref standingState, false))
            return false;
        // Optional component.
        Resolve(uid, ref appearance, false);

        if (standingState.CurrentState is StandingState.Standing)
            return true;

        if (TryComp(uid, out BuckleComponent? buckle) && buckle.Buckled && !_buckle.TryUnbuckle(uid, uid, buckleComp: buckle)) // WD EDIT
            return false;

        if (!force)
        {
            var msg = new StandAttemptEvent();
            RaiseLocalEvent(uid, msg, false);
            if (msg.Cancelled)
                return false;
        }

        standingState.CurrentState = StandingState.Standing;
        Dirty(uid, standingState);
        RaiseLocalEvent(uid, new StoodEvent(), false);

        _appearance.SetData(uid, RotationVisuals.RotationState, RotationState.Vertical, appearance);
        if (TryComp(uid, out FixturesComponent? fixtureComponent))
        {
            foreach (var key in standingState.ChangedFixtures)
            {
                if (fixtureComponent.Fixtures.TryGetValue(key, out var fixture))
                    _physics.SetCollisionMask(uid, key, fixture, fixture.CollisionMask | StandingCollisionLayer, fixtureComponent);
            }
        }
        standingState.ChangedFixtures.Clear();
        _movement.RefreshMovementSpeedModifiers(uid); // WD EDIT
        _movement.RefreshFrictionModifiers(uid); // LuaM
        _movement.RefreshWeightlessModifiers(uid); // Mono edit
        return true;
    }

    /// Mono Method: Crawling causes some projectiles based on rng to miss you.
    private void PreventCollide(Entity<StandingStateComponent> ent, ref PreventCollideEvent args)
    {
        if (args.Cancelled)
            return;

        // ONLY apply collision prevention logic to projectiles
        // This check must come FIRST to prevent non-projectiles from being affected
        if (!TryComp<ProjectileComponent>(args.OtherEntity, out var projectile))
            return;

        // Check distance between shooter and target, if too close, hit always.
        if (projectile.Shooter is { } shooter && _transform.InRange(shooter, ent.Owner, ent.Comp.HitRange))
            return;

        // LuaM-start: critical targets cannot dodge shots by lying down.
        if (ent.Comp.CurrentState != StandingState.Standing &&
            !_mobState.IsCritical(ent.Owner) &&
            _random.Prob(ent.Comp.LyingDodgeChance))
            args.Cancelled = true;
        // LuaM-end
    }
}

[ByRefEvent]
public record struct DropHandItemsEvent();

/// <summary>
/// Subscribe if you can potentially block a down attempt.
/// </summary>
public sealed class DownAttemptEvent : CancellableEntityEventArgs
{
}

/// <summary>
/// Subscribe if you can potentially block a stand attempt.
/// </summary>
public sealed class StandAttemptEvent : CancellableEntityEventArgs
{
}

/// <summary>
/// Raised when an entity becomes standing
/// </summary>
public sealed class StoodEvent : EntityEventArgs
{
}

/// <summary>
/// Raised when an entity is not standing
/// </summary>
public sealed class DownedEvent : EntityEventArgs
{
}

/// <summary>
/// Raised after an entity falls down.
/// </summary>
public sealed class FellDownEvent : EntityEventArgs
{
    public EntityUid Uid { get; }

    public FellDownEvent(EntityUid uid)
    {
        Uid = uid;
    }
}

/// <summary>
/// Raised on the entity being thrown due to the holder falling down.
/// </summary>
[ByRefEvent]
public record struct FellDownThrowAttemptEvent(EntityUid Thrower, bool Cancelled = false);


