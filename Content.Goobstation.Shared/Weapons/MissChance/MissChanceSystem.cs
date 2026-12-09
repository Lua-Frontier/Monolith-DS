// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Mobs.Components;
using Robust.Shared.Network;
using Robust.Shared.Physics.Events;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Content.Shared._LuaM.Rng; // LuaM

namespace Content.Goobstation.Shared.Weapons.MissChance;

public sealed partial class MissChanceSystem : EntitySystem
{
    [Dependency] private INetManager _netManager = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MissChanceComponent, PreventCollideEvent>(PreventCollide);
    }

    private void PreventCollide(Entity<MissChanceComponent> ent, ref PreventCollideEvent args)
    {
        // This piece of goidacode guarantees synchronized random
        var random = new Random((int) _timing.CurTick.Value + (int) GetNetEntity(ent));

        if (args.Cancelled
        || !HasComp<MobStateComponent>(args.OtherEntity)
        || !SeededRandom.Prob(random, ent.Comp.Chance)) // LuaM
            return;

        args.Cancelled = true;
    }

    public void ApplyMissChance(EntityUid? ent, float chance)
    {
        // GunShotEvent goes nuts with ammo uids on client so we tell it to stfu
        if (_netManager.IsClient || ent is not { } uid || TerminatingOrDeleted(uid)) // LuaM
            return;

        var missComp = EnsureComp<MissChanceComponent>(uid); // LuaM
        missComp.Chance = chance;
    }
}
