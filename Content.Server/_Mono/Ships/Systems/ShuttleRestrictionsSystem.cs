using Content.Server._Mono.GameRule.Systems;
using Content.Server.Power.Components;
using Content.Server.Shuttles.Components;
using Content.Server._NF.Shipyard;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Prototypes; // Lua
using Content.Shared._LuaM.Shipyard; // LuaM
using Robust.Shared.Prototypes; // Lua
using Robust.Shared.Timing;

namespace Content.Server._Mono.Ships.Systems;

/// <summary>
/// This handles shuttles with a limit.
/// </summary>
public sealed partial class ShuttleRestrictionsSystem : EntitySystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private ShuttleDeedSystem _shuttleDeed = default!;
    [Dependency] private HyperwarRuleSystem _hyperwar = default!;
    [Dependency] private IPrototypeManager _proto = default!; // Lua
    [Dependency] private VesselTierSystem _vesselTier = default!; // LuaM

    private TimeSpan _lastUpdate = TimeSpan.Zero;
    private readonly TimeSpan _interval = TimeSpan.FromMinutes(1);

    private const double PoweredInactivityThreshold = 0.5;

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<AttemptShipyardShuttlePurchaseEvent>(OnAttemptShuttlePurchase);
        SubscribeLocalEvent<VesselComponent, ShipyardShuttlePurchaseEvent>(OnShuttlePurchase);
    }

    private void OnShuttlePurchase(Entity<VesselComponent> ent, ref ShipyardShuttlePurchaseEvent args)
    {
        EnsureComp<ShipActivityComponent>(ent);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<VesselComponent>();

        if (_lastUpdate + _interval > _gameTiming.CurTime)
            return;

        _lastUpdate = _gameTiming.CurTime;

        while (query.MoveNext(out var uid, out _))
        {
            var inactivity = EnsureComp<ShipActivityComponent>(uid);

            if (inactivity.LastChecked + inactivity.CheckInterval > _gameTiming.CurTime)
                continue;

            inactivity.LastChecked = _gameTiming.CurTime;

            var isActive = IsActive(uid);

            if (isActive && inactivity.TimesInactive > 0)
                inactivity.TimesInactive = 0;

            if (!isActive)
                inactivity.TimesInactive++;

            inactivity.InactiveLastCheck = !isActive;

            if (!isActive && inactivity.GetMinutesInactive() >= inactivity.InactiveThresholdMinutes)
                inactivity.InactivePastThreshold = true;

            Dirty(uid, inactivity);
        }
    }

    private void OnAttemptShuttlePurchase(ref AttemptShipyardShuttlePurchaseEvent ev)
    {
        if (_hyperwar.HyperwarActive && _gameTiming.CurTime < ev.Vessel.HyperwarTimelock)
        {
            ev.CancelReason = "shipyard-console-timelock";
            ev.Cancel();

            return;
        }

        // LuaM-start: tiered vessels share one limit per tier and faction instead of a limit each
        if (!_hyperwar.HyperwarActive && _vesselTier.TryGetTierLimit(ev.Vessel.ID, out var tier))
        {
            var tierCount = 0;
            var tierQuery = EntityQueryEnumerator<VesselComponent>();
            while (tierQuery.MoveNext(out var uid, out var targetVessel))
            {
                if (!_vesselTier.TryGetTierLimit(targetVessel.VesselId, out var otherTier) || otherTier != tier)
                    continue;

                if (!IsCountedForLimit(uid))
                    continue;

                tierCount++;
            }

            if (tierCount >= tier.Limit)
            {
                ev.CancelReason = "shipyard-console-tier-limited";
                ev.Cancel();
            }

            return;
        }
        // LuaM-end

        var limitActive = _hyperwar.HyperwarActive ? ev.Vessel.HyperwarLimitActive : ev.Vessel.LimitActive;

        var query = EntityQueryEnumerator<VesselComponent>();
        var shuttleCount = 0;

        if (limitActive < 0) // LuaM
            return;

        while (query.MoveNext(out var uid, out var targetVessel))
        {
            if (targetVessel.VesselId != ev.Vessel.ID)
                continue;

            // InactiveShipComponent isn't like a tag, it's more like ApcPowerReceiver. You need to check if it's inactive.
            // if (!TryComp<ShipActivityComponent>(uid, out var inactivity) || inactivity.InactivePastThreshold) // LuaM
            if (!IsCountedForLimit(uid)) // LuaM
                continue;

            shuttleCount++;
        }

        if (shuttleCount >= limitActive)
        {
            ev.CancelReason = "shipyard-console-limited";
            ev.Cancel();
        }
    }

    // Lua start
    /// <summary>
    /// Whether the hyperwar limits are currently used instead of the regular ones.
    /// </summary>
    public bool HyperwarLimitsActive => _hyperwar.HyperwarActive;

    /// <summary>
    /// Counts active shuttles of every limited vessel type, the same way purchases are checked.
    /// </summary>
    public Dictionary<ProtoId<VesselPrototype>, int> GetLimitedVesselCounts()
    {
        var limited = new Dictionary<ProtoId<VesselPrototype>, int>();
        var query = EntityQueryEnumerator<VesselComponent>();

        while (query.MoveNext(out var uid, out var vessel))
        {
            if (!_proto.TryIndex<VesselPrototype>(vessel.VesselId, out var proto))
                continue;

            var limitActive = _hyperwar.HyperwarActive ? proto.HyperwarLimitActive : proto.LimitActive;
            var tierLimited = !_hyperwar.HyperwarActive && _vesselTier.TryGetTierLimit(vessel.VesselId, out _); // LuaM
            if (limitActive < 0 && !tierLimited) // LuaM: && !tierLimited
                continue;

            // if (!TryComp<ShipActivityComponent>(uid, out var inactivity) || inactivity.InactivePastThreshold) // LuaM
            if (!IsCountedForLimit(uid)) // LuaM
                continue;

            limited[vessel.VesselId] = limited.GetValueOrDefault(vessel.VesselId) + 1;
        }

        return limited;
    }
    // Lua end

    // LuaM-start
    /// <summary>
    /// Whether a shuttle takes a place in the vessel limits. A shuttle that was not checked for activity yet
    /// (bought less than a minute ago) is active.
    /// </summary>
    private bool IsCountedForLimit(EntityUid uid)
    {
        return !TryComp<ShipActivityComponent>(uid, out var inactivity) || !inactivity.InactivePastThreshold;
    }
    // LuaM-end

    private bool IsActive(Entity<VesselComponent?> vessel)
    {
        var consoles = new HashSet<Entity<ShuttleConsoleComponent>>();
        _lookup.GetGridEntities(vessel.Owner, consoles);

        var totalPowerEntities = 0;
        var powered = 0;

        // If the deed has no owner or the ship has no consoles, it's inactive.
        if (!_shuttleDeed.HasOwner(vessel.Owner)
            || consoles.Count == 0)
            return false;

        foreach (var ent in consoles)
        {
            if (!TryComp<ApcPowerReceiverComponent>(ent, out var powerReceiver))
                continue;

            if (powerReceiver.Powered) // should be powered even if not switched on.
                powered++;

            totalPowerEntities++;
        }

        var percentage = totalPowerEntities != 0 && powered != 0 ? (double) powered / totalPowerEntities : 0; // LuaM

        if (percentage >= PoweredInactivityThreshold)
            return true;

        return false;
    }
}
