using System.Numerics;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._WG.Planets;

/// <summary>
/// Rides a hull through the hop into or out of orbit so its crew's clients draw the planet approach while it waits on the hold map.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause, UnsavedComponent]
public sealed partial class WGPlanetApproachComponent : Component
{
    [DataField, AutoNetworkedField]
    public ProtoId<StarSystemPrototype> System;

    /// <summary>The body's sector position, which is what picks it out of the system's planets.</summary>
    [DataField, AutoNetworkedField]
    public Vector2 PlanetPosition;

    /// <summary>The sector position of the hold map origin, at the centre of the lead hull.</summary> // LuaM
    [DataField, AutoNetworkedField]
    public Vector2 ShipPosition;

    // LuaM-start: the hold map resets the lead hull rotation to zero.
    [DataField, AutoNetworkedField]
    public Angle SectorRotation;

    public Vector2 SectorEye(Vector2 holdEye) => ShipPosition + SectorRotation.RotateVec(holdEye);
    // LuaM-end

    /// <summary>True on the way in, false on the way out.</summary>
    [DataField, AutoNetworkedField]
    public bool Arriving;

    /// <summary>The travel leg of the hop, which paces the animation; drawing spans the hull's whole stay on the hold map.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan Start;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan End;
}
