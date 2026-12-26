namespace Content.Shared._Shitmed.Medical.Surgery;

public enum StepInvalidReason
{
    None,
    MissingSkills,
    NeedsOperatingTable,
    Armor,
    MissingTool,
    // SCM-start
    SurgeryInvalid,
    StepUnavailable,
    ToolCancelled,
    DoAfterFailed,
    // SCM-end
}