using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Shuttles.WallStyle;

/// <summary>
/// Draws the walls, windows and blast doors of this grid in the style of a faction, including the ones built later.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class WallStyleComponent : Component
{
    [DataField(required: true), AutoNetworkedField]
    public ProtoId<WallStylePrototype> Style;
}
