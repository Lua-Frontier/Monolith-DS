using Robust.Shared.Map;

namespace Content.Shared._SCM.Weapons;

[ByRefEvent]
public record struct SCMGetShootOriginEvent(EntityUid Gun, EntityCoordinates Target, EntityCoordinates? Origin = null);
