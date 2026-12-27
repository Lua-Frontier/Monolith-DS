using Content.Shared.Chat.Prototypes;
using Content.Shared.Humanoid.Markings;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Chemistry;

[RegisterComponent]
public sealed partial class SCMAnimalMutationComponent : Component
{
    [DataField] public bool Feline;
    [DataField] public bool PermanentSpeech;
    [DataField] public bool PermanentTraits;
    [DataField] public bool Traits;
    [DataField] public bool Ready;
    [DataField] public bool BlockSpeech;
    [DataField] public bool BlockTraits;
    [DataField] public ProtoId<EmoteSoundsPrototype>? OriginalVoice;
    [DataField] public List<Marking> OriginalEars = new();
    [DataField] public List<Marking> OriginalTail = new();
    [DataField] public List<ProtoId<EmotePrototype>> AddedEmotes = new();
}
