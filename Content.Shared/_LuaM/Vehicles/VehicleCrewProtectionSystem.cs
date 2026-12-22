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

    // LuaM-start
    public bool ProtectsFromVacuum(EntityUid uid) =>
        TryComp<VehicleOccupantComponent>(uid, out var seat) &&
        GetProtection(uid, seat.Vehicle)?.ProtectsFromVacuum == true;

    public bool BlocksPersonalGun(VehicleOccupantComponent rider)
    {
        return HasComp<VehicleCrewProtectionComponent>(rider.Vehicle) &&
               (!TryComp<VehicleWindowsComponent>(rider.Vehicle, out var windows) ||
                !windows.Open || !windows.HasWindow(rider.Seat));
    }

    private void OnExplosion(Entity<VehicleOccupantComponent> ent, ref GetExplosionResistanceEvent args)
    {
        if (GetProtection(ent, ent.Comp.Vehicle) is not { } protection)
            return;

        var coefficient = protection.ExplosionDamageCoefficient;
        if (TryComp<VehicleWindowsComponent>(ent.Comp.Vehicle, out var windows) && windows.Open)
            coefficient = 1f - (1f - coefficient) * windows.OpenProtectionFraction;

        args.DamageCoefficient *= coefficient;
    }
    // LuaM-end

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
