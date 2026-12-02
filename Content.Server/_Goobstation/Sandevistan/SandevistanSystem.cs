using Content.Shared._Goobstation.Sandevistan;
using Content.Shared._Goobstation.Wizard.Projectiles;
using Content.Shared._LuaM.Sandevistan; // LuaM
using Content.Shared.Damage; // LuaM
using Content.Server._LuaM.Cyberware; // LuaM
using Content.Shared.Projectiles; // LuaM
using Content.Shared.Standing; // LuaM
using Content.Shared.Stunnable; // LuaM
using Robust.Shared.Random; // LuaM
using Content.Shared.Abilities;
using Content.Shared.Actions;
using Content.Shared.Mobs;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Timing;

namespace Content.Server._Goobstation.Sandevistan;

public sealed partial class SandevistanSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private MovementSpeedModifierSystem _speed = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private DamageableSystem _damageable = default!; // LuaM
    [Dependency] private IRobustRandom _random = default!; // LuaM
    [Dependency] private StandingStateSystem _standing = default!; // LuaM

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SandevistanUserComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<SandevistanUserComponent, ToggleSandevistanEvent>(OnToggle);
        SubscribeLocalEvent<SandevistanUserComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
        SubscribeLocalEvent<SandevistanUserComponent, MeleeAttackEvent>(OnMeleeAttack);
        SubscribeLocalEvent<SandevistanUserComponent, MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<SandevistanUserComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<SandevistanUserComponent, CyberpsychosisUseImplantsEvent>(OnPsychosisUse); // LuaM
        SubscribeLocalEvent<SandevistanUserComponent, ProjectileReflectAttemptEvent>(OnProjectileDodge); // LuaM
    }

    // LuaM-start: a running Sandevistan dodges some of the projectiles, they fly on through the user
    private void OnProjectileDodge(Entity<SandevistanUserComponent> ent, ref ProjectileReflectAttemptEvent args)
    {
        if (args.Cancelled
            || ent.Comp.Active == null
            || ent.Comp.ProjectileDodgeChance <= 0f
            || HasComp<KnockedDownComponent>(ent)
            || HasComp<StunnedComponent>(ent)
            || _standing.IsDown(ent))
        {
            return;
        }

        // A dodged projectile makes the user its shooter, so a repeated check of the same projectile is not rolled again
        if (args.Component.Shooter != ent.Owner && !_random.Prob(ent.Comp.ProjectileDodgeChance))
            return;

        args.Cancelled = true;
    }
    // LuaM-end

    // LuaM-start: the psycho starts the sandevistan once it is recharged, but never turns it off
    private void OnPsychosisUse(Entity<SandevistanUserComponent> ent, ref CyberpsychosisUseImplantsEvent args)
    {
        if (ent.Comp.Active != null)
            return;

        if (ent.Comp.RechargeAt != null)
        {
            if (ent.Comp.RechargeAt > _timing.CurTime)
                return;

            ent.Comp.RechargeAt = null;
        }

        Activate(ent);
    }
    // LuaM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<SandevistanUserComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            // Recharge has completed.
            if (comp.RechargeAt != null
                && _timing.CurTime >= comp.RechargeAt)
            {
                comp.RechargeAt = null;
            }

            // Nothing else needs to be updated while inactive.
            if (comp.Active == null)
                continue;

            // LuaM start: no automatic shutdown, the user takes damage after the safe running time
            if (comp.HeavyOverloadDamage != null
                && comp.HeavyOverloadWarning is { } heavyWarning
                && !comp.HeavyOverloadWarned
                && _timing.CurTime >= comp.ActivatedAt + comp.HeavyOverloadAfter - comp.OverloadWarningTime)
            {
                comp.HeavyOverloadWarned = true;
                _popup.PopupEntity(Loc.GetString(heavyWarning), uid, uid, PopupType.LargeCaution);
                _audio.PlayEntity(comp.OverloadWarningSound, uid, uid);
            }

            if (comp.OverloadWarnings // LuaM
                && !comp.PreOverloadWarned
                && comp.OverloadAt != null
                && _timing.CurTime >= comp.OverloadAt - comp.OverloadWarningTime)
            {
                comp.PreOverloadWarned = true;
                var left = Math.Max(1, (int) Math.Ceiling((comp.OverloadAt.Value - _timing.CurTime).TotalSeconds));
                _popup.PopupEntity(Loc.GetString("sandevistan-overload-soon", ("time", left)), uid, uid, PopupType.LargeCaution);
                _audio.PlayEntity(comp.OverloadWarningSound, uid, uid);
            }

            if (comp.OverloadAt != null
                && _timing.CurTime >= comp.OverloadAt)
            {
                if (!comp.OverloadWarned && comp.OverloadWarnings) // LuaM: && comp.OverloadWarnings
                {
                    comp.OverloadWarned = true;
                    _popup.PopupEntity(Loc.GetString("sandevistan-overload"), uid, uid, PopupType.LargeCaution);
                    _audio.PlayEntity(comp.OverloadWarningSound, uid, uid);
                    SetGlitch(uid, comp.OverloadGlitchIntensity);
                }

                if (_timing.CurTime >= comp.NextOverloadDamage)
                {
                    comp.NextOverloadDamage = _timing.CurTime + comp.OverloadInterval;
                    // LuaM: heavier damage after running for a while, if the implant has it
                    var damage = comp.HeavyOverloadDamage != null && _timing.CurTime >= comp.ActivatedAt + comp.HeavyOverloadAfter
                        ? comp.HeavyOverloadDamage
                        : comp.OverloadDamage;
                    _damageable.TryChangeDamage(uid, damage, ignoreResistances: true, interruptsDoAfters: false, canSever: false);

                    // The damage may have put the user into crit, which shuts the Sandevistan down.
                    if (comp.Active == null)
                        continue;
                }
            }
            // LuaM end

            // Update visual trail.
            if (comp.Trail != null)
            {
                comp.Trail.Color = Color.FromHsv(new System.Numerics.Vector4(comp.ColorAccumulator % 100f / 100f, 1, 1, 1));
                comp.ColorAccumulator++;
                Dirty(uid, comp.Trail);
            }
        }
    }

    private void OnStartup(Entity<SandevistanUserComponent> ent, ref ComponentStartup args)
    {
        ent.Comp.ActionUid = _actions.AddAction(ent, ent.Comp.ActionProto);
    }

    private void OnToggle(Entity<SandevistanUserComponent> ent, ref ToggleSandevistanEvent args)
    {
        args.Handled = true;

        // Currently active: turn it off.
        if (ent.Comp.Active != null)
        {
            _audio.Stop(ent.Comp.RunningSound);
            _audio.PlayEntity(ent.Comp.EndSound, ent, ent);
            Disable(ent, ent.Comp);
            return;
        }

        // Still recharging.
        if (ent.Comp.RechargeAt != null)
        {
            var remaining =
                ent.Comp.RechargeAt.Value - _timing.CurTime;

            if (remaining > TimeSpan.Zero)
            {
                _popup.PopupEntity(Loc.GetString("sandevistan-recharging",("time", Math.Ceiling(remaining.TotalSeconds))), ent, ent, PopupType.MediumCaution);
                return;
            }

            // Recharge has completed.
            ent.Comp.RechargeAt = null;
        }

        Activate(ent);
    }

    private void Activate(Entity<SandevistanUserComponent> ent)
    {
        ent.Comp.Active =
            EnsureComp<ActiveSandevistanUserComponent>(ent);

        // LuaM start
        ent.Comp.ActivatedAt = _timing.CurTime;
        ent.Comp.HeavyOverloadWarned = false;
        ent.Comp.OverloadAt = _timing.CurTime + ent.Comp.SafeDuration;
        ent.Comp.NextOverloadDamage = ent.Comp.OverloadAt.Value + ent.Comp.OverloadInterval;
        ent.Comp.OverloadWarned = false;
        ent.Comp.PreOverloadWarned = false;
        if (ent.Comp.BlockGuns)
            EnsureComp<SandevistanGunBlockComponent>(ent);
        SetGlitch(ent, ent.Comp.GlitchIntensity);
        // LuaM end

        _speed.RefreshMovementSpeedModifiers(ent);

        // Add trail.
        if (!HasComp<TrailComponent>(ent))
        {
            var trail = AddComp<TrailComponent>(ent);

            trail.RenderedEntity = ent;
            trail.LerpTime = 0.1f;
            trail.LerpDelay = TimeSpan.FromSeconds(4);
            trail.Lifetime = 10;
            trail.Frequency = 0.07f;
            trail.AlphaLerpAmount = 0.2f;
            trail.MaxParticleAmount = 25;

            ent.Comp.Trail = trail;
        }

        // Add dog vision.
        if (!HasComp<DogVisionComponent>(ent))
            ent.Comp.Overlay = AddComp<DogVisionComponent>(ent);

        // Play activation sound.
        var audio = _audio.PlayEntity(
            ent.Comp.StartSound,
            ent,
            ent);

        if (audio.HasValue)
            ent.Comp.RunningSound = audio.Value.Entity;
    }

    private void OnRefreshSpeed(Entity<SandevistanUserComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.Active == null)
            return;

        args.ModifySpeed( ent.Comp.MovementSpeedModifier, ent.Comp.MovementSpeedModifier);
    }

    private void OnMeleeAttack(Entity<SandevistanUserComponent> ent, ref MeleeAttackEvent args)
    {
        if (ent.Comp.Active == null
            || !TryComp<MeleeWeaponComponent>(args.Weapon, out var weapon))
        {
            return;
        }

        var rate = weapon.NextAttack - _timing.CurTime;

        // weapon.AttackRate breaks things when multiple systems
        // modify NextAttack.
        weapon.NextAttack -=
            rate - rate / ent.Comp.AttackSpeedModifier;
    }

    private void OnMobStateChanged(Entity<SandevistanUserComponent> ent, ref MobStateChangedEvent args)
    {
        // A mob state change immediately shuts down
        // an active Sandevistan.
        if (ent.Comp.Active != null)
            Disable(ent, ent.Comp);
    }

    private void OnShutdown( Entity<SandevistanUserComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Active != null)
            Disable(ent, ent.Comp);
        Del(ent.Comp.ActionUid);
    }

    private void Disable( Entity<SandevistanUserComponent> ent)
    {
        Disable(ent.Owner, ent.Comp);
    }

    private void Disable(EntityUid uid, SandevistanUserComponent comp)
    {
        if (comp.Active == null)
            return;

        RemComp<ActiveSandevistanUserComponent>(uid);

        comp.Active = null;
        comp.OverloadAt = null; // LuaM: DisableAt > OverloadAt
        RemComp<SandevistanGunBlockComponent>(uid); // LuaM
        RemComp<SandevistanGlitchComponent>(uid); // LuaM
        comp.ColorAccumulator = 0;
        _audio.Stop(comp.RunningSound);
        comp.RunningSound = null;
        _speed.RefreshMovementSpeedModifiers(uid);
        // Start recharge when the Sandevistan shuts down.
        comp.RechargeAt = _timing.CurTime + comp.RechargeDuration;

        // Remove dog vision.
        if (comp.Overlay != null)
        {
            RemComp<DogVisionComponent>(uid);
            comp.Overlay = null;
        }

        // Remove trail.
        if (comp.Trail != null)
        {
            RemComp<TrailComponent>(uid);
            comp.Trail = null;
        }
    }

    // LuaM start
    /// <summary>
    /// Shows the glitch screen effect to the user with the given strength.
    /// </summary>
    private void SetGlitch(EntityUid uid, float intensity)
    {
        var glitch = EnsureComp<SandevistanGlitchComponent>(uid);
        if (glitch.Intensity.Equals(intensity))
            return;

        glitch.Intensity = intensity;
        Dirty(uid, glitch);
    }
    // LuaM end
}
