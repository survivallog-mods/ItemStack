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
            4 or 17 => true,
            _ => false
        };
    }

    public static StackMode Classify(in ItemSpec spec, in StackSettings s)
    {
        if (!s.Enabled) return StackMode.Excluded;

        if (spec.Id <= 0
            || spec.OrigStackLimit <= 0
            || IsExcludedCategory(spec.Category)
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

    public static bool IsDynamicMultiUse(int cfgUseTimes, int itemUseTimes, int itemMaxUseTimes, bool isInfiniteUse)
    {
        return !isInfiniteUse && cfgUseTimes <= 1 && (itemUseTimes > 1 || itemMaxUseTimes > 1);
    }

    public static int EffectiveUnitUses(int cfgUseTimes, int itemUseTimes, int itemMaxUseTimes)
    {
        if (cfgUseTimes > 1) return cfgUseTimes;
        if (itemMaxUseTimes > 1) return itemMaxUseTimes;
        if (itemUseTimes > 1) return itemUseTimes;
        return 1;
    }

    public static StackMode ClassifyInstance(
        in ItemSpec spec,
        int itemUseTimes,
        int itemMaxUseTimes,
        bool isInfiniteUse,
        in StackSettings s)
    {
        var baseMode = Classify(in spec, in s);
        if (baseMode == StackMode.Excluded || baseMode == StackMode.UseTimesMerge)
            return baseMode;

        if (!IsDynamicMultiUse(spec.UseTimes, itemUseTimes, itemMaxUseTimes, isInfiniteUse))
            return baseMode;

        if (spec.Life > 0 && !s.AllowPerishableStack)
            return StackMode.Excluded;

        return s.AllowMultiUseMerge ? StackMode.UseTimesMerge : StackMode.Excluded;
    }

    public static int ComputeInstanceUseTimesMergeCap(in ItemSpec spec, int unitUses, in StackSettings s)
    {
        int safeUnit = Math.Max(1, unitUses);
        if (spec.UseTimes > 1)
            return ComputeUseTimesMergeCap(in spec, in s);

        if (!s.Enabled || !s.AllowMultiUseMerge || spec.Id <= 0 || spec.OrigStackLimit <= 0
            || IsExcludedCategory(spec.Category) || spec.CutProductId > 0
            || (spec.Life > 0 && !s.AllowPerishableStack))
        {
            return safeUnit;
        }

        int maxCount = Math.Max(1, s.MaxStackCount);
        long countCap = (long)Math.Max(Math.Max(1, spec.OrigStackLimit), maxCount) * safeUnit;

        if (!s.RemoveWeightCap && spec.Weight > 0)
        {
            long weightUsesCap = Math.Max(
                safeUnit,
                (long)Math.Floor((double)OfficialMaxStackWeightGrams / spec.Weight * safeUnit));
            countCap = Math.Min(countCap, weightUsesCap);
        }

        return (int)Math.Clamp(countCap, (long)safeUnit, (long)int.MaxValue);
    }

    public static bool TryPlanLegacyMultiUseNormalize(
        int itemCount,
        int useTimes,
        int maxUseTimes,
        bool isInfiniteUse,
        out int nextUses,
        out int nextMaxUses)
    {
        nextUses = 0;
        nextMaxUses = 0;
        if (isInfiniteUse || itemCount <= 1 || useTimes <= 1)
            return false;

        long total = (long)itemCount * useTimes;
        if (total <= 1 || total > int.MaxValue)
            return false;

        nextUses = (int)total;
        nextMaxUses = Math.Max(Math.Max(maxUseTimes, useTimes), nextUses);
        return true;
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
