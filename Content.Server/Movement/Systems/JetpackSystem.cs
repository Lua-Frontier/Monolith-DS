using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server._Mono.Radar;
using Content.Shared._LuaM.Clothing.ModsuitModules; // LuaM
using Content.Shared._LuaM.Movement; // LuaM
using Content.Shared._CE.ZLevels.Core.Components; // LuaM
using Content.Shared._WG.Planets.Jetpack; // WOLFGATE(Planets)
using Content.Shared.Atmos.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Shared.Collections;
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

    // LuaM-start: modsuit propulsion belongs to the pack, but the removable module owns the gas.
    private EntityUid? FuelTank(EntityUid pack)
    {
        if (TryComp<ModsuitSocketsComponent>(pack, out var sockets) &&
            sockets.Sockets.TryGetValue("mod_jet", out var slot))
            return slot.Item;

        return pack;
    }
    // LuaM-end

    protected override bool CanEnable(EntityUid uid, EntityUid user, JetpackComponent component)
    {
        // LuaM-start
        if (TryComp<ModsuitControllerComponent>(uid, out var suit) && suit.ActiveWearer != user)
            return false;
        // LuaM-end

        // WOLFGATE(Planets) START: an atmospheric pack burns welding fuel from a solution, not gas from a tank.
        if (HasComp<WGAtmosphericJetpackComponent>(uid)) // LuaM
            return base.CanEnable(uid, user, component); // LuaM
        // WOLFGATE END

        return base.CanEnable(uid, user, component) &&
               TryComp<GasTankComponent>(FuelTank(uid), out var gasTank) && // LuaM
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
    private void OnJetpackDeactivated(EntityUid uid, ActiveJetpackComponent component, ComponentShutdown args)
    {
        RemComp<RadarBlipComponent>(uid);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        // LuaM-start
        var armedQuery = EntityQueryEnumerator<ArmedJetpackComponent>();
        while (armedQuery.MoveNext(out var wearer, out var armed))
            UpdateThrust(wearer, armed, prediction: false);
        // LuaM-end

        var toDisable = new ValueList<(EntityUid Uid, JetpackComponent Component)>();
        var query = EntityQueryEnumerator<ActiveJetpackComponent, JetpackComponent>(); // LuaM

        while (query.MoveNext(out var uid, out var active, out var comp)) // LuaM
        {
            if (_timing.CurTime < comp.NextGasUse || HasComp<WGAtmosphericJetpackComponent>(uid)) // LuaM: atmospheric packs only burn solution.
                continue;

            // LuaM-start
            if (FuelTank(uid) is not { } tankUid || !TryComp<GasTankComponent>(tankUid, out var gasTankComp))
            {
                if (HasComp<ModsuitControllerComponent>(uid))
                    toDisable.Add((uid, comp));
                continue;
            }
            // LuaM-end

            var gasTank = (tankUid, gasTankComp); // LuaM
            comp.NextGasUse = _timing.CurTime + TimeSpan.FromSeconds(active.EffectCooldown); // LuaM
            // LuaM-start: the flag is only updated on z-level maps and may stay set after leaving one
            var climbing = comp.IsZMoving && HasComp<CEZMapComponent>(Transform(uid).MapUid);
            var moleUsage = climbing ? (comp.MoleUsage * comp.UpwardsMultiplier) : comp.MoleUsage;
            // LuaM-end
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
