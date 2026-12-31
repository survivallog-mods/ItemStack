using System;

namespace SurvivalLog.ItemStack;

public readonly struct ShelfLifeSample
{
    public readonly int StartTime;
    public readonly int TimeLeft;
    public readonly float TimeLeftFrac;
    public readonly float TimeScale;
    public readonly int OriginalTimeLeft;

    public ShelfLifeSample(
        int startTime,
        int timeLeft,
        float timeLeftFrac,
        float timeScale,
        int originalTimeLeft)
    {
        StartTime = startTime;
        TimeLeft = timeLeft;
        TimeLeftFrac = timeLeftFrac;
        TimeScale = timeScale;
        OriginalTimeLeft = originalTimeLeft;
    }
}

public readonly struct ShelfLifeResult
{
    public readonly int TimeLeft;
    public readonly float TimeLeftFrac;
    public readonly int OriginalTimeLeft;

    public ShelfLifeResult(int timeLeft, float timeLeftFrac, int originalTimeLeft)
    {
        TimeLeft = timeLeft;
        TimeLeftFrac = timeLeftFrac;
        OriginalTimeLeft = originalTimeLeft;
    }
}

public static class ShelfLifeMath
{
    public const float OneDayHours = 24.0f;

    public static float BaseRemainingHours(
        int startTime,
        int timeLeft,
        float timeLeftFrac,
        float timeScale,
        float nowHours)
    {
        float safeScale = SafeScale(timeScale);
        double localRem = (double)startTime + timeLeft + timeLeftFrac - nowHours;
        return (float)(localRem * safeScale);
    }

    public static bool CanMergePerishable(float remDstBase, float remSrcBase, PerishableLifeRule rule)
    {
        if (rule != PerishableLifeRule.Within1Day) return true;
        return Math.Abs(remDstBase - remSrcBase) <= OneDayHours;
    }

    public static ShelfLifeResult Merge(
        in ShelfLifeSample dst,
        int wDst,
        in ShelfLifeSample src,
        int wSrc,
        float nowHours,
        PerishableLifeRule rule)
    {
        float remDst = BaseRemainingHours(dst.StartTime, dst.TimeLeft, dst.TimeLeftFrac, dst.TimeScale, nowHours);
        float remSrc = BaseRemainingHours(src.StartTime, src.TimeLeft, src.TimeLeftFrac, src.TimeScale, nowHours);

        int a = Math.Max(1, wDst);
        int b = Math.Max(1, wSrc);

        double mergedBaseRem = rule switch
        {
            PerishableLifeRule.Shortest => Math.Min(remDst, remSrc),
            PerishableLifeRule.Longest => Math.Max(remDst, remSrc),
            _ => ((double)a * remDst + (double)b * remSrc) / ((double)a + b)
        };

        float dstScale = SafeScale(dst.TimeScale);
        double targetRem = mergedBaseRem / dstScale;
        double absExpire = (double)nowHours + targetRem;
        int intExpire = (int)Math.Floor(absExpire);
        float frac = (float)(absExpire - intExpire);

        if (frac >= 1.0f)
        {
            intExpire += 1;
            frac = 0.0f;
        }
        else if (frac < 0.0f || float.IsNaN(frac))
        {
            frac = 0.0f;
        }

        int newTimeLeft = intExpire - dst.StartTime;
        int newOriginalTimeLeft = MergeOriginalTimeLeft(dst.OriginalTimeLeft, src.OriginalTimeLeft, a, b, rule);

        return new ShelfLifeResult(newTimeLeft, frac, newOriginalTimeLeft);
    }

    private static float SafeScale(float timeScale)
    {
        return timeScale > 0.0001f && !float.IsInfinity(timeScale) ? timeScale : 1.0f;
    }

    private static int MergeOriginalTimeLeft(int dstOrig, int srcOrig, int a, int b, PerishableLifeRule rule)
    {
        if (dstOrig <= 0 && srcOrig <= 0) return dstOrig;
        if (dstOrig <= 0) return srcOrig;
        if (srcOrig <= 0) return dstOrig;

        return rule switch
        {
            PerishableLifeRule.Shortest => Math.Min(dstOrig, srcOrig),
            PerishableLifeRule.Longest => Math.Max(dstOrig, srcOrig),
            _ => (int)Math.Round(((double)a * dstOrig + (double)b * srcOrig) / ((double)a + b), MidpointRounding.AwayFromZero)
        };
    }
}
