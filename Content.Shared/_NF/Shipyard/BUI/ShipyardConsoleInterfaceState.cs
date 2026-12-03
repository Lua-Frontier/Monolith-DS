using Content.Shared._Mono.Company; // LuaM
using Content.Shared._NF.Shipyard.Prototypes; // Lua
using Robust.Shared.Prototypes; // Lua
using Robust.Shared.Serialization;

namespace Content.Shared._NF.Shipyard.BUI;

[NetSerializable, Serializable]
public sealed class ShipyardConsoleInterfaceState : BoundUserInterfaceState
{
    public int Balance;
    public readonly bool AccessGranted;
    public readonly string? ShipDeedTitle;
    public int ShipSellValue;
    public readonly bool IsTargetIdPresent;
    public readonly byte UiKey;

    public readonly (List<string> available, List<string> unavailable) ShipyardPrototypes;
    public readonly string ShipyardName;
    public readonly bool FreeListings;
    public readonly float SellRate;
    public readonly Dictionary<ProtoId<VesselPrototype>, int> LimitedCounts; // Lua
    public readonly bool HyperwarLimits; // Lua
    public int Cash; // LuaM: spesos in the console's cash slot, spent before the bank account
    public int BlueprintCost; // LuaM: price of resaving the repair blueprint of the deeded shuttle, 0 if it can't be resaved
    public ProtoId<CompanyPrototype>? Company; // LuaM: company of the inserted ID or voucher, the bought shuttle goes to it
    public int InstantRepairCost; // LuaM: price of restoring everything missing from the blueprint at once, 0 if nothing is missing

    public ShipyardConsoleInterfaceState(
        int balance,
        bool accessGranted,
        string? shipDeedTitle,
        int shipSellValue,
        bool isTargetIdPresent,
        byte uiKey,
        (List<string> available, List<string> unavailable) shipyardPrototypes,
        string shipyardName,
        bool freeListings,
        float sellRate,
        Dictionary<ProtoId<VesselPrototype>, int> limitedCounts, // Lua
        bool hyperwarLimits) // Lua
    {
        Balance = balance;
        AccessGranted = accessGranted;
        ShipDeedTitle = shipDeedTitle;
        ShipSellValue = shipSellValue;
        IsTargetIdPresent = isTargetIdPresent;
        UiKey = uiKey;
        ShipyardPrototypes = shipyardPrototypes;
        ShipyardName = shipyardName;
        FreeListings = freeListings;
        SellRate = sellRate;
        LimitedCounts = limitedCounts; // Lua
        HyperwarLimits = hyperwarLimits; // Lua
    }
}
