using Content.Shared._SCM.Movement; // SCM
using Content.Shared._SCM.Mibosi; // SCM
using Content.Shared.Actions;
using Content.Shared._CE.ZLevels.Flight; // SCM
using Content.Shared._CE.ZLevels.Core.Components; // Mono/CE: planet (z-level map) detection
using Content.Shared._WG.Planets; // WOLFGATE(Planets)
using Content.Shared._WG.Planets.Jetpack; // WOLFGATE(Planets)
using Content.Shared._EE.CCVar; // EE
using Content.Shared.Gravity;
using Content.Shared.Input; // Mono/CE
using Content.Shared.Interaction.Events;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Popups;
using Robust.Shared.Configuration; // EE
using Robust.Shared.Containers;
using Robust.Shared.Input; // Mono/CE
using Robust.Shared.Input.Binding; // Mono/CE
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player; // Mono/CE
using Robust.Shared.Serialization;
using Content.Shared.Clothing;
using JetBrains.Annotations; // Mono

namespace Content.Shared.Movement.Systems;

public abstract partial class SharedJetpackSystem : EntitySystem
{
    [Dependency] private MovementSpeedModifierSystem _movementSpeedModifier = default!;
    [Dependency] private CEZJetpackFlightSystem _scmZFlight = default!; // SCM
    [Dependency] protected SharedAppearanceSystem Appearance = default!;
    [Dependency] protected SharedContainerSystem Container = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedActionsSystem _actions = default!; // SCM
    [Dependency] private ActionContainerSystem _actionContainer = default!;
    [Dependency] private IConfigurationManager _config = default!; // EE
    [Dependency] private SharedGravitySystem _gravity = default!; // Mono
    [Dependency] private WGAtmosphericJetpackSystem _wgAtmosphericJetpack = default!; // WOLFGATE(Planets)

    public override void Initialize()
    {
        base.Initialize();
        UpdatesBefore.Add(typeof(SharedPhysicsSystem)); // SCM: select the movement mode before the mover runs.
        SubscribeLocalEvent<JetpackComponent, GetItemActionsEvent>(OnJetpackGetAction);
        SubscribeLocalEvent<JetpackComponent, DroppedEvent>(OnJetpackDropped);
        SubscribeLocalEvent<JetpackComponent, ToggleJetpackEvent>(OnJetpackToggle);

        SubscribeLocalEvent<JetpackUserComponent, RefreshWeightlessModifiersEvent>(OnJetpackUserWeightlessMovement);
        SubscribeLocalEvent<JetpackUserComponent, CanWeightlessMoveEvent>(OnJetpackUserCanWeightless);
        SubscribeLocalEvent<JetpackUserComponent, IsWeightlessEvent>(OnJetpackUserIsWeightless); // Mono/CE
        SubscribeLocalEvent<JetpackUserComponent, MagbootsToggledEvent>(OnJetpackUserMagbootsToggled); // Mono
        SubscribeLocalEvent<JetpackUserComponent, EntParentChangedMessage>(OnJetpackUserEntParentChanged);
        SubscribeLocalEvent<JetpackComponent, EntGotInsertedIntoContainerMessage>(OnJetpackMoved);

        SubscribeLocalEvent<JetpackComponent, MapInitEvent>(OnMapInit);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ShuttleAscend, new JetpackVerticalCmdHandler(this, ascend: true))
            .Bind(ContentKeyFunctions.ShuttleDescend, new JetpackVerticalCmdHandler(this, ascend: false))
            .Register<SharedJetpackSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<SharedJetpackSystem>();
    }

    private void SetJetpackVerticalInput(EntityUid user, bool ascend, bool held)
    {
        if (!TryComp<JetpackUserComponent>(user, out var jetpackUser))
            return;

        if (ascend)
        {
            if (jetpackUser.AscendHeld == held)
                return;
            jetpackUser.AscendHeld = held;
        }
        else
        {
            if (jetpackUser.DescendHeld == held)
                return;
            jetpackUser.DescendHeld = held;
        }

        Dirty(user, jetpackUser); // Server networks the held state to the client for prediction.
        _scmZFlight.WakeForInput(user); // SCM: after idling on a floor there may be no XY move to wake us.
    }

    private sealed class JetpackVerticalCmdHandler : InputCmdHandler
    {
        private readonly SharedJetpackSystem _system;
        private readonly bool _ascend;

        public JetpackVerticalCmdHandler(SharedJetpackSystem system, bool ascend)
        {
            _system = system;
            _ascend = ascend;
        }

        public override bool HandleCmdMessage(IEntityManager entManager, ICommonSession? session, IFullInputCmdMessage message)
        {
            if (session?.AttachedEntity is { } user)
                _system.SetJetpackVerticalInput(user, _ascend, message.State == BoundKeyState.Down);

            return false;
        }
    }

    private void OnJetpackUserWeightlessMovement(Entity<JetpackUserComponent> ent, ref RefreshWeightlessModifiersEvent args)
    {
        // Yes this bulldozes the values but primarily for backwards compat atm.
        args.WeightlessAcceleration = ent.Comp.WeightlessAcceleration;
        args.WeightlessModifier = ent.Comp.WeightlessModifier;
        args.WeightlessFriction = ent.Comp.WeightlessFriction;
        args.WeightlessFrictionNoInput = ent.Comp.WeightlessFrictionNoInput;
    }

    private void OnMapInit(EntityUid uid, JetpackComponent component, MapInitEvent args)
    {
        _actionContainer.EnsureAction(uid, ref component.ToggleActionEntity, component.ToggleAction);
        Dirty(uid, component);
    }

    private void OnJetpackDropped(EntityUid uid, JetpackComponent component, DroppedEvent args)
    {
        SetEnabled(uid, component, false, args.User);
    }

    private void OnJetpackMoved(Entity<JetpackComponent> ent, ref EntGotInsertedIntoContainerMessage args)
    {
        if (args.Container.Owner != ent.Comp.JetpackUser ||
            HasComp<MibosiItemComponent>(ent.Owner) && args.Container.ID != "outerClothing") // SCM
            SetEnabled(ent, ent.Comp, false, ent.Comp.JetpackUser);
    }

    private void OnJetpackUserCanWeightless(EntityUid uid, JetpackUserComponent component, ref CanWeightlessMoveEvent args)
    {
        args.CanMove = true;
    }

    /// <summary>
    /// An active jetpack makes its wearer weightless, so it drifts (weightless movement) instead
    /// of walking as if on solid ground — the actual "cancel gravity on your own" behaviour, and
    /// it works in planet gravity too since it doesn't care what the grid does.
    /// </summary>
    private void OnJetpackUserIsWeightless(Entity<JetpackUserComponent> ent, ref IsWeightlessEvent args)
    {
        if (args.Handled)
            return;

        args.IsWeightless = true;
        args.Handled = true;
    }

    private void OnJetpackUserEntParentChanged(EntityUid uid, JetpackUserComponent component, ref EntParentChangedMessage args)
    {
        // SCM-start
        if (TryComp<JetpackComponent>(component.Jetpack, out var pack) && !UserNotParented(uid, pack))
            SetEnabled(component.Jetpack, pack, false, uid);
        // SCM-end
    }

    private void SetupUser(EntityUid user, EntityUid jetpackUid, JetpackComponent component)
    {
        EnsureComp<JetpackUserComponent>(user, out var userComp);

        if (TryComp<PhysicsComponent>(user, out var physics))
            _physics.SetBodyStatus(user, physics, BodyStatus.InAir);

        userComp.Jetpack = jetpackUid;
        userComp.WeightlessAcceleration = component.Acceleration;
        userComp.WeightlessModifier = component.WeightlessModifier;
        userComp.WeightlessFriction = component.Friction;
        userComp.WeightlessFrictionNoInput = component.Friction;
        _movementSpeedModifier.RefreshWeightlessModifiers(user);
        _gravity.RefreshWeightless(user); // Mono/CE: recompute the weightless cache now the IsWeightless hook applies.
    }

    private void RemoveUser(EntityUid uid) // SCM
    {
        if (!RemComp<JetpackUserComponent>(uid))
            return;

        if (TryComp<PhysicsComponent>(uid, out var physics))
            _physics.SetBodyStatus(uid, physics, BodyStatus.OnGround);

        _movementSpeedModifier.RefreshWeightlessModifiers(uid);
        // Mono/CE: the JetpackUserComponent (and its IsWeightless hook) is gone now, so recompute
        // the weightless cache — otherwise it stays stuck true and the wearer floats on planet
        // gravity after turning the jetpack off.
        _gravity.RefreshWeightless(uid);
    }

    private void OnJetpackToggle(EntityUid uid, JetpackComponent component, ToggleJetpackEvent args)
    {
        if (args.Handled)
            return;

        // An atmospheric pack has its own reasons: no air to burn, too much gravity or an empty tank.
        if (!IsEnabled(uid) && TryComp<WGAtmosphericJetpackComponent>(uid, out var wgAtmospheric)
            && _wgAtmosphericJetpack.GetRefusal((uid, wgAtmospheric), args.Performer) is { } wgRefusal)
        {
            _popup.PopupClient(Loc.GetString(wgRefusal), uid, args.Performer);
            return;
        }
        // WOLFGATE END

        // SCM-start: gas packs can be armed in gravity but cannot fly in planetary air.
        var enabled = IsEnabled(uid);
        if (!enabled && !HasComp<WGAtmosphericJetpackComponent>(uid) && WgInAtmosphere(args.Performer))
        {
            _popup.PopupClient(Loc.GetString("wg-jetpack-atmosphere"), uid, args.Performer);
            return;
        }

        SetEnabled(uid, component, !enabled, args.Performer);
        args.Handled = enabled != IsEnabled(uid);
        // SCM-end
    }

    private void OnJetpackGetAction(EntityUid uid, JetpackComponent component, GetItemActionsEvent args)
    {
        args.AddAction(ref component.ToggleActionEntity, component.ToggleAction);
    }

    // SCM-start
    private bool IsEnabled(EntityUid uid) => Comp<JetpackComponent>(uid).JetpackUser != null;

    public void SetEnabled(EntityUid uid, JetpackComponent component, bool enabled, EntityUid? user = null)
    {
        if (IsEnabled(uid) == enabled)
            return;

        if (enabled)
        {
            if (!Container.TryGetContainingContainer((uid, null, null), out var container) ||
                user != null && user != container.Owner)
                return;

            var wearer = container.Owner;
            if (HasComp<JetpackUserComponent>(wearer) || !UserNotParented(wearer, component) ||
                !CanEnable(uid, wearer, component))
                return;

            if (TryComp<ArmedJetpackComponent>(wearer, out var previous) &&
                TryComp<JetpackComponent>(previous.Jetpack, out var oldPack))
                SetEnabled(previous.Jetpack, oldPack, false, wearer);

            var armed = EnsureComp<ArmedJetpackComponent>(wearer);
            armed.Jetpack = uid;
            Dirty(wearer, armed);
            component.JetpackUser = wearer;
            SetThrust(uid, component, wearer, CanThrust(uid, wearer));
        }
        else if (component.JetpackUser is { } current)
        {
            SetThrust(uid, component, current, false);
            RemComp<ArmedJetpackComponent>(current);
            component.JetpackUser = null;
        }

        _actions.SetToggled(component.ToggleActionEntity, enabled);
        Dirty(uid, component);
    }

    private bool CanThrust(EntityUid pack, EntityUid wearer)
    {
        var grid = Transform(wearer).GridUid;
        if (!CanEnableOnGrid(grid))
            return false;

        if (HasComp<WGAtmosphericJetpackComponent>(pack))
            return true;

        // The active pack itself overrides IsWeightless, so check the environment first.
        return !WgInAtmosphere(wearer) &&
               (_config.GetCVar(EECCVars.JetpackEnableAnywhere) ||
                !_gravity.EntityGridOrMapHaveGravity(wearer) && IsWeightlessOrPlanet(wearer));
    }

    protected void UpdateThrust(EntityUid wearer, ArmedJetpackComponent armed, bool prediction)
    {
        var uid = armed.Jetpack;
        if (!TryComp<JetpackComponent>(uid, out var pack) || pack.JetpackUser != wearer)
        {
            // Missing client state can just be a PVS change.
            if (prediction)
                return;

            if (TryComp<JetpackUserComponent>(wearer, out var user) && user.Jetpack == uid)
                RemoveUser(wearer);
            RemComp<ArmedJetpackComponent>(wearer);
            return;
        }

        // Only predict suspension/resumption of an already armed pack. The server
        // validates the tank on resumption, just as it does on initial activation.
        var thrust = CanThrust(uid, wearer);
        if (!UserNotParented(wearer, pack) ||
            !prediction && thrust && !HasComp<ActiveJetpackComponent>(uid) && !CanEnable(uid, wearer, pack))
        {
            SetEnabled(uid, pack, false, wearer);
            return;
        }

        SetThrust(uid, pack, wearer, thrust);
    }

    private void SetThrust(EntityUid uid, JetpackComponent pack, EntityUid wearer, bool thrust)
    {
        if (HasComp<ActiveJetpackComponent>(uid) == thrust)
            return;

        if (thrust)
        {
            SetupUser(wearer, uid, pack);
            EnsureComp<ActiveJetpackComponent>(uid);
        }
        else
        {
            RemoveUser(wearer);
            RemComp<ActiveJetpackComponent>(uid);
            pack.IsZMoving = false;
        }

        Appearance.SetData(uid, JetpackVisuals.Enabled, thrust);
    }
    // SCM-end

    public bool IsUserFlying(EntityUid uid)
    {
        return HasComp<JetpackUserComponent>(uid);
    }

    private bool CanEnableOnGrid(EntityUid? gridUid)
    {
        // SCM-start: grids without a gravity component also support zero-g flight.
        return gridUid == null
            || _config.GetCVar(EECCVars.JetpackEnableAnywhere)
            || IsPlanet(gridUid)
            || _config.GetCVar(EECCVars.JetpackEnableInNoGravity)
            && (!TryComp<GravityComponent>(gridUid, out var comp) || !comp.Enabled);
        // SCM-end
    }

    // politely ignore that you can't fly with gravity on planets
    private bool IsPlanet(EntityUid? gridUid)
    {
        return gridUid is { } grid && HasComp<CEZMapComponent>(Transform(grid).MapUid);
    }

    // True whenever the entity is on a z-level (planet) map, whether it's standing on a grid
    // there or directly on the open planet map — the latter has no GridUid, which is why the
    // grid-based IsPlanet isn't enough and we check the map itself. Stepping off a grid onto
    // the open planet map used to fail this and disable the jetpack mid-air.
    private bool OverPlanet(EntityUid user)
    {
        return TryComp(user, out TransformComponent? xform) && HasComp<CEZMapComponent>(xform.MapUid);
    }

    private bool IsWeightlessOrPlanet(EntityUid user)
    {
        return _gravity.IsWeightless(user) || OverPlanet(user);
    }

    // WOLFGATE(Planets) START: jetpacks fly on a planet's orbit layer but not in its atmosphere.
    /// <summary>
    /// Below a planet's orbit layer the air is too thick and the pull too strong for a jetpack. Orbit itself
    /// still flies, so a pack is what keeps somebody off a hull from falling, for as long as its tank lasts.
    /// </summary>
    private bool WgInAtmosphere(EntityUid user) // SCM
    {
        return TryComp(user, out TransformComponent? xform)
            && HasComp<WGPlanetLayerComponent>(xform.MapUid)
            && !HasComp<WGOrbitLayerComponent>(xform.MapUid);
    }

    // WOLFGATE END

    protected virtual bool CanEnable(EntityUid uid, EntityUid user, JetpackComponent component)
    {
        // SCM-start
        if (HasComp<MibosiItemComponent>(uid) &&
            (!MibosiSystem.IsOni(EntityManager, user) ||
             !Container.TryGetContainingContainer((uid, null, null), out var slot) || slot.ID != "outerClothing"))
            return false;

        return !TryComp<WGAtmosphericJetpackComponent>(uid, out var atmospheric) ||
               _wgAtmosphericJetpack.CanFly((uid, atmospheric), user);
        // SCM-end
    }

    // EE: check parent
    protected virtual bool UserNotParented(EntityUid? user, JetpackComponent component)
    {
        return !TryComp(user, out TransformComponent? xform)
            || xform.ParentUid == xform.GridUid
            || xform.ParentUid == xform.MapUid;
    }
    // End EE

    // Mono
    private void OnJetpackUserMagbootsToggled(EntityUid uid, JetpackUserComponent component, ref MagbootsToggledEvent args)
    {
        // SCM-start
        if (!args.State ||
            !TryComp<JetpackComponent>(component.Jetpack, out var jetpack) ||
            jetpack.JetpackUser != uid ||
            _gravity.IsWeightless(uid))
            return;
        // SCM-end

        _popup.PopupClient(Loc.GetString("jetpack-to-grid"), uid, uid);
        SetEnabled(component.Jetpack, jetpack, false, uid);
    }
    // End Mono
}

[Serializable, NetSerializable]
public enum JetpackVisuals : byte
{
    Enabled,
}
