using System.Numerics;
using Robust.Shared.Audio;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Mibosi;

/// <summary>These actions stay on the weapon between wieldings, including their cooldowns.</summary>
[RegisterComponent]
public sealed partial class MibosiWeaponComponent : Component
{
    [DataField(required: true)]
    public List<EntProtoId> Actions = new();
}

[RegisterComponent]
public sealed partial class MibosiKanaboComponent : Component
{
    [DataField]
    public float Radius = 3f;

    [DataField]
    public float DashRange = 8f;

    [DataField]
    public float DashSpeed = 14f;

    [DataField]
    public float DashDamageMultiplier = 2.5f;

    [DataField]
    public Angle SweepAngle = Angle.FromDegrees(160);

    [DataField]
    public float ThrowDistance = 4f;

    [DataField]
    public TimeSpan ConcussionDuration = TimeSpan.FromSeconds(2);

    [DataField]
    public SoundSpecifier Ringing = new SoundPathSpecifier("/Audio/_SCM/Effects/concussion.ogg");
}

/// <summary>Only present on the performer during a kanabo dash.</summary>
[RegisterComponent, UnsavedComponent]
public sealed partial class MibosiDashComponent : Component
{
    public EntityUid Weapon;
    public Vector2 Direction;
    public bool Cancelled;
}
