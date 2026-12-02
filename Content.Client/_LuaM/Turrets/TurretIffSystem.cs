using Content.Shared._LuaM.Turrets;

namespace Content.Client._LuaM.Turrets;

public sealed partial class TurretIffSystem : SharedTurretIffSystem
{
    public override bool IsFriendly(Entity<TurretIffComponent> ent, EntityUid target)
    {
        return false;
    }

    protected override void SetFiringEnabled(Entity<TurretIffComponent> ent, bool enabled)
    {
    }
}
