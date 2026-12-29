using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Shared._SCM.Shipyard;

/// <summary>
/// Voucher tier of a vessel and the faction pool its tier limit is counted in.
/// </summary>
/// <param name="Faction">Company of the voucher, or its console type when it has none.</param>
/// <param name="Limit">Shared limit of the tier for the faction, 0 when the tier has none.</param>
/// <param name="Name">Separate named tier, counted apart from the numbered tier.</param>
public readonly record struct VesselTier(string Faction, int Tier, int Limit, string? Name = null)
{
    /// <summary>
    /// What the shipyard badge shows: T2, or the name of a separate tier.
    /// </summary>
    public string Label => Name != null ? Loc.GetString($"vessel-tier-{Name}") : $"T{Tier}";

    // SCM-start
    private bool HasProgression => Name == null && Faction is "TSF" or "PDV";
    public bool RequiresWar => HasProgression && Tier == 4;

    public int ActiveLimit(TimeSpan elapsed) =>
        HasProgression && Tier == 1 && elapsed < UnlockAt ? Math.Min(3, Limit) : Limit;

    public bool TimeLocked(TimeSpan elapsed) => Tier is 2 or 3 && HasProgression && elapsed < UnlockAt;

    public TimeSpan UnlockAt => !HasProgression ? TimeSpan.Zero : Tier switch
    {
        1 or 2 => TimeSpan.FromHours(1),
        3 => TimeSpan.FromMinutes(150),
        _ => TimeSpan.Zero,
    };
    // SCM-end
}

/// <summary>
/// Finds vessel tiers from the tiered ship vouchers and the shared tier limits from <see cref="VesselTierLimitsPrototype"/>.
/// </summary>
public sealed partial class VesselTierSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;

    private static readonly ProtoId<VesselTierLimitsPrototype> LimitsId = "Default";

    private Dictionary<ProtoId<VesselPrototype>, VesselTier>? _tiers;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<EntityPrototype>() || args.WasModified<VesselTierLimitsPrototype>())
            _tiers = null;
    }

    /// <summary>
    /// The lowest voucher tier among the tiered vouchers that buy this vessel.
    /// </summary>
    public bool TryGetTier(ProtoId<VesselPrototype> vessel, out VesselTier tier)
    {
        return GetTiers().TryGetValue(vessel, out tier);
    }

    /// <summary>
    /// Like <see cref="TryGetTier"/>, but only for vessels whose tier has a shared limit.
    /// </summary>
    public bool TryGetTierLimit(ProtoId<VesselPrototype> vessel, out VesselTier tier)
    {
        return TryGetTier(vessel, out tier) && tier.Limit > 0;
    }

    private Dictionary<ProtoId<VesselPrototype>, VesselTier> GetTiers()
    {
        if (_tiers != null)
            return _tiers;

        _tiers = new();
        _proto.TryIndex(LimitsId, out var limits);

        foreach (var entity in _proto.EnumeratePrototypes<EntityPrototype>())
        {
            if (entity.Abstract
                || !entity.TryComp<ShipyardVoucherComponent>(out var voucher, EntityManager.ComponentFactory)
                || voucher.Tier == null && voucher.TierName == null)
            {
                continue;
            }

            var tier = voucher.Tier ?? 0;
            var faction = string.IsNullOrEmpty(voucher.CompanyName) ? voucher.ConsoleType.ToString() : voucher.CompanyName;
            var limit = voucher.TierName is { } name
                ? limits?.Named.GetValueOrDefault(name) ?? 0
                : limits?.Limits.GetValueOrDefault(tier) ?? 0;

            foreach (var vessel in voucher.Vessels)
            {
                if (_tiers.TryGetValue(vessel, out var known) && known.Tier <= tier)
                    continue;

                _tiers[vessel] = new VesselTier(faction, tier, limit, voucher.TierName);
            }
        }

        return _tiers;
    }
}
