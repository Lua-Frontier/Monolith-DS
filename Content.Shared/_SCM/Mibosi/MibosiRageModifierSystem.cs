using Content.Shared._SCM.Weapons;
using Content.Shared.Damage;
using Content.Shared.Movement.Systems;
using Content.Shared.Weapons.Melee.Events;

namespace Content.Shared._SCM.Mibosi;

public sealed partial class MibosiRageModifierSystem : EntitySystem
{
    [Dependency] private MeleeDamageMultiplierSystem _melee = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MibosiRageComponent, RefreshMovementSpeedModifiersEvent>(OnSpeed);
        SubscribeLocalEvent<MibosiRageComponent, GetMeleeAttackRateEvent>(OnAttackRate);
        SubscribeLocalEvent<MibosiRageComponent, GetMeleeDamageEvent>(OnMeleeDamage);
        SubscribeLocalEvent<MibosiRageComponent, DamageModifyEvent>(OnIncomingDamage);
    }

    private void OnSpeed(Entity<MibosiRageComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.LifeStage <= ComponentLifeStage.Running)
            args.ModifySpeed(1.7f);
    }

    private void OnAttackRate(Entity<MibosiRageComponent> ent, ref GetMeleeAttackRateEvent args)
    {
        args.Multipliers *= 1.5f;
    }

    private void OnMeleeDamage(Entity<MibosiRageComponent> ent, ref GetMeleeDamageEvent args)
    {
        _melee.Multiply(ref args, MibosiRageComponent.DamageMultiplier);
    }

    private void OnIncomingDamage(EntityUid uid, MibosiRageComponent comp, DamageModifyEvent args)
    {
        if (!args.Damage.AnyPositive())
            return;

        // A hit can contain both positive damage and healing.
        var reduced = new DamageSpecifier(args.Damage);
        foreach (var (type, damage) in args.Damage.DamageDict)
        {
            if (damage > 0)
                reduced.DamageDict[type] = damage * 0.5f;
        }

        args.Damage = reduced;
    }
}
