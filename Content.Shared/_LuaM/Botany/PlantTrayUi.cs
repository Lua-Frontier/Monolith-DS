using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Botany;

[Serializable, NetSerializable]
public enum PlantTrayUiKey : byte
{
    Key,
}

/// <summary>
/// A reagent and its amount, shown in the botany windows.
/// </summary>
[Serializable, NetSerializable]
public readonly record struct BotanyReagentEntry(string Reagent, float Quantity);

/// <summary>
/// State of the window opened on a hydroponics tray or soil.
/// </summary>
[Serializable, NetSerializable]
public sealed class PlantTrayUiState : BoundUserInterfaceState
{
    /// <summary>
    /// Localization id of the planted seed, null when nothing is planted.
    /// </summary>
    public string? PlantName;

    public bool Dead;

    public float Water;
    public float MaxWater;
    public float Nutrition;
    public float MaxNutrition;
    public float Weeds;
    public float MaxWeeds;
    public float Pests;
    public float MaxPests;
    public float Toxins;
    public float MaxToxins;

    public List<BotanyReagentEntry> Reagents = new();

    /// <summary>
    /// Localization ids of the warnings.
    /// </summary>
    public string[] Warnings = [];

    public override bool Equals(object? obj)
    {
        return obj is PlantTrayUiState other
               && PlantName == other.PlantName
               && Dead == other.Dead
               && Water.Equals(other.Water)
               && MaxWater.Equals(other.MaxWater)
               && Nutrition.Equals(other.Nutrition)
               && MaxNutrition.Equals(other.MaxNutrition)
               && Weeds.Equals(other.Weeds)
               && MaxWeeds.Equals(other.MaxWeeds)
               && Pests.Equals(other.Pests)
               && MaxPests.Equals(other.MaxPests)
               && Toxins.Equals(other.Toxins)
               && MaxToxins.Equals(other.MaxToxins)
               && BotanyUiEquality.SameItems(Reagents, other.Reagents)
               && BotanyUiEquality.SameItems(Warnings, other.Warnings);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(PlantName, Dead, Water, Nutrition, Weeds, Pests, Toxins);
    }
}
