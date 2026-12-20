/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server.Atmos.Components;
using Content.Server.Temperature.Components;
using Content.Server.Temperature.Systems;
using Content.Shared._LuaM.Weapons;
using Content.Shared._Obelisk.Species.Components;
using Content.Shared.Humanoid;
using Content.Shared.Interaction.Events;
using Content.Shared.Inventory;

namespace Content.Server._Mono.Temperature.Systems;

public sealed partial class ExchangeHeatOnInteractionSystem : EntitySystem
{
    [Dependency] private TemperatureSystem _temp = default!;
    // LuaM-start
    [Dependency] private InventorySystem _inventory = default!;

    private const float PunchEfficiency = 0.5f;

    public override void Initialize()
    {
        SubscribeLocalEvent<TemperatureComponent, InteractionSuccessEvent>(OnInteraction);
        SubscribeLocalEvent<HydrakinComponent, MeleeUserHitEvent>(OnPunch);
    }

    private void OnInteraction(Entity<TemperatureComponent> target, ref InteractionSuccessEvent args)
    {
        if (TryComp<TemperatureComponent>(args.User, out var userTemp) &&
            (HasComp<HydrakinComponent>(args.User) || !IsInsulated(args.User)))
            ExchangeHeat(target, target.Comp, args.User, userTemp, 1f);
    }

    private void OnPunch(Entity<HydrakinComponent> user, ref MeleeUserHitEvent args)
    {
        if (args.Weapon != user.Owner || !TryComp<TemperatureComponent>(user, out var userTemp))
            return;

        foreach (var target in args.Targets)
        {
            if (TerminatingOrDeleted(target) || !HasComp<HumanoidAppearanceComponent>(target) ||
                !TryComp<TemperatureComponent>(target, out var targetTemp) ||
                targetTemp.CurrentTemperature <= userTemp.CurrentTemperature)
                continue;

            ExchangeHeat(target, targetTemp, user, userTemp, PunchEfficiency);
        }
    }

    private bool IsInsulated(EntityUid uid)
    {
        return _inventory.TryGetSlotEntity(uid, "outerClothing", out var suit) &&
               HasComp<PressureProtectionComponent>(suit) &&
               _inventory.TryGetSlotEntity(uid, "head", out var helmet) &&
               HasComp<PressureProtectionComponent>(helmet);
    }

    private void ExchangeHeat(EntityUid uid, TemperatureComponent tComp, EntityUid exchanger,
        TemperatureComponent tComp2, float efficiency)
    {
        if (IsInsulated(uid))
            return;
        // LuaM-end

        var t1 = tComp.CurrentTemperature;
        var t2 = tComp2.CurrentTemperature;

        var hc1 = tComp.SpecificHeat;
        var hc2 = tComp2.SpecificHeat;

        var coeff = tComp2.InteractionExchangeCoefficient;

        var tempDiff = t2 - t1;

        var tempDiffNew = tempDiff * MathF.Exp(-coeff * MathF.Pow(hc1 + hc2, 2) / (hc1 * hc2));
        var deltaDiff = (tempDiff - tempDiffNew) * efficiency; // LuaM
        var temp1New = t1 + deltaDiff * hc2 / (hc1 + hc2);
        var temp2New = t2 - deltaDiff * hc1 / (hc1 + hc2);

        _temp.ForceChangeTemperature(uid, temp1New);
        _temp.ForceChangeTemperature(exchanger, temp2New);
    }
}
