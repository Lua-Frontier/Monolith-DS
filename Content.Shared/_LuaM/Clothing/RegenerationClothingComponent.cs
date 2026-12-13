using Content.Shared.Actions;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Clothing;

/// <summary>
/// Injects a reagent into the wearer when the action is used.
/// The cooldown is the use delay of the action.
/// </summary>
[RegisterComponent]
public sealed partial class RegenerationClothingComponent : Component
{
    [DataField(required: true)]
    public ProtoId<ReagentPrototype> Reagent;

    [DataField(required: true)]
    public FixedPoint2 Amount;

    [DataField]
    public SoundSpecifier? ActivateSound = new SoundPathSpecifier("/Audio/Animals/space_dragon_roar.ogg", AudioParams.Default.WithVolume(-6f));

    [DataField]
    public LocId StartPopup = "regeneration-clothing-started";
}

public sealed partial class ActivateClothingRegenerationEvent : InstantActionEvent;
