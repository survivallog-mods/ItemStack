using System;

namespace SurvivalLog.ItemStack;

public readonly struct WeightItemSpec
{
    public readonly int StackLimit;
    public readonly int Weight;
    public readonly int UseTimes;
    public readonly int CutProductId;
    public readonly bool KeepWeightOnUse;

    public WeightItemSpec(
        int stackLimit,
        int weight,
        int useTimes,
        int cutProductId,
        bool keepWeightOnUse)
    {
        StackLimit = stackLimit;
        Weight = weight;
        UseTimes = useTimes;
        CutProductId = cutProductId;
        KeepWeightOnUse = keepWeightOnUse;
    }
}

public static class WeightMath
{
    public const int UseTimesWeightStep = 100;

    public static int ComputeBaseWeight(in WeightItemSpec spec, int itemCount, int useTimes, int instanceWeight)
    {
        if (instanceWeight > 0) return instanceWeight;

        int unitWeight = Math.Max(0, spec.Weight);

        if (spec.StackLimit > 1 || itemCount > 1)
        {
            return (int)Math.Min(int.MaxValue, (long)Math.Max(1, itemCount) * unitWeight);
        }

        if (spec.CutProductId > 0 && spec.UseTimes > 0)
        {
            long cutWeight = (long)Math.Round(
                (double)Math.Max(0, useTimes) / spec.UseTimes * unitWeight,
                MidpointRounding.AwayFromZero);
            return (int)Math.Clamp(cutWeight, 0L, int.MaxValue);
        }

        if (spec.UseTimes > 1 && useTimes > spec.UseTimes)
        {
            long mergedWeight = (long)Math.Round(
                (double)useTimes / spec.UseTimes * unitWeight,
                MidpointRounding.AwayFromZero);
            return (int)Math.Clamp(mergedWeight, 0L, int.MaxValue);
        }

        if (!spec.KeepWeightOnUse && spec.UseTimes > 1 && useTimes > 0 && useTimes < spec.UseTimes)
        {
            if (unitWeight <= 0) return 0;

            if (unitWeight < UseTimesWeightStep)
            {
                int scaled = (int)Math.Round(
                    (double)useTimes / spec.UseTimes * unitWeight,
                    MidpointRounding.AwayFromZero);
                return Math.Max(1, Math.Min(unitWeight, scaled));
            }

            int stepped = (int)Math.Round(
                (double)useTimes / spec.UseTimes * unitWeight / UseTimesWeightStep,
                MidpointRounding.AwayFromZero) * UseTimesWeightStep;
            return Math.Min(unitWeight, Math.Max(UseTimesWeightStep, stepped));
        }

        return unitWeight;
    }

    public static int ComputeActualWeight(
        in WeightItemSpec spec,
        int itemCount,
        int useTimes,
        int instanceWeight,
        float weightRatio)
    {
        int baseWeight = ComputeBaseWeight(in spec, itemCount, useTimes, instanceWeight);
        if (baseWeight <= 0) return 0;
        if (!(weightRatio > 0.0001f)) return 0;
        if (Math.Abs(weightRatio - 1.0f) <= 0.0001f) return baseWeight;

        long scaled = (long)Math.Round(baseWeight * (double)weightRatio, MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(scaled, 1L, int.MaxValue);
    }
}
