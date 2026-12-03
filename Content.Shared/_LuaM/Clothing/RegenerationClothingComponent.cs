using Content.Shared.Actions;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Clothing;

/// <summary>
/// Worn clothing that heals its wearer for a while after they use its action.
/// The cooldown is the use delay of the action.
/// </summary>
[RegisterComponent]
public sealed partial class RegenerationClothingComponent : Component
{
    /// <summary>
    /// Damage healed over the whole <see cref="Duration"/>, split between all damage the wearer has in <see cref="Groups"/>.
    /// </summary>
    [DataField]
    public FixedPoint2 TotalHealing = 50;

    [DataField]
    public TimeSpan Duration = TimeSpan.FromSeconds(5);

    [DataField]
    public TimeSpan Interval = TimeSpan.FromSeconds(1);

    [DataField]
    public List<ProtoId<DamageGroupPrototype>> Groups = new() { "Brute", "Burn" };

    [DataField]
    public SoundSpecifier? ActivateSound = new SoundPathSpecifier("/Audio/Animals/space_dragon_roar.ogg", AudioParams.Default.WithVolume(-6f));

    [DataField]
    public LocId StartPopup = "regeneration-clothing-started";

    /// <summary>
    /// Who is being healed right now.
    /// </summary>
    [ViewVariables]
    public EntityUid? Wearer;

    [ViewVariables]
    public int TicksLeft;

    [ViewVariables]
    public TimeSpan NextTick;
}

public sealed partial class ActivateClothingRegenerationEvent : InstantActionEvent;
