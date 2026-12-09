namespace Content.Shared._Shitmed.Medical.Surgery;

/// <summary>
///     Raised on the step entity.
/// </summary>
[ByRefEvent]
public record struct SurgeryStepEvent(EntityUid User, EntityUid Body, EntityUid Part, List<EntityUid> Tools, EntityUid Surgery);

// LuaM-start
[ByRefEvent]
public record struct SurgeryStepPerformedEvent(EntityUid Body, EntityUid Part, EntityUid Step, bool Complete, bool Repeatable);

[ByRefEvent]
public record struct SurgeryStepFailedEvent(EntityUid Body, EntityUid Part);
// LuaM-end