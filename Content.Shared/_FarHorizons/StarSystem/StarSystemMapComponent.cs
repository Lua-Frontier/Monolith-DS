using Content.Shared._FarHorizons.StarSystem.Helpers;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._FarHorizons.StarSystem;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class StarSystemMapComponent : Component
{
    [DataField, ViewVariables, AutoNetworkedField] public ProtoId<StarSystemPrototype>? System;
    [DataField, ViewVariables, AutoNetworkedField] public ProtoId<StarTypePrototype>? Star; // LuaM: round's star type, replaces the system's own
    [ViewVariables] public PlanetarySystem? StarSystem;
}
