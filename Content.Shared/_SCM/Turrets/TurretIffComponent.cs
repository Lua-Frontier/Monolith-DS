using Content.Shared._Mono.Company;
using Robust.Shared.Prototypes;

namespace Content.Shared._SCM.Turrets;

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
