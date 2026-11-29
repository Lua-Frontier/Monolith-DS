using Content.Shared._LuaM.Botany;
using Content.Shared.Atmos;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.PlantAnalyzer;

/// <summary>
///     The information about the last scanned plant/seed is stored here.
/// </summary>
// LuaM: rewritten for the analyzer window ported from space-wizards, seed data only exists on the server.
[Serializable, NetSerializable]
public sealed class PlantAnalyzerScannedSeedPlantInformation : BoundUserInterfaceState
{
    public NetEntity? TargetEntity;
    public bool IsTray;
    public string? SeedName;
    public string? ProductPrototype;

    // Characteristics. Base values belong to the unchanged species and are compared against.
    public bool HasBase;
    public AnalyzerHarvestType HarvestType;
    public int GrowthStages;
    public float Endurance;
    public float BaseEndurance;
    public int Yield;
    public int BaseYield;
    public float Lifespan;
    public float BaseLifespan;
    public float Maturation;
    public float BaseMaturation;
    public float Production;
    public float BaseProduction;
    public float Potency;
    public float BasePotency;

    // Plant growing in a tray.
    public int Age;
    public int GrowthStage;
    public float Health;
    public bool Dead;
    public bool ReadyForHarvest;
    public int NextHarvestAge;
    public float MutationLevel;
    public float MutationMod;
    public string[] Warnings = [];

    // Required conditions.
    public float IdealHeat;
    public float HeatTolerance;
    public float LowPressureTolerance;
    public float HighPressureTolerance;
    public float IdealLight;
    public float LightTolerance;
    public float ToxinsTolerance;
    public float WaterConsumption;
    public float NutrientConsumption;

    public Dictionary<Gas, float> ConsumeGases = new();
    public Dictionary<Gas, float> ExudeGases = new();
    public List<BotanyReagentEntry> Chemicals = new();

    public MutationFlags Mutations;
    public string[] Speciation = [];

    // An equal state is not sent again by the UI system and does not rebuild the window.
    public override bool Equals(object? obj)
    {
        return obj is PlantAnalyzerScannedSeedPlantInformation o
               && TargetEntity == o.TargetEntity
               && IsTray == o.IsTray
               && SeedName == o.SeedName
               && ProductPrototype == o.ProductPrototype
               && HasBase == o.HasBase
               && HarvestType == o.HarvestType
               && GrowthStages == o.GrowthStages
               && Endurance.Equals(o.Endurance)
               && BaseEndurance.Equals(o.BaseEndurance)
               && Yield == o.Yield
               && BaseYield == o.BaseYield
               && Lifespan.Equals(o.Lifespan)
               && BaseLifespan.Equals(o.BaseLifespan)
               && Maturation.Equals(o.Maturation)
               && BaseMaturation.Equals(o.BaseMaturation)
               && Production.Equals(o.Production)
               && BaseProduction.Equals(o.BaseProduction)
               && Potency.Equals(o.Potency)
               && BasePotency.Equals(o.BasePotency)
               && Age == o.Age
               && GrowthStage == o.GrowthStage
               && Health.Equals(o.Health)
               && Dead == o.Dead
               && ReadyForHarvest == o.ReadyForHarvest
               && NextHarvestAge == o.NextHarvestAge
               && MutationLevel.Equals(o.MutationLevel)
               && MutationMod.Equals(o.MutationMod)
               && IdealHeat.Equals(o.IdealHeat)
               && HeatTolerance.Equals(o.HeatTolerance)
               && LowPressureTolerance.Equals(o.LowPressureTolerance)
               && HighPressureTolerance.Equals(o.HighPressureTolerance)
               && IdealLight.Equals(o.IdealLight)
               && LightTolerance.Equals(o.LightTolerance)
               && ToxinsTolerance.Equals(o.ToxinsTolerance)
               && WaterConsumption.Equals(o.WaterConsumption)
               && NutrientConsumption.Equals(o.NutrientConsumption)
               && Mutations == o.Mutations
               && BotanyUiEquality.SameItems(Warnings, o.Warnings)
               && BotanyUiEquality.SameItems(Speciation, o.Speciation)
               && BotanyUiEquality.SameItems(Chemicals, o.Chemicals)
               && BotanyUiEquality.SameItems(ConsumeGases, o.ConsumeGases)
               && BotanyUiEquality.SameItems(ExudeGases, o.ExudeGases);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(TargetEntity, SeedName, Age, Health, Dead, ReadyForHarvest);
    }
}

// Note: currently leaving out Viable.
[Flags]
public enum MutationFlags : byte
{
    None = 0,
    TurnIntoKudzu = 1,
    Seedless = 2,
    Ligneous = 4,
    CanScream = 8,
    Unviable = 16,
}

public enum AnalyzerHarvestType : byte
{
    Unknown, // Just in case the backing enum type changes and we haven't caught it.
    Repeat,
    NoRepeat,
    SelfHarvest
}
