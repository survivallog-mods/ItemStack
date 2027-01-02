using System;

namespace SurvivalLog.ItemStack;

public readonly struct MultiUseQuickMovePlan
{
    public readonly bool ShouldSplit;
    public readonly int MoveUses;
    public readonly int RemainingUses;
    public readonly int NewMaxUses;
    public readonly int SrcMaxUses;

    public MultiUseQuickMovePlan(
        bool shouldSplit,
        int moveUses,
        int remainingUses,
        int newMaxUses,
        int srcMaxUses)
    {
        ShouldSplit = shouldSplit;
        MoveUses = moveUses;
        RemainingUses = remainingUses;
        NewMaxUses = newMaxUses;
        SrcMaxUses = srcMaxUses;
    }
}

public static class QuickMoveMath
{
    public static int ResolveUnitUses(int cfgUseTimes, int itemMaxUseTimes, bool isLiveAnimal, int animalTraits)
    {
        if (cfgUseTimes > 1)
            return isLiveAnimal ? AnimalStateMatch.ComputeLiveUnitUses(cfgUseTimes, animalTraits) : cfgUseTimes;

        return itemMaxUseTimes > 1 ? itemMaxUseTimes : 1;
    }

    public static MultiUseQuickMovePlan PlanMultiUseMove(int itemUseTimes, int unitUses)
    {
        int safeUnit = Math.Max(1, unitUses);
        if (itemUseTimes <= safeUnit)
            return default;

        int remaining = itemUseTimes - safeUnit;
        return new MultiUseQuickMovePlan(
            shouldSplit: true,
            moveUses: safeUnit,
            remainingUses: remaining,
            newMaxUses: safeUnit,
            srcMaxUses: Math.Max(safeUnit, remaining));
    }
}
