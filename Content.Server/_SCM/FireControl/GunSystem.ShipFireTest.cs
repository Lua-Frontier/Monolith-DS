using Content.Shared.Weapons.Ranged.Components;

namespace Content.Server.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    /// <summary>
    /// Fills an ammo provider back up, so a ship under the fire test never runs dry.
    /// </summary>
    public void SCMRefillBallistic(Entity<BallisticAmmoProviderComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false) || ent.Comp.Proto == null || ent.Comp.InfiniteUnspawned)
            return;

        var missing = Math.Max(0, ent.Comp.Capacity - ent.Comp.Container.ContainedEntities.Count);
        if (ent.Comp.UnspawnedCount >= missing)
            return;

        ent.Comp.UnspawnedCount = missing;
        DirtyField(ent, ent.Comp, nameof(BallisticAmmoProviderComponent.UnspawnedCount));
    }
}
