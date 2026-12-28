using Content.Shared.Chat.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Humanoid.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Chemistry;

[RegisterComponent]
public sealed partial class SCMAnimalMutationComponent : Component
{
    [DataField] public bool Feline;
    [DataField] public bool SpeechActive;
    [DataField] public string? Ears;
    [DataField] public string? Tail;
    public readonly Dictionary<string, SCMAnimalIntake> Intake = new();
    public TimeSpan Age;
    public TimeSpan NextCheck;
    public TimeSpan SpeechUntil;
    public TimeSpan TraitsUntil;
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

public sealed class SCMAnimalIntake
{
    public readonly Queue<(TimeSpan Expires, FixedPoint2 Amount)> Doses = new();
    public FixedPoint2 Total;
    public bool Warned;
}

/// <summary>Attached to the new body. PolymorphedEntityComponent retains the actual original body.</summary>
[RegisterComponent]
public sealed partial class SCMAnimalTransformationComponent : Component
{
    [DataField] public ProtoId<SpeciesPrototype> OriginalSpecies;
    [DataField] public bool Feline;
    [DataField] public bool AddedCleanupImmunity;
    [DataField] public string Ears = default!;
    [DataField] public string Tail = default!;
    [DataField] public string? Snout;
    public bool AntidoteNotified;
}
