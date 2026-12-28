using System.Numerics;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Audio;
using Robust.Shared.Map; // SCM
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server.Salvage.Expeditions;

/// <summary>
/// Designates this entity as holding a salvage expedition.
/// </summary>
[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class SalvageExpeditionComponent : SharedSalvageExpeditionComponent
{
    public SalvageMissionParams MissionParams = default!;

    /// <summary>
    /// Where the dungeon is located for initial announcement.
    /// </summary>
    [DataField("dungeonLocation")]
    public Vector2 DungeonLocation = Vector2.Zero;

    /// <summary>
    /// When the expeditions ends.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite), DataField("endTime", customTypeSerializer: typeof(TimeOffsetSerializer))]
    [AutoPausedField]
    public TimeSpan EndTime;

    /// <summary>
    /// Station whose mission this is.
    /// </summary>
    [DataField("station")]
    public EntityUid Station;

    // SCM-start
    [ViewVariables] public EntityUid Shuttle;
    [ViewVariables] public EntityUid? Basement;
    [ViewVariables] public EntityUid? Airspace;
    [ViewVariables] public EntityUid? Network;
    [ViewVariables] public EntityUid? BasementStream;
    [ViewVariables] public EntityUid? AirspaceStream;
    public readonly HashSet<EntityUid> TransitMaps = new();
    public readonly Dictionary<Vector2i, Tile> CoveredGround = new();
    public Vector2 LandingPosition;
    public Angle LandingRotation;
    public bool LandingMoving;
    [ViewVariables] public bool Generating;
    [ViewVariables] public bool Closing;
    [ViewVariables] public bool Aborted;
    [ViewVariables] public TimeSpan NextReturnAttempt;
    [ViewVariables] public TimeSpan SongLength;

    public bool ContainsMap(EntityUid surface, EntityUid? map)
    {
        return map is { } uid && (uid == surface || uid == Basement || uid == Airspace || TransitMaps.Contains(uid));
    }
    // SCM-end

    [ViewVariables] public bool Completed = false;

    /// <summary>
    /// Countdown audio stream.
    /// </summary>
    [DataField, AutoNetworkedField]
    public EntityUid? Stream = null;

    /// <summary>
    /// Sound that plays when the mission end is imminent.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite), DataField]
    public SoundSpecifier Sound = new SoundCollectionSpecifier("ExpeditionEnd")
    {
        Params = AudioParams.Default.WithVolume(-5),
    };

    /// <summary>
    /// Song selected on MapInit so we can predict the audio countdown properly.
    /// </summary>
    [DataField]
    public ResolvedSoundSpecifier SelectedSong;

    // Frontier: expedition difficulty and rewards
    /// <summary>
    /// The difficulty this mission had or, in the future, was selected.
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite), DataField("difficulty")]
    public DifficultyRating Difficulty;

    /// <summary>
    /// List of items to order on mission completion
    /// </summary>
    [ViewVariables(VVAccess.ReadWrite), DataField("rewards")]
    public List<EntProtoId> Rewards = default!;
    // End Frontier: expedition difficulty and rewards
}

// SCM-start
[RegisterComponent]
public sealed partial class SalvageExpeditionBasementComponent : Component
{
    [ViewVariables] public EntityUid Surface;
    public readonly HashSet<Vector2i> StairOpenings = new();
}

[RegisterComponent]
public sealed partial class SalvageExpeditionAirspaceComponent : Component
{
    [ViewVariables] public EntityUid Surface;
}
// SCM-end
