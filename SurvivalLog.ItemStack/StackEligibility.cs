using System;

namespace SurvivalLog.ItemStack;

public enum StackMode
{
    Excluded,
    CountStack,
    UseTimesMerge
}

public readonly struct ItemSpec
{
    public readonly int Id;
    public readonly int OrigStackLimit;
    public readonly int Category;
    public readonly int Weight;
    public readonly int Life;
    public readonly int UseTimes;
    public readonly int CutProductId;

    public ItemSpec(
        int id,
        int origStackLimit,
        int category,
        int weight,
        int life,
        int useTimes,
        int cutProductId)
    {
        Id = id;
        OrigStackLimit = origStackLimit;
        Category = category;
        Weight = weight;
        Life = life;
        UseTimes = useTimes;
        CutProductId = cutProductId;
    }
}

public static class StackEligibility
{
    public const int OfficialMaxStackWeightGrams = 4800;

    public static bool IsExcludedCategory(int category)
    {
        if (category <= 0) return true;
        return category switch
        {
            3 or 4 or 6 or 7 or 17 or 18 or 22 => true,
            _ => false
        };
    }

    public static StackMode Classify(in ItemSpec spec, in StackSettings s)
    {
        if (!s.Enabled) return StackMode.Excluded;

        if (spec.Id <= 0
            || spec.OrigStackLimit <= 0
            || IsExcludedCategory(spec.Category)
            || spec.UseTimes < 0
            || spec.CutProductId > 0)
        {
            return StackMode.Excluded;
        }

        if (spec.UseTimes > 1)
        {
            if (spec.Life > 0 && !s.AllowPerishableStack) return StackMode.Excluded;
            return s.AllowMultiUseMerge ? StackMode.UseTimesMerge : StackMode.Excluded;
        }

        if (spec.Life > 0)
        {
            return s.AllowPerishableStack ? StackMode.CountStack : StackMode.Excluded;
        }

        return StackMode.CountStack;
    }

    public static int ComputeCountStackLimit(in ItemSpec spec, in StackSettings s)
    {
        int orig = Math.Max(1, spec.OrigStackLimit);
        if (Classify(in spec, in s) != StackMode.CountStack) return orig;

        int maxCount = Math.Max(1, s.MaxStackCount);
        if (s.RemoveWeightCap) return Math.Max(orig, maxCount);

        int weightCap = spec.Weight > 0
            ? Math.Max(1, OfficialMaxStackWeightGrams / spec.Weight)
            : maxCount;
        return Math.Max(orig, Math.Min(maxCount, weightCap));
    }

    public static int ComputeUseTimesMergeCap(in ItemSpec spec, in StackSettings s)
    {
        if (Classify(in spec, in s) != StackMode.UseTimesMerge)
            return Math.Max(1, spec.UseTimes);

        int unitUses = spec.UseTimes;
        int maxCount = Math.Max(1, s.MaxStackCount);
        long countCap = (long)Math.Max(Math.Max(1, spec.OrigStackLimit), maxCount) * unitUses;

        if (!s.RemoveWeightCap && spec.Weight > 0)
        {
            long weightUsesCap = Math.Max(
                unitUses,
                (long)Math.Floor((double)OfficialMaxStackWeightGrams / spec.Weight * unitUses));
            countCap = Math.Min(countCap, weightUsesCap);
        }

        return (int)Math.Clamp(countCap, (long)unitUses, (long)int.MaxValue);
    }
}
