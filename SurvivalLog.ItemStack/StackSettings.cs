using System;

namespace SurvivalLog.ItemStack;

public enum PerishableLifeRule
{
    WeightedAverage,
    Shortest,
    Longest,
    Within1Day
}

public enum AnimalLifeRule
{
    WeightedAverage,
    Shortest,
    Longest
}

public readonly struct StackSettings
{
    public readonly bool Enabled;
    public readonly int MaxStackCount;
    public readonly bool RemoveWeightCap;
    public readonly float WeightRatio;
    public readonly bool AllowMultiUseMerge;
    public readonly bool AllowPerishableStack;
    public readonly PerishableLifeRule PerishableLifeRule;
    public readonly bool AllowAnimalStateMerge;
    public readonly AnimalLifeRule AnimalLifeRule;
    public readonly string SplitOneKey;
    public readonly string SplitPopupKey;

    public StackSettings() : this(enabled: true) { }

    public StackSettings(
        bool enabled = true,
        int maxStackCount = 99,
        bool removeWeightCap = true,
        float weightRatio = 1.0f,
        bool allowMultiUseMerge = false,
        bool allowPerishableStack = false,
        PerishableLifeRule perishableLifeRule = PerishableLifeRule.WeightedAverage,
        bool allowAnimalStateMerge = false,
        AnimalLifeRule animalLifeRule = AnimalLifeRule.WeightedAverage,
        string splitOneKey = "Mouse2",
        string splitPopupKey = "K")
    {
        Enabled = enabled;
        MaxStackCount = maxStackCount;
        RemoveWeightCap = removeWeightCap;
        WeightRatio = weightRatio;
        AllowMultiUseMerge = allowMultiUseMerge;
        AllowPerishableStack = allowPerishableStack;
        PerishableLifeRule = perishableLifeRule;
        AllowAnimalStateMerge = allowAnimalStateMerge;
        AnimalLifeRule = animalLifeRule;
        SplitPopupKey = string.IsNullOrEmpty(splitPopupKey) ? "None" : splitPopupKey;
        var rawOne = string.IsNullOrEmpty(splitOneKey) ? "None" : splitOneKey;
        SplitOneKey = IsKeyConflict(rawOne, SplitPopupKey) ? "None" : rawOne;
    }

    public static bool IsKeyConflict(string splitOneKey, string splitPopupKey)
    {
        return !string.IsNullOrEmpty(splitOneKey)
            && !string.Equals(splitOneKey, "None", StringComparison.OrdinalIgnoreCase)
            && string.Equals(splitOneKey, splitPopupKey, StringComparison.OrdinalIgnoreCase);
    }
}
