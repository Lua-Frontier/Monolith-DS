using Content.Server._NF.Bank;
using Content.Shared._Mono.Economy;
using Content.Shared._Mono.Economy.Components;
using Content.Shared._NF.Bank.Components;
using Content.Shared.Stacks;

namespace Content.Server._LuaM.Economy;

/// <summary>
/// Cash in a console's cash slot: spesos put into it pay for a purchase before the bank account does.
/// </summary>
public sealed partial class ConsoleCashSystem : EntitySystem
{
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private SharedCreditReceiverSystem _creditReceiver = default!;

    /// <summary>
    /// The cash in the console's cash slot. Read straight from the stack, so it is right even while
    /// the credit receiver has not caught up with a container change yet.
    /// </summary>
    public int GetCash(EntityUid console)
    {
        if (!TryComp<CreditReceiverComponent>(console, out var receiver)
            || !_creditReceiver.TryGetCashSlot(console, out var slot)
            || !TryComp<StackComponent>(slot.ContainerSlot?.ContainedEntity, out var stack)
            || stack.StackTypeId != receiver.CurrencyStackType)
            return 0;

        return stack.Count;
    }

    public bool IsCashSlot(EntityUid console, string containerId)
    {
        return TryComp<CreditReceiverComponent>(console, out var receiver) && receiver.CashSlotName == containerId;
    }

    /// <summary>
    /// Whether the cash in the console and the bank account together cover the price.
    /// </summary>
    public bool CanAfford(EntityUid console, BankAccountComponent bank, int price)
    {
        return (long) bank.Balance + GetCash(console) >= price;
    }

    /// <summary>
    /// Pays the price with the cash in the console first and takes the rest from the bank account.
    /// The change stays in the console.
    /// </summary>
    public bool TryPay(EntityUid console, EntityUid player, BankAccountComponent bank, int price, out int paidCash)
    {
        paidCash = 0;
        // the same as a bank withdrawal: nothing to pay is not a payment
        if (price <= 0)
            return false;

        var cashPart = Math.Min(GetCash(console), price);
        var bankPart = price - cashPart;
        if (bankPart > bank.Balance)
            return false;

        if (bankPart > 0 && !_bank.TryBankWithdraw(player, bankPart))
            return false;

        if (cashPart > 0 && !_creditReceiver.TryCashPayment(console, cashPart, out _))
        {
            if (bankPart > 0)
                _bank.TryBankDeposit(player, bankPart, tax: false);
            return false;
        }

        paidCash = cashPart;
        return true;
    }
}
