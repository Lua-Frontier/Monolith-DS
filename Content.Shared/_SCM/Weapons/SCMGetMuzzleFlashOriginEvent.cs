using Robust.Shared.Map;

namespace Content.Shared._SCM.Weapons;

[ByRefEvent]
public record struct SCMGetMuzzleFlashOriginEvent(EntityCoordinates? Origin = null);
