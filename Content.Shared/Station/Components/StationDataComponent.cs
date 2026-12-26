using Robust.Shared.GameStates;
using Content.Shared._SCM.Planets; // SCM

namespace Content.Shared.Station.Components;

/// <summary>
/// Stores core information about a station, namely its config and associated grids.
/// All station entities will have this component.
/// </summary>
[RegisterComponent, NetworkedComponent, Access(typeof(SharedStationSystem), typeof(Content.Shared._SCM.Performance.DeletedRefStateSystem))] // SCM
public sealed partial class StationDataComponent : Component
{
    /// <summary>
    /// The game map prototype, if any, associated with this station.
    /// </summary>
    [DataField]
    public StationConfig? StationConfig;

    /// <summary>
    /// List of all grids this station is part of.
    /// </summary>
    [DataField] // SCM
    public HashSet<EntityUid> Grids = new();

    // SCM: reverse index for the server. The floor masks are replicated once, on their map grids.
    public Dictionary<EntityUid, SCMCityStationArea>? CityFloors;
}
