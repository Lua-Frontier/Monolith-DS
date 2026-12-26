namespace Content.Server._SCM.Atmos;

[RegisterComponent]
public sealed partial class AirAlarmModeStampComponent : Component
{
    public uint Tick;

    public string Origin = string.Empty;

    public uint Sequence;
}
