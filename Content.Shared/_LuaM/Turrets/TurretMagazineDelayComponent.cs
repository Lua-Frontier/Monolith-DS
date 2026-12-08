using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Turrets;

[RegisterComponent]
[Access(typeof(TurretMagazineDelaySystem))]
public sealed partial class TurretMagazineDelayComponent : Component
{
    [DataField]
    public string Slot = "gun_magazine";

    [DataField]
    public TimeSpan Delay = TimeSpan.FromSeconds(3);
}

[Serializable, NetSerializable]
public sealed partial class TurretMagazineDoAfterEvent : SimpleDoAfterEvent;
