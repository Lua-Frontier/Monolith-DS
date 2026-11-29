using Content.Server._LuaM.Economy;
using Content.Shared._NF.Bank.Components;

namespace Content.Server._NF.Shipyard.Systems;

/// <summary>
/// Cash in the shipyard console: spesos put into its cash slot pay for a vessel before the bank account does.
/// </summary>
public sealed partial class ShipyardSystem
{
    [Dependency] private ConsoleCashSystem _consoleCash = default!;

    private int GetConsoleCash(EntityUid console)
    {
        return _consoleCash.GetCash(console);
    }

    private bool IsConsoleCashSlot(EntityUid console, string containerId)
    {
        return _consoleCash.IsCashSlot(console, containerId);
    }

    private bool TryPayWithCashAndBank(EntityUid console, EntityUid player, BankAccountComponent bank, int price, out int paidCash)
    {
        return _consoleCash.TryPay(console, player, bank, price, out paidCash);
    }
}
