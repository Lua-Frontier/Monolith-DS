/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared._SCM.Vehicles.Components;
using Content.Shared.Actions;
using Content.Shared.Buckle; // SCM
using Content.Shared.Throwing; // SCM
using Robust.Shared.Network; // SCM
using Content.Shared.Damage;
using Content.Shared.Examine;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Timing;

namespace Content.Shared._SCM.Vehicles;

public sealed partial class VehicleFeaturesSystem : EntitySystem
{
    // SCM-start
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private ThrowingSystem _throwing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private DamageableSystem _damage = default!;
    // SCM-end
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private HardpointSystem _hardpoints = default!;
    [Dependency] private GridVehicleMoverSystem _mover = default!;
    [Dependency] private VehicleEngineSystem _engine = default!; // SCM
    [Dependency] private VehicleSeatsSystem _seats = default!; // SCM
    [Dependency] private SharedPointLightSystem _light = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VehicleSoundComponent, VehicleHornActionEvent>(OnHorn);
        SubscribeLocalEvent<VehicleOverchargeComponent, VehicleOverchargeActionEvent>(OnOvercharge);
        SubscribeLocalEvent<VehicleSpotlightComponent, VehicleSpotlightActionEvent>(OnSpotlight);
        SubscribeLocalEvent<VehicleSpotlightComponent, VehicleSeatsChangedEvent>(OnSpotlightSeatsChanged);
        SubscribeLocalEvent<VehicleSpotlightComponent, MapInitEvent>(OnSpotlightMapInit);
        SubscribeLocalEvent<VehicleSpotlightComponent, HardpointsChangedEvent>(OnSpotlightHardpointsChanged);
        // SCM-start: eject before destruction clears the strap.
        SubscribeLocalEvent<VehicleIntegrityComponent, DamageChangedEvent>(OnDamageChanged,
            before: [typeof(Content.Shared.Destructible.SharedDestructibleSystem)]);
        // SCM-end
        SubscribeLocalEvent<VehicleIntegrityComponent, VehicleCanMoveEvent>(OnIntegrityCanMove);
        SubscribeLocalEvent<VehicleIntegrityComponent, ExaminedEvent>(OnIntegrityExamined);
    }

    private void OnHorn(Entity<VehicleSoundComponent> ent, ref VehicleHornActionEvent args)
    {
        if (args.Handled || ent.Comp.HornSound == null)
            return;

        args.Handled = true;
        _audio.PlayPredicted(ent.Comp.HornSound, ent, args.Performer);
    }

    private void OnOvercharge(Entity<VehicleOverchargeComponent> ent, ref VehicleOverchargeActionEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;
        ent.Comp.ActiveUntil = _timing.CurTime + ent.Comp.Duration;
        Dirty(ent);
    }

    private void OnSpotlight(Entity<VehicleSpotlightComponent> ent, ref VehicleSpotlightActionEvent args)
    {
        if (args.Handled)
            return;

        args.Handled = true;
        ent.Comp.Enabled = !ent.Comp.Enabled;
        Dirty(ent);

        UpdateSpotlightLight(ent);
        _light.SetEnabled(ent, ent.Comp.Enabled);
        _actions.SetToggled(args.Action, ent.Comp.Enabled);
        // SCM-start
        var sound = ent.Comp.Enabled ? ent.Comp.TurnOnSound : ent.Comp.TurnOffSound;
        _seats.MarkCabinSound(ent, _audio.PlayPredicted(sound, ent, args.Performer)?.Entity);
        // SCM-end
    }

    // -- Радиус фар берётся из компонента и обвеса: прожектор на крыше расширяет свет сразу, а не после переключения
    private void UpdateSpotlightLight(Entity<VehicleSpotlightComponent> ent)
    {
        _light.SetRadius(ent, ent.Comp.Radius * _hardpoints.GetSpotlightMultiplier(ent));
        _light.SetEnergy(ent, ent.Comp.Energy);
    }

    private void OnSpotlightMapInit(Entity<VehicleSpotlightComponent> ent, ref MapInitEvent args)
    {
        UpdateSpotlightLight(ent);
    }

    private void OnSpotlightHardpointsChanged(Entity<VehicleSpotlightComponent> ent, ref HardpointsChangedEvent args)
    {
        UpdateSpotlightLight(ent);
    }

    private void OnSpotlightSeatsChanged(Entity<VehicleSpotlightComponent> ent, ref VehicleSeatsChangedEvent args)
    {
        if (!args.Seated || args.Role != VehicleSeatRole.Driver)
            return;

        foreach (var (action, comp) in _actions.GetActions(args.Occupant))
        {
            if (comp.Container == ent.Owner && comp is InstantActionComponent { Event: VehicleSpotlightActionEvent })
                _actions.SetToggled(action, ent.Comp.Enabled);
        }
    }

    private void OnDamageChanged(Entity<VehicleIntegrityComponent> ent, ref DamageChangedEvent args)
    {
        var damage = args.Damageable.TotalDamage.Float();
        var wrecked = damage >= ent.Comp.MaxIntegrity;
        // SCM-start
        if (TryComp<VehicleSeatsComponent>(ent, out var seats) && seats.FlightControls)
        {
            _appearance.SetData(ent, VehicleVisuals.DamageStage, Math.Clamp((int)(damage * 4 / ent.Comp.MaxIntegrity), 0, 4));
            if (_net.IsServer && !wrecked && args.DamageIncreased && args.DamageDelta != null && seats.Driver is { } driver)
                _damage.TryChangeDamage(driver, args.DamageDelta * 0.1f, origin: ent.Owner);
        }
        else
            _appearance.SetData(ent, VehicleVisuals.Damaged, damage >= ent.Comp.MaxIntegrity * 0.5f);
        // SCM-end

        if (wrecked == ent.Comp.Wrecked)
            return;

        ent.Comp.Wrecked = wrecked;
        Dirty(ent);

        // SCM-start
        if (wrecked)
        {
            _mover.Stop(ent);
            _engine.Stall(ent);
            if (_net.IsServer && ent.Comp.EjectionDistance > 0 && seats?.Driver is { } pilot)
            {
                _buckle.Unbuckle(pilot, null);
                _throwing.TryThrow(pilot, _transform.GetWorldRotation(ent.Owner).ToWorldVec() * ent.Comp.EjectionDistance,
                    8f, doSpin: false);
            }
        }
        else
            _engine.TryStart(ent);
        // SCM-end
    }

    private void OnIntegrityCanMove(Entity<VehicleIntegrityComponent> ent, ref VehicleCanMoveEvent args)
    {
        if (ent.Comp.Wrecked)
            args.Cancelled = true;
    }

    private void OnIntegrityExamined(Entity<VehicleIntegrityComponent> ent, ref ExaminedEvent args)
    {
        if (!TryComp<DamageableComponent>(ent, out var damageable) || ent.Comp.MaxIntegrity <= 0f)
            return;

        var percent = (int) MathF.Round(Math.Clamp(1f - damageable.TotalDamage.Float() / ent.Comp.MaxIntegrity, 0f, 1f) * 100f);
        args.PushMarkup(Loc.GetString(ent.Comp.Wrecked ? "scm-vehicle-examine-wrecked" : "scm-vehicle-examine-integrity", ("percent", percent)));
    }
}
