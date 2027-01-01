using System;

namespace SurvivalLog.ItemStack;

public static class ConsumerMath
{
    public static int CeilDiv(int num, int den)
    {
        if (num <= 0 || den <= 0) return 0;
        return (int)(((long)num + den - 1L) / den);
    }

    public static int ComputeExtraCopies(int itemCount)
    {
        return itemCount > 1 ? itemCount - 1 : 0;
    }

    public static bool ShouldUseCountConsumeForTrapBait(int itemCount, int useTimes, int cfgUses, bool isInfiniteUse)
    {
        if (isInfiniteUse || itemCount <= 1) return false;
        return cfgUses <= 1 || useTimes <= 1;
    }

    public static int ComputeCrossedBottleReturns(int oldUses, int consumedUses, int cfgUses)
    {
        if (cfgUses <= 1 || consumedUses <= 0 || oldUses <= 0) return 0;
        int remaining = Math.Max(0, oldUses - consumedUses);
        return Math.Max(0, CeilDiv(oldUses, cfgUses) - CeilDiv(remaining, cfgUses));
    }

    public static int ComputeExtraReturnAfterSinglePortion(int oldUses, int cfgUses, bool noPackage, bool isInfiniteUse)
    {
        if (noPackage || isInfiniteUse || cfgUses <= 1 || oldUses <= 1) return 0;
        return ComputeCrossedBottleReturns(oldUses, 1, cfgUses);
    }

    public static int ComputeWholeSlotExtraReturns(int itemCount, int useTimes, int cfgUses)
    {
        int safeCount = Math.Max(1, itemCount);
        int safeCfgUses = Math.Max(1, cfgUses);
        int effectiveUses = useTimes > 0 ? useTimes : safeCfgUses;
        int bottles = Math.Max(safeCount, safeCfgUses > 1 ? CeilDiv(effectiveUses, safeCfgUses) : 1);
        return Math.Max(0, bottles - 1);
    }

    public static int ComputeRatCageExtraReturns(int itemCount, int useTimes, int cfgUses)
    {
        if (itemCount != 1 || cfgUses <= 1 || useTimes <= cfgUses) return 0;
        return Math.Max(0, CeilDiv(useTimes, cfgUses) - 1);
    }

    public static int NormalizeTradeMaxUseTimes(int cfgUses, int useTimes, int maxUseTimes)
    {
        if (cfgUses > 1 && useTimes > 0 && maxUseTimes > cfgUses)
            return cfgUses;
        return maxUseTimes;
    }
}
