using Content.Shared._Mono.Company;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Turrets;

[RegisterComponent]
[Access(typeof(SharedTurretIffSystem))]
public sealed partial class TurretIffComponent : Component
{
    [DataField]
    public EntityUid? Ship;

    [DataField]
    public ProtoId<CompanyPrototype>? Company;

    [DataField]
    public float HostileDelayMultiplier = 2f;
}
