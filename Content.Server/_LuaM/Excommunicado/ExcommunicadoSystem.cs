using Content.Server._NF.BountyContracts;
using Content.Server._NF.Cargo.Components;
using Content.Server.Cargo.Systems;
using Content.Server.Cargo.Components;
using Content.Shared._NF.BountyContracts;
using Content.Shared.Forensics.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._LuaM.Excommunicado;

[RegisterComponent]
public sealed partial class ExcommunicadoContractComponent : Component
{
    [DataField]
    public int Reward;

    [DataField]
    public uint? ContractId;
}

public sealed partial class ExcommunicadoSystem : EntitySystem
{
    private static readonly ProtoId<BountyContractCollectionPrototype> ContractCollection = "Public";
    private const int MinReward = 1_000_000;
    private const int MaxReward = 3_000_000;

    [Dependency] private BountyContractSystem _bountyContracts = default!;
    [Dependency] private IRobustRandom _random = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ExcommunicadoContractComponent, ComponentStartup>(OnContractStartup);
        SubscribeLocalEvent<ExcommunicadoContractComponent, PriceCalculationEvent>(OnPriceCalculation, before: new[] { typeof(PricingSystem) });
        SubscribeLocalEvent<EntitySoldEvent>(OnEntitySold);
    }

    private void OnContractStartup(Entity<ExcommunicadoContractComponent> ent, ref ComponentStartup args)
    {
        ent.Comp.Reward = _random.Next(MinReward, MaxReward + 1);

        string? dna = TryComp<DnaComponent>(ent, out var dnaComponent) && !string.IsNullOrEmpty(dnaComponent.DNA)
            ? dnaComponent.DNA
            : null;

        var contract = _bountyContracts.TryCreateBountyContract(
            ContractCollection,
            BountyContractCategory.Criminal,
            Name(ent.Owner),
            ent.Comp.Reward,
            ent.Owner,
            ent.Owner,
            Loc.GetString("excommunicado-contract-description"),
            dna: dna,
            author: Loc.GetString("excommunicado-contract-author"));

        if (contract == null)
        {
            Log.Error($"Failed to publish Excommunicado contract for {ToPrettyString(ent.Owner)}.");
            RemComp<ExcommunicadoContractComponent>(ent);
            return;
        }

        ent.Comp.ContractId = contract.ContractId;
        RemComp<CargoSellBlacklistComponent>(ent);
        EnsureComp<IgnoreMarketModifierComponent>(ent);
    }

    private void OnPriceCalculation(Entity<ExcommunicadoContractComponent> ent, ref PriceCalculationEvent args)
    {
        if (ent.Comp.ContractId == null)
            return;

        args.Price = ent.Comp.Reward;
        args.Handled = true;
    }

    private void OnEntitySold(ref EntitySoldEvent args)
    {
        foreach (var sold in args.Sold)
        {
            if (!TryComp<ExcommunicadoContractComponent>(sold, out var contract)
                || contract.ContractId is not { } contractId
                || !TryComp<MobStateComponent>(sold, out var mobState)
                || mobState.CurrentState != MobState.Dead)
            {
                continue;
            }

            // The existing sale event has no seller field. The target authored this contract,
            // so it can be removed using the target as the audit actor.
            if (!_bountyContracts.TryRemoveBountyContract(sold, sold, contractId))
                continue;

            contract.ContractId = null;
        }
    }
}
