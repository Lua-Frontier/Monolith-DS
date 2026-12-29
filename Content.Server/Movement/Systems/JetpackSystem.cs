using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server._Mono.Radar;
using Content.Shared._SCM.Clothing.ModsuitModules; // SCM
using Content.Shared._SCM.Movement; // SCM
using Content.Shared._CE.ZLevels.Core.Components; // SCM
using Content.Shared._WG.Planets.Jetpack; // WOLFGATE(Planets)
using Content.Shared.Atmos.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.Collections;
using Robust.Shared.Containers; // SCM
using Robust.Shared.Timing;

namespace Content.Server.Movement.Systems;

public sealed partial class JetpackSystem : SharedJetpackSystem
{
    [Dependency] private GasTankSystem _gasTank = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private EntityManager _entityManager = default!;

    public override void Initialize()
    {
        base.Initialize();

        // Subscribe to ActiveJetpackComponent events
        SubscribeLocalEvent<ActiveJetpackComponent, ComponentStartup>(OnJetpackActivated);
        SubscribeLocalEvent<ActiveJetpackComponent, ComponentShutdown>(OnJetpackDeactivated);
    }

    // SCM-start: modsuit propulsion belongs to the pack, but the removable module owns the gas.
    private EntityUid? FuelTank(EntityUid pack)
    {
        if (TryComp<ModsuitSocketsComponent>(pack, out var sockets) &&
            sockets.Sockets.TryGetValue("mod_jet", out var slot))
            return slot.Item;

        // A suit's propellant cylinder is separate from the wearer's breathing tank.
        if (Container.TryGetContainer(pack, "jetpack-fuel", out var fuel) && fuel is ContainerSlot cylinder)
            return cylinder.ContainedEntity;

        return pack;
    }
    // SCM-end

    protected override bool CanEnable(EntityUid uid, EntityUid user, JetpackComponent component)
    {
        // SCM-start
        if (TryComp<ModsuitControllerComponent>(uid, out var suit) && suit.ActiveWearer != user)
            return false;
        // SCM-end

        // WOLFGATE(Planets) START: an atmospheric pack burns welding fuel from a solution, not gas from a tank.
        if (HasComp<WGAtmosphericJetpackComponent>(uid)) // SCM
            return base.CanEnable(uid, user, component); // SCM
        // WOLFGATE END

        return base.CanEnable(uid, user, component) &&
               TryComp<GasTankComponent>(FuelTank(uid), out var gasTank) && // SCM
               !(gasTank.Air.TotalMoles < component.MoleUsage);
    }

    /// <summary>
    /// Adds radar blip to jetpacks when they are activated - Mono
    /// </summary>
    private void OnJetpackActivated(EntityUid uid, ActiveJetpackComponent component, ComponentStartup args)
    {
        if (TryComp<JetpackComponent>(uid, out var jetpack) && jetpack.DetectionRange > 0)
        {
            var blip = EnsureComp<RadarBlipComponent>(uid);
            blip.Config.Color = Color.Cyan;
            blip.Config.Bounds = new(-0.25f, -0.25f, 0.25f, 0.25f);
            blip.VisibleFromOtherGrids = true;
            blip.MaxDistance = jetpack.DetectionRange;
        }
    }

    /// <summary>
    /// Removes radar blip from jetpacks when they are deactivated - Mono
    /// </summary>
    private void OnJetpackDeactivated(EntityUid uid, ActiveJetpackComponent component, ref ComponentShutdown args) // SCM
    {
        RemComp<RadarBlipComponent>(uid);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        // SCM-start
        var armedQuery = EntityQueryEnumerator<ArmedJetpackComponent>();
        while (armedQuery.MoveNext(out var wearer, out var armed))
            UpdateThrust(wearer, armed, prediction: false);
        // SCM-end

        var toDisable = new ValueList<(EntityUid Uid, JetpackComponent Component)>();
        var query = EntityQueryEnumerator<ActiveJetpackComponent, JetpackComponent>(); // SCM

        while (query.MoveNext(out var uid, out var active, out var comp)) // SCM
        {
            if (_timing.CurTime < comp.NextGasUse || HasComp<WGAtmosphericJetpackComponent>(uid)) // SCM: atmospheric packs only burn solution.
                continue;

            // SCM-start
            if (FuelTank(uid) is not { } tankUid || !TryComp<GasTankComponent>(tankUid, out var gasTankComp))
            {
                if (HasComp<ModsuitControllerComponent>(uid) || Container.TryGetContainer(uid, "jetpack-fuel", out _))
                    toDisable.Add((uid, comp));
                continue;
            }
            // SCM-end

            var gasTank = (tankUid, gasTankComp); // SCM
            comp.NextGasUse = _timing.CurTime + TimeSpan.FromSeconds(active.EffectCooldown); // SCM
            // SCM-start: the flag is only updated on z-level maps and may stay set after leaving one
            var climbing = comp.IsZMoving && HasComp<CEZMapComponent>(Transform(uid).MapUid);
            var moleUsage = climbing ? (comp.MoleUsage * comp.UpwardsMultiplier) : comp.MoleUsage;
            // SCM-end
            var usedAir = _gasTank.RemoveAir(gasTank, moleUsage);

            if (usedAir == null)
                continue;

            var usedEnoughAir =
                MathHelper.CloseTo(usedAir.TotalMoles, moleUsage, moleUsage/100);

            if (!usedEnoughAir)
            {
                toDisable.Add((uid, comp));
            }

            _gasTank.UpdateUserInterface(gasTank);
        }

        foreach (var (uid, comp) in toDisable)
        {
            SetEnabled(uid, comp, false);
        }
    }
}
