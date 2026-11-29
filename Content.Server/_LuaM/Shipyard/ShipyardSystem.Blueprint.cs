using Content.Shared._LuaM.Shipyard;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Bank;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Database;

namespace Content.Server._NF.Shipyard.Systems;

/// <summary>
/// Resaving the repair blueprint: for a share of the vessel's catalog price the current layout of the deeded
/// shuttle replaces its repair snapshot, so repair tools restore the new layout and no longer the old one.
/// </summary>
public sealed partial class ShipyardSystem
{
    [Dependency] private SharedShipRepairSystem _shipRepair = default!;

    /// <summary>
    /// Share of the vessel prototype's price charged for a resave. Voucher ships pay it too.
    /// </summary>
    private const float BlueprintCostFraction = 0.25f;

    private void InitializeBlueprint()
    {
        SubscribeLocalEvent<ShipyardConsoleComponent, ShipyardConsoleResaveBlueprintMessage>(OnResaveBlueprintMessage);
    }

    /// <summary>
    /// The resave price for the shuttle on the deed in the given card, 0 if there is nothing to resave.
    /// </summary>
    private int GetBlueprintCost(EntityUid? targetId)
    {
        if (!TryComp<ShuttleDeedComponent>(targetId, out var deed)
            || deed.ShuttleUid is not { } shuttleUid
            || TerminatingOrDeleted(shuttleUid))
            return 0;

        return GetBlueprintCost(shuttleUid);
    }

    private int GetBlueprintCost(EntityUid shuttleUid)
    {
        if (!TryComp<VesselComponent>(shuttleUid, out var vesselComp)
            || !_prototypeManager.TryIndex<VesselPrototype>(vesselComp.VesselId, out var vessel)
            || vessel.Price <= 0)
            return 0;

        return Math.Max(1, (int)MathF.Ceiling(vessel.Price * BlueprintCostFraction));
    }

    private void OnResaveBlueprintMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleResaveBlueprintMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId)
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-idcard"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!TryComp<ShuttleDeedComponent>(targetId, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttleUid
            || TerminatingOrDeleted(shuttleUid))
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-deed"));
            PlayDenySound(player, uid, component);
            return;
        }

        var cost = GetBlueprintCost(shuttleUid);
        if (cost <= 0)
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-blueprint-no-vessel"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!IsDockedToConsoleGrid(uid, shuttleUid))
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-blueprint-not-docked"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!TryComp<BankAccountComponent>(player, out var bank))
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-bank"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!TryPayWithCashAndBank(uid, player, bank, cost, out var paidCash))
        {
            ConsolePopup(player, Loc.GetString("cargo-console-insufficient-funds", ("cost", cost)));
            PlayDenySound(player, uid, component);
            return;
        }

        _shipRepair.GenerateRepairData(shuttleUid);

        ConsolePopup(player, Loc.GetString("shipyard-console-blueprint-saved", ("cost", BankSystemExtensions.ToSpesoString(cost))));
        PlayConfirmSound(player, uid, component);

        _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Low,
            $"{ToPrettyString(player):actor} resaved the repair blueprint of {ToPrettyString(shuttleUid)} for {cost} credits ({paidCash} in cash) via {ToPrettyString(uid)}");

        var sellValue = CalculateShipResaleValue((uid, component), (int)_pricing.AppraiseGrid(shuttleUid, LacksPreserveOnSaleComp));
        RefreshState(uid,
            bank.Balance,
            true,
            GetFullName(deed),
            sellValue,
            targetId,
            (ShipyardConsoleUiKey)args.UiKey,
            HasComp<ShipyardVoucherComponent>(targetId));
    }

    /// <summary>
    /// Whether the shuttle is docked straight to the grid the console stands on.
    /// </summary>
    private bool IsDockedToConsoleGrid(EntityUid console, EntityUid shuttleUid)
    {
        if (Transform(console).GridUid is not { } consoleGrid)
            return false;

        foreach (var dock in _docking.GetDocks(shuttleUid))
        {
            if (dock.Comp.DockedWith is { } other && Transform(other).GridUid == consoleGrid)
                return true;
        }

        return false;
    }
}
