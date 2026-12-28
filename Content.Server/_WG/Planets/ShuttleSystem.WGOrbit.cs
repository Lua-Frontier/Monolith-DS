using Content.Server._WG.Planets.Hop;
using Content.Server.Salvage.Expeditions; // SCM
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.Planets;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleSystem
{
    /// <summary>True when FTL departure is refused: below orbit on a planet, mid-transit or mid-hop.</summary>
    // Checked from TrySetupFTL and FTLToDock, since the console's beacon and free-FTL paths skip CanFTLTo.
    public bool WgRefusesFtlDeparture(EntityUid shuttleUid)
        => WgRefusesFtlDeparture(shuttleUid, null); // SCM

    // SCM-start
    private bool WgRefusesFtlDeparture(EntityUid shuttleUid, EntityUid? returningFrom)
    {
        if (HasComp<WGPlanetHopComponent>(shuttleUid))
            return true;

        if (Transform(shuttleUid).MapUid is not { } mapUid)
            return returningFrom != null;

        // Only the mission timer can recall a shuttle, including one hovering between its own layers.
        if (returningFrom is { } surface)
            return !TryComp<SalvageExpeditionComponent>(surface, out var expedition) ||
                   expedition.Closing || !expedition.ContainsMap(surface, mapUid);

        if (HasComp<CEZTransitMapComponent>(mapUid) || IsExpeditionMap(mapUid))
            return true;
        // SCM-end

        return HasComp<WGPlanetLayerComponent>(mapUid) && !HasComp<WGOrbitLayerComponent>(mapUid);
    }

    // SCM-start
    internal bool IsExpeditionMap(EntityUid? map)
    {
        return HasComp<SalvageExpeditionComponent>(map) ||
               HasComp<SalvageExpeditionAirspaceComponent>(map) ||
               HasComp<SalvageExpeditionBasementComponent>(map) ||
               TryComp<CEZTransitMapComponent>(map, out var transit) && HasComp<SalvageExpeditionComponent>(transit.LowerMap);
    }
    // SCM-end
}
