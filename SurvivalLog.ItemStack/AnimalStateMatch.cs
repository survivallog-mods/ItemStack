using System;

namespace SurvivalLog.ItemStack;

public enum AnimalKind
{
    Other = 0,
    Adult = 1,
    Baby = 2,
    Egg = 3
}

public readonly struct AnimalMergeKey : IEquatable<AnimalMergeKey>
{
    public readonly int Traits;
    public readonly int Sick;
    public readonly int BabyGrowPct;
    public readonly int BabyLiveItemId;
    public readonly int EggBreed;

    public AnimalMergeKey(int traits, int sick, int babyGrowPct, int babyLiveItemId, int eggBreed)
    {
        Traits = traits;
        Sick = sick;
        BabyGrowPct = babyGrowPct;
        BabyLiveItemId = babyLiveItemId;
        EggBreed = eggBreed;
    }

    public bool Equals(AnimalMergeKey other)
    {
        return Traits == other.Traits
            && Sick == other.Sick
            && BabyGrowPct == other.BabyGrowPct
            && BabyLiveItemId == other.BabyLiveItemId
            && EggBreed == other.EggBreed;
    }

    public override bool Equals(object obj) => obj is AnimalMergeKey other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Traits, Sick, BabyGrowPct, BabyLiveItemId, EggBreed);
}

public static class AnimalStateMatch
{
    public const int TraitBigMask = 1;
    public const int LegacyLifeDaysShift = 17;
    public const int LegacyLifeDaysMask = 0x3FF;

    public static AnimalMergeKey BuildKey(
        AnimalKind kind,
        int traits,
        int sick,
        float grow,
        bool hasState,
        int liveItemId,
        int defaultBabyLiveItemId,
        int eggBreed)
    {
        if (kind == AnimalKind.Egg)
            return new AnimalMergeKey(traits, 0, -1, 0, eggBreed);

        if (kind == AnimalKind.Baby)
        {
            int growPct = hasState
                ? Math.Clamp((int)Math.Round(grow * 100f, MidpointRounding.AwayFromZero), 0, 100)
                : 0;
            int resolvedLive = liveItemId > 0 ? liveItemId : defaultBabyLiveItemId;
            return new AnimalMergeKey(traits, sick, growPct, resolvedLive, 0);
        }

        return new AnimalMergeKey(traits, sick, -1, 0, 0);
    }

    public static bool AreCompatible(in AnimalMergeKey a, in AnimalMergeKey b) => a.Equals(b);

    public static int ComputeLiveUnitUses(int cfgUseTimes, int traits)
    {
        int baseUses = cfgUseTimes > 1 ? cfgUseTimes : 1;
        bool isBig = (traits & TraitBigMask) != 0;
        return isBig ? baseUses * 2 : baseUses;
    }

    public static bool IsIntactMergedLive(int useTimes, int maxUseTimes, int cfgUseTimes, int traits)
    {
        if (cfgUseTimes <= 1 || useTimes <= 0)
            return false;

        int unitUses = ComputeLiveUnitUses(cfgUseTimes, traits);
        return maxUseTimes > unitUses && useTimes >= unitUses;
    }

    public static bool TryPlanHusbandryPutDeduction(
        int itemCount,
        int useTimes,
        int cfgUseTimes,
        int traits,
        out int nextUseTimes,
        out int nextMaxUseTimes)
    {
        nextUseTimes = 0;
        nextMaxUseTimes = 0;
        if (itemCount != 1 || cfgUseTimes <= 1)
            return false;

        int unitUses = ComputeLiveUnitUses(cfgUseTimes, traits);
        if (useTimes <= unitUses)
            return false;

        nextUseTimes = useTimes - unitUses;
        nextMaxUseTimes = Math.Max(unitUses, nextUseTimes);
        return true;
    }

    public static float MergeLifeDays(
        float dstDays, int dstWeight, float srcDays, int srcWeight, AnimalLifeRule rule)
    {
        bool dstHas = dstDays > 0.0001f;
        bool srcHas = srcDays > 0.0001f;
        if (!dstHas && !srcHas) return 0f;
        if (!dstHas) return Math.Clamp(srcDays, 1f, LegacyLifeDaysMask);
        if (!srcHas) return Math.Clamp(dstDays, 1f, LegacyLifeDaysMask);

        int wDst = Math.Max(1, dstWeight);
        int wSrc = Math.Max(1, srcWeight);
        float merged = rule switch
        {
            AnimalLifeRule.Shortest => Math.Min(dstDays, srcDays),
            AnimalLifeRule.Longest => Math.Max(dstDays, srcDays),
            _ => (float)(((double)dstDays * wDst + (double)srcDays * wSrc) / (wDst + wSrc))
        };
        return Math.Clamp(merged, 1f, LegacyLifeDaysMask);
    }

    public static int ReplaceLegacyLifeDays(int legacyState, float lifeDays)
    {
        if (legacyState <= 0 || (legacyState & 1) == 0)
            return legacyState;
        int packed = Math.Clamp((int)Math.Round(lifeDays, MidpointRounding.AwayFromZero), 1, LegacyLifeDaysMask);
        return (legacyState & ~(LegacyLifeDaysMask << LegacyLifeDaysShift)) | (packed << LegacyLifeDaysShift);
    }
}
