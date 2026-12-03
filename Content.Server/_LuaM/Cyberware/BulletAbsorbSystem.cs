using Content.Shared._LuaM.Cyberware;
using Content.Shared.Damage;
using Content.Shared.Inventory;
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Reflect;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Cyberware;

/// <summary>
/// Lets armor fully absorb one bullet every so often.
/// </summary>
public sealed partial class BulletAbsorbSystem : EntitySystem
{
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BulletAbsorbComponent, DamageModifyEvent>(OnDamageModify);
        SubscribeLocalEvent<BulletAbsorbComponent, InventoryRelayedEvent<BeforeDamageChangedEvent>>(OnWornBeforeDamage);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<BulletAbsorbComponent>();
        while (query.MoveNext(out var uid, out var absorb))
        {
            if (!absorb.WaitingForReady || _timing.CurTime < absorb.NextAbsorb)
                continue;

            absorb.WaitingForReady = false;

            if (absorb.ReadyPopup is { } popup)
                _popup.PopupEntity(Loc.GetString(popup), uid, uid);
        }
    }

    // DamageModifyEvent is raised by value, like in DamageProtectionBuffSystem.
    private void OnDamageModify(EntityUid uid, BulletAbsorbComponent comp, DamageModifyEvent args)
    {
        if (TryAbsorb(comp, uid, args.Tool, args.Damage))
            args.Damage = new DamageSpecifier();
    }

    // Clothing stops the bullet before it reaches the limbs.
    private void OnWornBeforeDamage(Entity<BulletAbsorbComponent> ent, ref InventoryRelayedEvent<BeforeDamageChangedEvent> args)
    {
        if (args.Args.Cancelled)
            return;

        if (TryAbsorb(ent.Comp, Transform(ent).ParentUid, args.Args.Tool, args.Args.Damage))
            args.Args.Cancelled = true;
    }

    private bool TryAbsorb(BulletAbsorbComponent comp, EntityUid wearer, EntityUid? toolUid, DamageSpecifier damage)
    {
        if (_timing.CurTime < comp.NextAbsorb
            || toolUid is not { } tool
            || !HasComp<ProjectileComponent>(tool)
            || !damage.AnyPositive())
            return false;

        // Only bullets, energy bolts go through.
        if (TryComp<ReflectiveComponent>(tool, out var reflective)
            && (reflective.Reflective & ReflectType.NonEnergy) == 0)
            return false;

        comp.NextAbsorb = _timing.CurTime + comp.Cooldown;
        comp.WaitingForReady = true;

        _audio.PlayPvs(comp.AbsorbSound, wearer);
        _popup.PopupEntity(Loc.GetString(comp.AbsorbPopup), wearer, PopupType.Medium);
        return true;
    }
}
