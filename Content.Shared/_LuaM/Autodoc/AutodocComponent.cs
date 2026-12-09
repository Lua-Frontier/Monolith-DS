using Content.Shared.DeviceLinking;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._LuaM.Autodoc;

[RegisterComponent, NetworkedComponent, Access(typeof(SharedAutodocSystem))]
[AutoGenerateComponentState]
public sealed partial class AutodocComponent : Component
{
    [DataField]
    public ProtoId<SinkPortPrototype> OperatingTablePort = "OperatingTableReceiver";

    [DataField, AutoNetworkedField]
    public EntityUid? OperatingTable;

    [DataField]
    public float TableSearchRange = 1.5f;

    [DataField, AutoNetworkedField]
    public List<AutodocProgram> Programs = new();

    [DataField, AutoNetworkedField]
    public bool RequireSleeping = true;

    [DataField]
    public string ItemSlot = "surgery_specific";

    [DataField]
    public TimeSpan UpdateDelay = TimeSpan.FromSeconds(0.5);

    [DataField]
    public int MaxPrograms = 16;

    [DataField]
    public int MaxProgramTitleLength = 20;

    [DataField]
    public int MaxProgramSteps = 16;
}

[RegisterComponent, NetworkedComponent, Access(typeof(SharedAutodocSystem))]
[AutoGenerateComponentPause]
public sealed partial class ActiveAutodocComponent : Component
{
    [DataField]
    public int CurrentProgram;

    [DataField]
    public int ProgramStep;

    [DataField]
    public bool Waiting;

    [DataField]
    public bool Final;

    [ViewVariables]
    public (EntityUid Body, EntityUid Part, EntProtoId Surgery)? CurrentSurgery;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    [AutoPausedField]
    public TimeSpan NextUpdate = TimeSpan.Zero;
}

[Serializable, NetSerializable]
public enum AutodocWireStatus : byte
{
    PowerIndicator,
    SafetyIndicator
}
