using Content.Shared._LuaM.Shuttles.WallStyle;
using Content.Shared._Mono.Company;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.SprayPainter;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class AdminSprayPainterComponent : Component
{
    [DataField]
    public bool WholeGrid;

    /// <summary>Null clears the style on the selected scope.</summary>
    [DataField, AutoNetworkedField]
    public ProtoId<WallStylePrototype>? Style;

    public static Color? FactionColor(IPrototypeManager prototypes, string style)
    {
        // Use the main company palette even when several companies share a wall style.
        var company = style switch
        {
            "Colossus" => "Colonial",
            "ViperGroup" => "TheViperGroup",
            _ => style,
        };

        return prototypes.TryIndex<CompanyPrototype>(company, out var faction) ? faction.Color : null;
    }
}
