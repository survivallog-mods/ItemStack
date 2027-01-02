using System;

namespace SurvivalLog.ItemStack;

public readonly struct SplitPlan
{
    public readonly bool Valid;
    public readonly bool IsUseTimesSplit;
    public readonly int SplitQty;
    public readonly int Remaining;
    public readonly int NewMaxUseTimes;
    public readonly int SrcMaxUseTimes;

    public SplitPlan(
        bool valid,
        bool isUseTimesSplit,
        int splitQty,
        int remaining,
        int newMaxUseTimes,
        int srcMaxUseTimes)
    {
        Valid = valid;
        IsUseTimesSplit = isUseTimesSplit;
        SplitQty = splitQty;
        Remaining = remaining;
        NewMaxUseTimes = newMaxUseTimes;
        SrcMaxUseTimes = srcMaxUseTimes;
    }
}

public static class SplitMath
{
    public static SplitPlan TryPlan(
        int itemCount,
        int useTimes,
        int cfgUseTimes,
        bool allowMultiUseMerge,
        int requestedQty,
        int itemMaxUseTimes = 0)
    {
        if (requestedQty <= 0)
            return default;

        if (itemCount > 1)
        {
            if (requestedQty >= itemCount)
                return default;

            return new SplitPlan(
                valid: true,
                isUseTimesSplit: false,
                splitQty: requestedQty,
                remaining: itemCount - requestedQty,
                newMaxUseTimes: 0,
                srcMaxUseTimes: 0);
        }

        int baseMax = cfgUseTimes > 1 ? cfgUseTimes : 1;
        bool isMultiUse = cfgUseTimes > 1 || itemMaxUseTimes > 1;
        if (allowMultiUseMerge
            && itemCount == 1
            && isMultiUse
            && useTimes > 1
            && requestedQty < useTimes)
        {
            int remaining = useTimes - requestedQty;
            return new SplitPlan(
                valid: true,
                isUseTimesSplit: true,
                splitQty: requestedQty,
                remaining: remaining,
                newMaxUseTimes: Math.Max(baseMax, requestedQty),
                srcMaxUseTimes: Math.Max(baseMax, remaining));
        }

        return default;
    }
}
