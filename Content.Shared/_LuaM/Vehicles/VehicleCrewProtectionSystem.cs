/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.Explosion;

namespace Content.Shared._LuaM.Vehicles;

public sealed partial class VehicleCrewProtectionSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VehicleOccupantComponent, GetExplosionResistanceEvent>(OnExplosion);
        SubscribeLocalEvent<VehicleOccupantComponent, DamageModifyEvent>(OnDamageModify);
    }

    private VehicleCrewProtectionComponent? GetProtection(EntityUid occupant, EntityUid vehicle)
    {
        if (!TryComp<BuckleComponent>(occupant, out var buckle) || buckle.BuckledTo != vehicle ||
            TerminatingOrDeleted(vehicle) || EntityManager.IsQueuedForDeletion(vehicle))
            return null;

        return CompOrNull<VehicleCrewProtectionComponent>(vehicle);
    }

    public bool BlocksPersonalGun(EntityUid vehicle)
    {
        return HasComp<VehicleCrewProtectionComponent>(vehicle) &&
               !(TryComp<VehicleWindowsComponent>(vehicle, out var windows) && windows.Open);
    }

    private void OnExplosion(Entity<VehicleOccupantComponent> ent, ref GetExplosionResistanceEvent args)
    {
        if (GetProtection(ent, ent.Comp.Vehicle) is { } protection &&
            !(TryComp<VehicleWindowsComponent>(ent.Comp.Vehicle, out var windows) && windows.Open))
            args.DamageCoefficient *= protection.ExplosionDamageCoefficient;
    }

    private void OnDamageModify(EntityUid uid, VehicleOccupantComponent occupant, DamageModifyEvent args)
    {
        var vehicle = occupant.Vehicle;
        if (args.Origin is not { } source || source == uid || source == vehicle ||
            GetProtection(uid, vehicle)?.Modifiers is not { } modifiers ||
            TryComp<BuckleComponent>(source, out var buckle) && buckle.BuckledTo == vehicle)
            return;

        args.Damage = DamageSpecifier.ApplyModifierSet(args.Damage,
            DamageSpecifier.PenetrateArmor(modifiers, args.ArmorPenetration));
    }
}
