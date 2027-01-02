using System;
using SurvivalLog.ItemStack;

namespace SurvivalLog.ItemStack.Tests;

internal static class Program
{
    private static int _pass;
    private static int _fail;

    private static void Check(bool cond, string name)
    {
        if (cond)
        {
            _pass++;
            Console.WriteLine("PASS " + name);
            return;
        }
        _fail++;
        Console.WriteLine("FAIL " + name);
    }

    private static void CheckEqual<T>(T actual, T expected, string name)
    {
        if (Equals(actual, expected))
        {
            _pass++;
            Console.WriteLine("PASS " + name);
            return;
        }
        _fail++;
        Console.WriteLine($"FAIL {name} (expected={expected}, actual={actual})");
    }

    private static void CheckNear(float actual, float expected, float eps, string name)
    {
        if (!float.IsNaN(actual) && !float.IsInfinity(actual) && Math.Abs(actual - expected) <= eps)
        {
            _pass++;
            Console.WriteLine("PASS " + name);
            return;
        }
        _fail++;
        Console.WriteLine($"FAIL {name} (expected={expected}±{eps}, actual={actual})");
    }

    private static int Main()
    {
        TestEligibilityAndCaps();
        TestWeightCapOver4800();
        TestShelfLifeCrossTimeScale();
        TestWeightRatioEdges();
        TestSplitPlanClampAndReject();
        TestDynamicMultiUseAndLegacyNormalize();
        TestAnimalStateMatchAndHusbandrySafety();
        TestConsumerMathSafety();
        TestQuickMoveMath();
        TestHotkeyBindingAndSettingsConflict();

        Console.WriteLine(_fail == 0
            ? $"ALL GREEN ({_pass} passed)"
            : $"FAILURES={_fail} ({_pass} passed)");
        return _fail;
    }

    private static void TestEligibilityAndCaps()
    {
        var def = new StackSettings();
        var disabled = new StackSettings(enabled: false);
        var multiOn = new StackSettings(allowMultiUseMerge: true);
        var perishOn = new StackSettings(allowPerishableStack: true);
        var bothOn = new StackSettings(allowMultiUseMerge: true, allowPerishableStack: true);

        // 永久排除品类：<= 0 及 {4 电器/卡带, 17 机器人模块}
        foreach (int cat in new[] { -5, 0, 4, 17 })
        {
            Check(StackEligibility.IsExcludedCategory(cat), $"ExcludedCategory_{cat}");
            var spec = new ItemSpec(100, 1, cat, 100, 0, 1, 0);
            CheckEqual(StackEligibility.Classify(spec, bothOn), StackMode.Excluded, $"Classify_ExcludedCategory_{cat}");
        }

        // 允许品类（含书籍、工具、宠物用品、剧情/任务品与第三方自定义品类）
        foreach (int cat in new[] { 1, 2, 3, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 19, 20, 21, 22, 23, 99 })
        {
            Check(!StackEligibility.IsExcludedCategory(cat), $"AllowedCategory_{cat}");
        }

        // 表级永久排除：Id<=0 / OrigStackLimit<=0 / CutProductId>0；UseTimes<0（如精致铁皮/不锈钢板/撬棍/陷阱/哑铃）允许 CountStack
        CheckEqual(StackEligibility.Classify(new ItemSpec(0, 1, 9, 100, 0, 1, 0), bothOn), StackMode.Excluded, "Classify_IdZero_Excluded");
        CheckEqual(StackEligibility.Classify(new ItemSpec(10, 0, 9, 100, 0, 1, 0), bothOn), StackMode.Excluded, "Classify_OrigLimitZero_Excluded");
        CheckEqual(StackEligibility.Classify(new ItemSpec(20360, 1, 9, 500, -1, -1, 0), def), StackMode.CountStack, "Classify_UseNeg1Material_CountStack");
        CheckEqual(StackEligibility.Classify(new ItemSpec(20330, 1, 6, 1000, -1, -1, 0), def), StackMode.CountStack, "Classify_ToolCrowbar_CountStack");
        CheckEqual(StackEligibility.Classify(new ItemSpec(9089, 1, 22, 20, -1, 0, 0), def), StackMode.CountStack, "Classify_TaskKey_CountStack");
        CheckEqual(StackEligibility.Classify(new ItemSpec(3011, 1, 3, 500, -1, 1, 0), def), StackMode.CountStack, "Classify_SingleUseBook_CountStack");
        CheckEqual(StackEligibility.Classify(new ItemSpec(3001, 1, 3, 500, -1, 3, 0), def), StackMode.Excluded, "Classify_MultiUseBook_DefaultOff");
        CheckEqual(StackEligibility.Classify(new ItemSpec(3001, 1, 3, 500, -1, 3, 0), multiOn), StackMode.UseTimesMerge, "Classify_MultiUseBook_MultiOn");
        CheckEqual(StackEligibility.Classify(new ItemSpec(10, 1, 1, 500, 0, 4, 2001), bothOn), StackMode.Excluded, "Classify_CutProduct_Excluded");

        // 总开关关闭
        var material = new ItemSpec(101, 1, 9, 200, 0, 1, 0);
        CheckEqual(StackEligibility.Classify(material, disabled), StackMode.Excluded, "Classify_Disabled_Excluded");
        CheckEqual(StackEligibility.ComputeCountStackLimit(material, disabled), 1, "CountLimit_Disabled_KeepsOrig");

        // 单次非易腐品（UseTimes == 0 或 1）默认进 CountStack
        var singleUseZero = new ItemSpec(102, 1, 9, 200, 0, 0, 0);
        CheckEqual(StackEligibility.Classify(material, def), StackMode.CountStack, "Classify_SingleNonPerishable_Use1");
        CheckEqual(StackEligibility.Classify(singleUseZero, def), StackMode.CountStack, "Classify_SingleNonPerishable_Use0");
        CheckEqual(StackEligibility.ComputeCountStackLimit(material, def), 99, "CountLimit_Default99");

        // 不低于官方原上限
        var highOrig = new ItemSpec(103, 150, 9, 10, 0, 1, 0);
        CheckEqual(StackEligibility.ComputeCountStackLimit(highOrig, def), 150, "CountLimit_NeverBelowOrig");

        // 单次易腐品受 AllowPerishableStack 门控
        var singlePerish = new ItemSpec(104, 1, 1, 200, 72, 1, 0);
        CheckEqual(StackEligibility.Classify(singlePerish, def), StackMode.Excluded, "Classify_SinglePerish_DefaultOff");
        CheckEqual(StackEligibility.ComputeCountStackLimit(singlePerish, def), 1, "CountLimit_SinglePerish_DefaultOff_Orig");
        CheckEqual(StackEligibility.Classify(singlePerish, perishOn), StackMode.CountStack, "Classify_SinglePerish_On");
        CheckEqual(StackEligibility.ComputeCountStackLimit(singlePerish, perishOn), 99, "CountLimit_SinglePerish_On_99");

        // 多次非易腐品：永不返回 CountStack，受 AllowMultiUseMerge 门控
        var water = new ItemSpec(105, 1, 1, 500, 0, 4, 0);
        CheckEqual(StackEligibility.Classify(water, def), StackMode.Excluded, "Classify_MultiUse_DefaultOff");
        CheckEqual(StackEligibility.ComputeUseTimesMergeCap(water, def), 4, "UseTimesCap_DefaultOff_ReturnsUnitUses");
        CheckEqual(StackEligibility.Classify(water, multiOn), StackMode.UseTimesMerge, "Classify_MultiUse_On");
        CheckEqual(StackEligibility.ComputeCountStackLimit(water, multiOn), 1, "CountLimit_MultiUse_NeverRaised");
        CheckEqual(StackEligibility.ComputeUseTimesMergeCap(water, multiOn), 396, "UseTimesCap_Default99x4");

        // 多次易腐品：需同时开启 AllowMultiUseMerge 与 AllowPerishableStack
        var milk = new ItemSpec(106, 1, 1, 500, 48, 4, 0);
        CheckEqual(StackEligibility.Classify(milk, multiOn), StackMode.Excluded, "Classify_MultiPerish_PerishOff_Excluded");
        CheckEqual(StackEligibility.Classify(milk, perishOn), StackMode.Excluded, "Classify_MultiPerish_MultiOff_Excluded");
        CheckEqual(StackEligibility.Classify(milk, bothOn), StackMode.UseTimesMerge, "Classify_MultiPerish_BothOn_Merge");
        CheckEqual(StackEligibility.ComputeUseTimesMergeCap(milk, bothOn), 396, "UseTimesCap_MultiPerish_BothOn");

        // 极端大上限防 int 溢出
        var hugeCap = new StackSettings(maxStackCount: int.MaxValue, removeWeightCap: true, allowMultiUseMerge: true);
        CheckEqual(StackEligibility.ComputeUseTimesMergeCap(water, hugeCap), int.MaxValue, "UseTimesCap_NoIntOverflow");
    }

    private static void TestWeightCapOver4800()
    {
        var capOn = new StackSettings(maxStackCount: 99, removeWeightCap: false, allowMultiUseMerge: true);
        var capOnSmallMax = new StackSettings(maxStackCount: 3, removeWeightCap: false, allowMultiUseMerge: true);

        // 1000g 单次品限重 4800g -> 4
        var mid = new ItemSpec(201, 1, 9, 1000, 0, 1, 0);
        CheckEqual(StackEligibility.ComputeCountStackLimit(mid, capOn), 4, "WeightCap_1000g_Is4");

        // 6000g 超过 4800g：4800/6000==0 时保底 Max(orig, 1)，绝不返回 0
        var heavy = new ItemSpec(202, 1, 9, 6000, 0, 1, 0);
        CheckEqual(StackEligibility.ComputeCountStackLimit(heavy, capOn), 1, "WeightCap_6000g_FloorsAt1");

        // 6000g 但官方原上限为 3 -> 保持 3
        var heavyOrig3 = new ItemSpec(203, 3, 9, 6000, 0, 1, 0);
        CheckEqual(StackEligibility.ComputeCountStackLimit(heavyOrig3, capOn), 3, "WeightCap_6000g_Orig3_Preserved");

        // 0g 物品不除零
        var weightless = new ItemSpec(204, 1, 9, 0, 0, 1, 0);
        CheckEqual(StackEligibility.ComputeCountStackLimit(weightless, capOn), 99, "WeightCap_ZeroWeight_NoDivZero");

        // 多次品 4800g 限重：1000g/4次 -> floor(4800/1000*4) = 19
        var multiMid = new ItemSpec(205, 1, 1, 1000, 0, 4, 0);
        CheckEqual(StackEligibility.ComputeUseTimesMergeCap(multiMid, capOn), 19, "WeightCap_MultiUse_1000g_4Uses_Is19");

        // 多次品超过 4800g：6000g/4次 -> floor(3.2)=3 -> 保底 unitUses=4
        var multiHeavy = new ItemSpec(206, 1, 1, 6000, 0, 4, 0);
        CheckEqual(StackEligibility.ComputeUseTimesMergeCap(multiHeavy, capOn), 4, "WeightCap_MultiUse_6000g_FloorsAtUnitUses");

        // 多次品同时受 MaxStackCount*UseTimes 与 4800g 双重约束（取小）
        var multiLight = new ItemSpec(207, 1, 1, 200, 0, 4, 0);
        CheckEqual(StackEligibility.ComputeUseTimesMergeCap(multiLight, capOnSmallMax), 12, "WeightCap_MultiUse_CountCapWins");
    }

    private static void TestShelfLifeCrossTimeScale()
    {
        // BaseRemainingHours：常温与冰箱倍率换算
        float remAmbient = ShelfLifeMath.BaseRemainingHours(100, 20, 0.5f, 1.0f, 110.0f);
        CheckNear(remAmbient, 10.5f, 0.001f, "ShelfLife_BaseRem_Ambient");

        float remFridge = ShelfLifeMath.BaseRemainingHours(100, 20, 0.25f, 2.0f, 110.0f);
        CheckNear(remFridge, 20.5f, 0.001f, "ShelfLife_BaseRem_Fridge2x");

        // TimeScale <= 0 安全降级为 1.0，不除零
        float remZeroScale = ShelfLifeMath.BaseRemainingHours(100, 20, 0.5f, 0.0f, 110.0f);
        CheckNear(remZeroScale, 10.5f, 0.001f, "ShelfLife_BaseRem_ZeroScaleSafe");

        // Within1Day 阈值判定（在 TimeScale=1 基准小时下比较 <= 24h）
        Check(ShelfLifeMath.CanMergePerishable(50.0f, 26.1f, PerishableLifeRule.Within1Day), "Within1Day_23_9h_Allowed");
        Check(ShelfLifeMath.CanMergePerishable(50.0f, 26.0f, PerishableLifeRule.Within1Day), "Within1Day_24_0h_Allowed");
        Check(!ShelfLifeMath.CanMergePerishable(50.0f, 25.9f, PerishableLifeRule.Within1Day), "Within1Day_24_1h_Rejected");
        Check(ShelfLifeMath.CanMergePerishable(100.0f, 10.0f, PerishableLifeRule.WeightedAverage), "WeightedAverage_AnyGap_Allowed");
        Check(ShelfLifeMath.CanMergePerishable(100.0f, 10.0f, PerishableLifeRule.Shortest), "Shortest_AnyGap_Allowed");
        Check(ShelfLifeMath.CanMergePerishable(100.0f, 10.0f, PerishableLifeRule.Longest), "Longest_AnyGap_Allowed");

        // 跨容器（冰箱 dst TimeScale=2.0 + 常温 src TimeScale=1.0）加权平均合并（权重 3:1）
        // now=110.0f:
        // dst: start=100, left=30, frac=0.0, scale=2.0 -> localRem=20h -> baseRem=40h
        // src: start=105, left=25, frac=0.0, scale=1.0 -> localRem=20h -> baseRem=20h
        // weighted avg = (3*40 + 1*20) / 4 = 35h -> back to fridge(2.0): targetRem = 17.5h -> absExpire = 127.5
        var dstFridge = new ShelfLifeSample(100, 30, 0.0f, 2.0f, 72);
        var srcAmbient = new ShelfLifeSample(105, 25, 0.0f, 1.0f, 48);
        var mergedAvg = ShelfLifeMath.Merge(dstFridge, 3, srcAmbient, 1, 110.0f, PerishableLifeRule.WeightedAverage);
        float conservedAvg = ShelfLifeMath.BaseRemainingHours(dstFridge.StartTime, mergedAvg.TimeLeft, mergedAvg.TimeLeftFrac, dstFridge.TimeScale, 110.0f);
        CheckNear(conservedAvg, 35.0f, 0.001f, "Merge_CrossScale_WeightedAvg_Conserved");
        Check(mergedAvg.TimeLeftFrac >= 0.0f && mergedAvg.TimeLeftFrac < 1.0f, "Merge_CrossScale_WeightedAvg_FracInRange");
        CheckEqual(mergedAvg.TimeLeft, 27, "Merge_CrossScale_WeightedAvg_TimeLeft");
        CheckNear(mergedAvg.TimeLeftFrac, 0.5f, 0.001f, "Merge_CrossScale_WeightedAvg_Frac");
        CheckEqual(mergedAvg.OriginalTimeLeft, 66, "Merge_CrossScale_WeightedAvg_OrigLeft");

        // Shortest：取小（20h 基准 -> 冰箱 10h -> absExpire=120 -> TimeLeft=20, Frac=0）
        var mergedShort = ShelfLifeMath.Merge(dstFridge, 3, srcAmbient, 1, 110.0f, PerishableLifeRule.Shortest);
        float conservedShort = ShelfLifeMath.BaseRemainingHours(dstFridge.StartTime, mergedShort.TimeLeft, mergedShort.TimeLeftFrac, dstFridge.TimeScale, 110.0f);
        CheckNear(conservedShort, 20.0f, 0.001f, "Merge_CrossScale_Shortest_Conserved");
        CheckEqual(mergedShort.OriginalTimeLeft, 48, "Merge_CrossScale_Shortest_OrigLeft");

        // Longest：取大（40h 基准 -> 冰箱 20h -> absExpire=130 -> TimeLeft=30, Frac=0）
        var mergedLong = ShelfLifeMath.Merge(dstFridge, 3, srcAmbient, 1, 110.0f, PerishableLifeRule.Longest);
        float conservedLong = ShelfLifeMath.BaseRemainingHours(dstFridge.StartTime, mergedLong.TimeLeft, mergedLong.TimeLeftFrac, dstFridge.TimeScale, 110.0f);
        CheckNear(conservedLong, 40.0f, 0.001f, "Merge_CrossScale_Longest_Conserved");
        CheckEqual(mergedLong.OriginalTimeLeft, 72, "Merge_CrossScale_Longest_OrigLeft");

        // Within1Day 合并策略同加权平均
        var merged1Day = ShelfLifeMath.Merge(dstFridge, 3, srcAmbient, 1, 110.0f, PerishableLifeRule.Within1Day);
        CheckEqual(merged1Day.TimeLeft, mergedAvg.TimeLeft, "Merge_Within1Day_MatchesWeightedAvg_TimeLeft");
        CheckNear(merged1Day.TimeLeftFrac, mergedAvg.TimeLeftFrac, 0.001f, "Merge_Within1Day_MatchesWeightedAvg_Frac");

        // 跨容器 Within1Day 必须先换算到 TimeScale=1 基准再比较（避免冰箱本地 20h 与常温 15.5h 误判为只差 4.5h）
        float fridge40h = ShelfLifeMath.BaseRemainingHours(100, 30, 0.0f, 2.0f, 110.0f);
        float ambient16_5h = ShelfLifeMath.BaseRemainingHours(100, 26, 0.5f, 1.0f, 110.0f);
        float ambient15_5h = ShelfLifeMath.BaseRemainingHours(100, 25, 0.5f, 1.0f, 110.0f);
        Check(ShelfLifeMath.CanMergePerishable(fridge40h, ambient16_5h, PerishableLifeRule.Within1Day), "Within1Day_CrossScale_23_5h_Allowed");
        Check(!ShelfLifeMath.CanMergePerishable(fridge40h, ambient15_5h, PerishableLifeRule.Within1Day), "Within1Day_CrossScale_24_5h_Rejected");

        // 浮点边界：frac 接近 1.0 舍入进位时必须保持 frac ∈ [0, 1) 且剩余小时守恒
        var nearIntDst = new ShelfLifeSample(100, 10, 0.0f, 1.0f, 72);
        var nearIntSrc = new ShelfLifeSample(100, 11, 0.0f, 1.0f, 72);
        var mergedCarry = ShelfLifeMath.Merge(nearIntDst, 1, nearIntSrc, 100000000, 100.0f, PerishableLifeRule.WeightedAverage);
        Check(mergedCarry.TimeLeftFrac >= 0.0f && mergedCarry.TimeLeftFrac < 1.0f, "Merge_FracCarryBoundary_InRange");
        CheckEqual(mergedCarry.TimeLeft, 11, "Merge_FracCarryBoundary_CarriesToInt");

        // 过期项（rem <= 0）与 TimeScale <= 0 与 OriginalTimeLeft 均 <= 0：安全不异常
        var expiredZeroScale = new ShelfLifeSample(100, 5, 0.0f, 0.0f, 0);
        var expiredNegScale = new ShelfLifeSample(100, 2, 0.5f, -1.5f, -1);
        var mergedExp = ShelfLifeMath.Merge(expiredZeroScale, 0, expiredNegScale, -2, 110.0f, PerishableLifeRule.WeightedAverage);
        float conservedExp = ShelfLifeMath.BaseRemainingHours(expiredZeroScale.StartTime, mergedExp.TimeLeft, mergedExp.TimeLeftFrac, 1.0f, 110.0f);
        CheckNear(conservedExp, -6.25f, 0.001f, "Merge_ExpiredAndBadScale_Conserved");
        Check(mergedExp.TimeLeftFrac >= 0.0f && mergedExp.TimeLeftFrac < 1.0f, "Merge_ExpiredAndBadScale_FracInRange");
        CheckEqual(mergedExp.OriginalTimeLeft, 0, "Merge_BothOrigNonPositive_KeepsDst");
    }

    private static void TestWeightRatioEdges()
    {
        // instanceWeight > 0 优先并参与 WeightRatio
        var stackable = new WeightItemSpec(99, 200, 1, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(stackable, 10, 1, 350, 1.0f), 350, "Weight_InstanceWeight_Priority");
        CheckEqual(WeightMath.ComputeActualWeight(stackable, 10, 1, 350, 0.5f), 175, "Weight_InstanceWeight_Scaled");
        CheckEqual(WeightMath.ComputeActualWeight(stackable, 10, 1, 350, 0.0f), 0, "Weight_InstanceWeight_RatioZero");

        // StackLimit > 1 按 itemCount * weight
        CheckEqual(WeightMath.ComputeActualWeight(stackable, 10, 1, 0, 1.0f), 2000, "Weight_StackCount_Linear");
        CheckEqual(WeightMath.ComputeActualWeight(stackable, 0, 1, 0, 1.0f), 200, "Weight_StackCount_ZeroClampsTo1");
        CheckEqual(WeightMath.ComputeActualWeight(stackable, 10, 1, 0, 0.5f), 1000, "Weight_StackCount_HalfRatio");

        // 存量堆叠在 StackLimit 被还原为 1 后（热关总开关或关闭易腐/限重开关）仍按 itemCount * weight 算重
        var restoredLimit1 = new WeightItemSpec(1, 200, 1, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(restoredLimit1, 50, 1, 0, 1.0f), 10000, "Weight_RestoredLimit1_Count50_Ratio1_Is50x");
        CheckEqual(WeightMath.ComputeBaseWeight(restoredLimit1, 50, 1, 0), 10000, "Weight_RestoredLimit1_Count50_Base_Is50x");
        CheckEqual(WeightMath.ComputeActualWeight(restoredLimit1, 50, 1, 0, 0.5f), 5000, "Weight_RestoredLimit1_Count50_HalfRatio");

        // CutProductId > 0 按 useTimes 比例
        var cuttable = new WeightItemSpec(1, 1000, 4, 9001, false);
        CheckEqual(WeightMath.ComputeActualWeight(cuttable, 1, 2, 0, 1.0f), 500, "Weight_CutProduct_Half");
        CheckEqual(WeightMath.ComputeActualWeight(cuttable, 1, 0, 0, 1.0f), 0, "Weight_CutProduct_ZeroUses");

        // 多次品合并超额 useTimes > cfg.UseTimes 线性算重（修复原版封顶 1 份重）
        var multiBottle = new WeightItemSpec(1, 500, 4, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(multiBottle, 1, 8, 0, 1.0f), 1000, "Weight_MultiUse_Merged8Of4_Is2x");
        CheckEqual(WeightMath.ComputeActualWeight(multiBottle, 1, 6, 0, 1.0f), 750, "Weight_MultiUse_Merged6Of4_Linear");
        CheckEqual(WeightMath.ComputeActualWeight(multiBottle, 1, 8, 0, 0.5f), 500, "Weight_MultiUse_Merged8Of4_HalfRatio");

        // 多次品未满 0 < useTimes < cfg.UseTimes && !KeepWeightOnUse：100g 阶梯最低 100g
        CheckEqual(WeightMath.ComputeActualWeight(multiBottle, 1, 3, 0, 1.0f), 400, "Weight_MultiUse_3Of4_Step400");
        CheckEqual(WeightMath.ComputeActualWeight(multiBottle, 1, 2, 0, 1.0f), 300, "Weight_MultiUse_2Of4_Step300");
        CheckEqual(WeightMath.ComputeActualWeight(multiBottle, 1, 1, 0, 1.0f), 100, "Weight_MultiUse_1Of4_StepMin100");

        // 喝半口绝不变重（weight=560, 99/100 阶梯取整会是 600，必须封顶 560）
        var edgeCapBottle = new WeightItemSpec(1, 560, 100, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(edgeCapBottle, 1, 99, 0, 1.0f), 560, "Weight_MultiUse_StepNeverExceedsFull");

        // 小于 100g 的多次品按比例减重（绝不抬到 100g，最低 1g）
        var tinyMulti = new WeightItemSpec(1, 40, 4, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(tinyMulti, 1, 2, 0, 1.0f), 20, "Weight_TinyMultiUse_Proportional");
        var ultraTinyMulti = new WeightItemSpec(1, 5, 10, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(ultraTinyMulti, 1, 1, 0, 1.0f), 1, "Weight_UltraTinyMultiUse_FloorsAt1");

        // KeepWeightOnUse == true 保持原重
        var keepWeight = new WeightItemSpec(1, 500, 4, 0, true);
        CheckEqual(WeightMath.ComputeActualWeight(keepWeight, 1, 1, 0, 1.0f), 500, "Weight_KeepWeightOnUse_StaysFull");

        // WeightRatio 边界：0 严格返 0；极小正比例且 baseWeight > 0 保底 1g；原重 0 恒返 0
        var lightItem = new WeightItemSpec(1, 10, 1, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(lightItem, 1, 1, 0, 0.0f), 0, "WeightRatio_Zero_Returns0");
        CheckEqual(WeightMath.ComputeActualWeight(lightItem, 1, 1, 0, 0.01f), 1, "WeightRatio_TinyPositive_FloorsAt1");
        CheckEqual(WeightMath.ComputeActualWeight(multiBottle, 1, 4, 0, 0.01f), 5, "WeightRatio_0_01_On500g_Is5");

        var zeroWeight = new WeightItemSpec(99, 0, 1, 0, false);
        CheckEqual(WeightMath.ComputeActualWeight(zeroWeight, 50, 1, 0, 0.0f), 0, "WeightRatio_ZeroBase_Ratio0");
        CheckEqual(WeightMath.ComputeActualWeight(zeroWeight, 50, 1, 0, 1.0f), 0, "WeightRatio_ZeroBase_Ratio1");
        CheckEqual(WeightMath.ComputeActualWeight(zeroWeight, 50, 1, 0, 2.5f), 0, "WeightRatio_ZeroBase_Ratio2_5");
    }

    private static void TestSplitPlanClampAndReject()
    {
        // 数量拆分：正常拆 1 与拆 9
        var p1 = SplitMath.TryPlan(itemCount: 10, useTimes: 1, cfgUseTimes: 1, allowMultiUseMerge: false, requestedQty: 1);
        Check(p1.Valid, "Split_Count10_Req1_Valid");
        Check(!p1.IsUseTimesSplit, "Split_Count10_Req1_NotUseTimes");
        CheckEqual(p1.SplitQty, 1, "Split_Count10_Req1_Qty");
        CheckEqual(p1.Remaining, 9, "Split_Count10_Req1_Rem");

        var p9 = SplitMath.TryPlan(itemCount: 10, useTimes: 1, cfgUseTimes: 1, allowMultiUseMerge: false, requestedQty: 9);
        Check(p9.Valid, "Split_Count10_Req9_Valid");
        CheckEqual(p9.SplitQty, 9, "Split_Count10_Req9_Qty");
        CheckEqual(p9.Remaining, 1, "Split_Count10_Req9_Rem");

        // 数量拆分非法边界：单件不可拆、req<=0、req>=total（杜绝 ItemCount==0 僵尸）
        Check(!SplitMath.TryPlan(1, 1, 1, false, 1).Valid, "Split_Count1_Req1_Rejected");
        Check(!SplitMath.TryPlan(10, 1, 1, false, 0).Valid, "Split_Count10_Req0_Rejected");
        Check(!SplitMath.TryPlan(10, 1, 1, false, -3).Valid, "Split_Count10_ReqNeg_Rejected");
        Check(!SplitMath.TryPlan(10, 1, 1, false, 10).Valid, "Split_Count10_Req10_Rejected");
        Check(!SplitMath.TryPlan(10, 1, 1, false, 15).Valid, "Split_Count10_Req15_Rejected");
        Check(!SplitMath.TryPlan(0, 8, 4, true, 1).Valid, "Split_Count0_Rejected");

        // 多次品拆次数：useTimes=8, cfgUseTimes=4, allowMultiUseMerge=true
        var u1 = SplitMath.TryPlan(itemCount: 1, useTimes: 8, cfgUseTimes: 4, allowMultiUseMerge: true, requestedQty: 1);
        Check(u1.Valid, "Split_Use8Of4_Req1_Valid");
        Check(u1.IsUseTimesSplit, "Split_Use8Of4_Req1_IsUseTimes");
        CheckEqual(u1.SplitQty, 1, "Split_Use8Of4_Req1_Qty");
        CheckEqual(u1.Remaining, 7, "Split_Use8Of4_Req1_Rem");
        CheckEqual(u1.NewMaxUseTimes, 4, "Split_Use8Of4_Req1_NewMax4");
        CheckEqual(u1.SrcMaxUseTimes, 7, "Split_Use8Of4_Req1_SrcMax7");

        var u4 = SplitMath.TryPlan(itemCount: 1, useTimes: 8, cfgUseTimes: 4, allowMultiUseMerge: true, requestedQty: 4);
        Check(u4.Valid, "Split_Use8Of4_Req4_Valid");
        Check(u4.IsUseTimesSplit, "Split_Use8Of4_Req4_IsUseTimes");
        CheckEqual(u4.SplitQty, 4, "Split_Use8Of4_Req4_Qty");
        CheckEqual(u4.Remaining, 4, "Split_Use8Of4_Req4_Rem");
        CheckEqual(u4.NewMaxUseTimes, 4, "Split_Use8Of4_Req4_NewMax4");
        CheckEqual(u4.SrcMaxUseTimes, 4, "Split_Use8Of4_Req4_SrcMax4");

        var u5 = SplitMath.TryPlan(itemCount: 1, useTimes: 8, cfgUseTimes: 4, allowMultiUseMerge: true, requestedQty: 5);
        Check(u5.Valid, "Split_Use8Of4_Req5_Valid");
        Check(u5.IsUseTimesSplit, "Split_Use8Of4_Req5_IsUseTimes");
        CheckEqual(u5.SplitQty, 5, "Split_Use8Of4_Req5_Qty");
        CheckEqual(u5.Remaining, 3, "Split_Use8Of4_Req5_Rem");
        CheckEqual(u5.NewMaxUseTimes, 5, "Split_Use8Of4_Req5_NewMax5");
        CheckEqual(u5.SrcMaxUseTimes, 4, "Split_Use8Of4_Req5_SrcMax4");

        // 多次品拆次数非法边界：开关关、仅剩 1 次、单次表项、无限次、越界（杜绝 UseTimes==0 僵尸）
        Check(!SplitMath.TryPlan(1, 8, 4, false, 1).Valid, "Split_Use8Of4_Disabled_Rejected");
        Check(!SplitMath.TryPlan(1, 1, 4, true, 1).Valid, "Split_Use1Of4_Rejected");
        Check(!SplitMath.TryPlan(1, 8, 1, true, 1).Valid, "Split_Use8OfCfg1_Rejected");
        Check(!SplitMath.TryPlan(1, -1, 4, true, 1).Valid, "Split_InfiniteUse_Rejected");
        Check(!SplitMath.TryPlan(1, 8, 4, true, 0).Valid, "Split_Use8Of4_Req0_Rejected");
        Check(!SplitMath.TryPlan(1, 8, 4, true, 8).Valid, "Split_Use8Of4_Req8_Rejected");
        Check(!SplitMath.TryPlan(1, 8, 4, true, 12).Valid, "Split_Use8Of4_Req12_Rejected");

        // UseTimes == -1 堆叠件支持按件数拆分；单件不可按次数拆分
        var infCount = SplitMath.TryPlan(itemCount: 10, useTimes: -1, cfgUseTimes: -1, allowMultiUseMerge: false, requestedQty: 3);
        Check(infCount.Valid && !infCount.IsUseTimesSplit && infCount.SplitQty == 3 && infCount.Remaining == 7, "Split_InfUseCountStack_Valid");
        Check(!SplitMath.TryPlan(1, -1, -1, true, 1).Valid, "Split_InfUseSingle_Rejected");

        // 数量 > 1 时优先按数量拆（不走次数拆）
        var both = SplitMath.TryPlan(itemCount: 3, useTimes: 4, cfgUseTimes: 4, allowMultiUseMerge: true, requestedQty: 1);
        Check(both.Valid && !both.IsUseTimesSplit, "Split_CountPriorityOverUseTimes");
        CheckEqual(both.Remaining, 2, "Split_CountPriority_Rem");

        // 连续拆 1 闭环：数量 3 -> 2 -> 1 -> 拒绝；多次品 3 -> 2 -> 1 -> 拒绝
        int curCount = 3;
        for (int step = 1; step <= 2; step++)
        {
            var p = SplitMath.TryPlan(curCount, 1, 1, false, 1);
            Check(p.Valid && !p.IsUseTimesSplit && p.SplitQty == 1, $"Split_LoopCount_Step{step}_Valid");
            curCount = p.Remaining;
        }
        CheckEqual(curCount, 1, "Split_LoopCount_EndsAt1");
        Check(!SplitMath.TryPlan(curCount, 1, 1, false, 1).Valid, "Split_LoopCount_At1_Rejected");

        int curUses = 3;
        for (int step = 1; step <= 2; step++)
        {
            var p = SplitMath.TryPlan(1, curUses, 4, true, 1);
            Check(p.Valid && p.IsUseTimesSplit && p.SplitQty == 1 && p.NewMaxUseTimes == 4 && p.SrcMaxUseTimes == 4,
                $"Split_LoopUse_Step{step}_Valid");
            curUses = p.Remaining;
        }
        CheckEqual(curUses, 1, "Split_LoopUse_EndsAt1");
        Check(!SplitMath.TryPlan(1, curUses, 4, true, 1).Valid, "Split_LoopUse_At1_Rejected");
    }

    private static void TestDynamicMultiUseAndLegacyNormalize()
    {
        var disabled = new StackSettings(enabled: false, allowMultiUseMerge: true, allowPerishableStack: true);
        var multiOn = new StackSettings(allowMultiUseMerge: true, allowPerishableStack: false);
        var perishOn = new StackSettings(allowMultiUseMerge: false, allowPerishableStack: true);
        var bothOn = new StackSettings(maxStackCount: 99, removeWeightCap: true, allowMultiUseMerge: true, allowPerishableStack: true);
        var bothOnWeightCap = new StackSettings(maxStackCount: 99, removeWeightCap: false, allowMultiUseMerge: true, allowPerishableStack: true);

        // 动态多次数物品识别（如乱炖：Config.UseTimes=1，但实例 UseTimes/MaxUseTimes=3）
        Check(StackEligibility.IsDynamicMultiUse(1, 3, 3, false), "DynMulti_Stew3Of3_True");
        Check(StackEligibility.IsDynamicMultiUse(1, 1, 3, false), "DynMulti_Stew1Of3_True");
        Check(!StackEligibility.IsDynamicMultiUse(1, 1, 1, false), "DynMulti_SingleUse1Of1_False");
        Check(!StackEligibility.IsDynamicMultiUse(4, 4, 4, false), "DynMulti_StaticMulti4Of4_False");
        Check(!StackEligibility.IsDynamicMultiUse(1, -1, 0, true), "DynMulti_Infinite_False");

        // ClassifyInstance：动态多次数绝不落入 CountStack
        var stew = new ItemSpec(12770, 1, 1, 500, 3, 1, 0);
        CheckEqual(StackEligibility.ClassifyInstance(stew, 3, 3, false, bothOn), StackMode.UseTimesMerge, "DynMulti_Classify_Stew3Of3_BothOn");
        CheckEqual(StackEligibility.ClassifyInstance(stew, 1, 3, false, bothOn), StackMode.UseTimesMerge, "DynMulti_Classify_Stew1Of3_BothOn");
        CheckEqual(StackEligibility.ClassifyInstance(stew, 1, 1, false, bothOn), StackMode.CountStack, "DynMulti_Classify_Single1Of1_BothOn");
        CheckEqual(StackEligibility.ClassifyInstance(stew, 3, 3, false, perishOn), StackMode.Excluded, "DynMulti_Classify_MultiOff_NeverCountStack");
        CheckEqual(StackEligibility.ClassifyInstance(stew, 1, 1, false, perishOn), StackMode.CountStack, "DynMulti_Classify_Single_PerishOn");
        CheckEqual(StackEligibility.ClassifyInstance(stew, 3, 3, false, multiOn), StackMode.Excluded, "DynMulti_Classify_PerishOff_Excluded");
        CheckEqual(StackEligibility.ClassifyInstance(stew, 3, 3, false, disabled), StackMode.Excluded, "DynMulti_Classify_Disabled_Excluded");

        // 有效单份次数与合堆上限
        CheckEqual(StackEligibility.EffectiveUnitUses(1, 3, 3), 3, "DynMulti_UnitUses_3Of3");
        CheckEqual(StackEligibility.EffectiveUnitUses(1, 1, 3), 3, "DynMulti_UnitUses_1Of3");
        CheckEqual(StackEligibility.EffectiveUnitUses(4, 2, 4), 4, "DynMulti_UnitUses_StaticCfg4");
        CheckEqual(StackEligibility.EffectiveUnitUses(1, 1, 1), 1, "DynMulti_UnitUses_Single1");
        CheckEqual(StackEligibility.ComputeInstanceUseTimesMergeCap(stew, 3, bothOn), 297, "DynMulti_Cap_99x3");
        CheckEqual(StackEligibility.ComputeInstanceUseTimesMergeCap(stew, 3, bothOnWeightCap), 28, "DynMulti_Cap_4800gWeightCap");
        CheckEqual(StackEligibility.ComputeInstanceUseTimesMergeCap(stew, 3, perishOn), 3, "DynMulti_Cap_MultiOff_Unit3");

        // 历史错误按份堆叠恢复规划（3 份 × 3/3 次 -> 1 份 × 9/9 次）
        Check(StackEligibility.TryPlanLegacyMultiUseNormalize(3, 3, 3, false, out int nUses, out int nMax), "LegacyNorm_3x3_Valid");
        CheckEqual(nUses, 9, "LegacyNorm_3x3_NextUses9");
        CheckEqual(nMax, 9, "LegacyNorm_3x3_NextMax9");

        Check(StackEligibility.TryPlanLegacyMultiUseNormalize(2, 2, 3, false, out nUses, out nMax), "LegacyNorm_2x2of3_Valid");
        CheckEqual(nUses, 4, "LegacyNorm_2x2of3_NextUses4");
        CheckEqual(nMax, 4, "LegacyNorm_2x2of3_NextMax4");

        Check(!StackEligibility.TryPlanLegacyMultiUseNormalize(1, 9, 9, false, out _, out _), "LegacyNorm_SingleStack_Noop");
        Check(!StackEligibility.TryPlanLegacyMultiUseNormalize(5, 1, 1, false, out _, out _), "LegacyNorm_NormalCountStack_Noop");
        Check(!StackEligibility.TryPlanLegacyMultiUseNormalize(5, -1, 0, true, out _, out _), "LegacyNorm_Infinite_Noop");
        Check(!StackEligibility.TryPlanLegacyMultiUseNormalize(int.MaxValue, 3, 3, false, out _, out _), "LegacyNorm_Overflow_Rejected");

        // 动态多次数按次拆分（cfgUseTimes=1, itemMaxUseTimes=9）
        var ds3 = SplitMath.TryPlan(itemCount: 1, useTimes: 9, cfgUseTimes: 1, allowMultiUseMerge: true, requestedQty: 3, itemMaxUseTimes: 9);
        Check(ds3.Valid && ds3.IsUseTimesSplit, "Split_DynStew9_Req3_Valid");
        CheckEqual(ds3.SplitQty, 3, "Split_DynStew9_Req3_Qty");
        CheckEqual(ds3.Remaining, 6, "Split_DynStew9_Req3_Rem");
        CheckEqual(ds3.NewMaxUseTimes, 3, "Split_DynStew9_Req3_NewMax3");
        CheckEqual(ds3.SrcMaxUseTimes, 6, "Split_DynStew9_Req3_SrcMax6");

        var ds1 = SplitMath.TryPlan(itemCount: 1, useTimes: 9, cfgUseTimes: 1, allowMultiUseMerge: true, requestedQty: 1, itemMaxUseTimes: 9);
        Check(ds1.Valid && ds1.IsUseTimesSplit && ds1.SplitQty == 1 && ds1.Remaining == 8 && ds1.NewMaxUseTimes == 1 && ds1.SrcMaxUseTimes == 8,
            "Split_DynStew9_Req1_Valid");

        Check(!SplitMath.TryPlan(1, 9, 1, false, 3, itemMaxUseTimes: 9).Valid, "Split_DynStew9_Disabled_Rejected");
        Check(!SplitMath.TryPlan(1, 1, 1, true, 1, itemMaxUseTimes: 3).Valid, "Split_DynStew1Of3_Rejected");
        Check(!SplitMath.TryPlan(1, 9, 1, true, 9, itemMaxUseTimes: 9).Valid, "Split_DynStew9_ReqAll_Rejected");
    }

    private static void TestAnimalStateMatchAndHusbandrySafety()
    {
        // 成体：野生/笼出（忽略寿命、留种、谱系号）只要性状与生病一致即允许合并
        var wildRabbit = AnimalStateMatch.BuildKey(AnimalKind.Adult, traits: 0, sick: 0, grow: 0f, hasState: false, liveItemId: 0, defaultBabyLiveItemId: 0, eggBreed: 0);
        var penRabbitA = AnimalStateMatch.BuildKey(AnimalKind.Adult, traits: 0, sick: 0, grow: 1f, hasState: true, liveItemId: 30014, defaultBabyLiveItemId: 0, eggBreed: 0);
        var penRabbitBig1 = AnimalStateMatch.BuildKey(AnimalKind.Adult, traits: 1, sick: 0, grow: 1f, hasState: true, liveItemId: 30014, defaultBabyLiveItemId: 0, eggBreed: 0);
        var penRabbitBig2 = AnimalStateMatch.BuildKey(AnimalKind.Adult, traits: 1, sick: 0, grow: 1f, hasState: true, liveItemId: 30014, defaultBabyLiveItemId: 0, eggBreed: 0);
        var sickFishA = AnimalStateMatch.BuildKey(AnimalKind.Adult, traits: 0, sick: 2, grow: 1f, hasState: true, liveItemId: 30033, defaultBabyLiveItemId: 0, eggBreed: 0);
        var sickFishB = AnimalStateMatch.BuildKey(AnimalKind.Adult, traits: 0, sick: 2, grow: 1f, hasState: true, liveItemId: 30033, defaultBabyLiveItemId: 0, eggBreed: 0);
        var healthyFish = AnimalStateMatch.BuildKey(AnimalKind.Adult, traits: 0, sick: 0, grow: 1f, hasState: true, liveItemId: 30033, defaultBabyLiveItemId: 0, eggBreed: 0);

        Check(AnimalStateMatch.AreCompatible(wildRabbit, penRabbitA), "Animal_AdultWildAndPen_Compatible");
        Check(AnimalStateMatch.AreCompatible(penRabbitBig1, penRabbitBig2), "Animal_AdultSameTrait_Compatible");
        Check(!AnimalStateMatch.AreCompatible(penRabbitA, penRabbitBig1), "Animal_AdultDiffTrait_Rejected");
        Check(AnimalStateMatch.AreCompatible(sickFishA, sickFishB), "Animal_AdultSameSick_Compatible");
        Check(!AnimalStateMatch.AreCompatible(healthyFish, sickFishA), "Animal_AdultHealthyVsSick_Rejected");

        // 幼崽：需成长百分比与成年变种一致
        var babyWild = AnimalStateMatch.BuildKey(AnimalKind.Baby, 0, 0, 0f, false, 0, 30087, 0);
        var babyPen0 = AnimalStateMatch.BuildKey(AnimalKind.Baby, 0, 0, 0f, true, 30087, 30087, 0);
        var babyPen60 = AnimalStateMatch.BuildKey(AnimalKind.Baby, 0, 0, 0.6f, true, 30087, 30087, 0);
        var babyPen60DiffVar = AnimalStateMatch.BuildKey(AnimalKind.Baby, 0, 0, 0.6f, true, 30014, 30087, 0);

        Check(AnimalStateMatch.AreCompatible(babyWild, babyPen0), "Animal_BabyWildAndPen0SameVar_Compatible");
        Check(!AnimalStateMatch.AreCompatible(babyPen0, babyPen60), "Animal_BabyDiffGrow_Rejected");
        Check(!AnimalStateMatch.AreCompatible(babyPen60, babyPen60DiffVar), "Animal_BabyDiffVariant_Rejected");

        // 蛋：普通野生蛋与普通笼出蛋一致；变异蛋需性状与品种一致
        var shopEgg = AnimalStateMatch.BuildKey(AnimalKind.Egg, 0, 0, 0f, false, 0, 0, 0);
        var penEgg = AnimalStateMatch.BuildKey(AnimalKind.Egg, 0, 0, 0f, true, 0, 0, 0);
        var breedEggA = AnimalStateMatch.BuildKey(AnimalKind.Egg, 4, 0, 0f, true, 0, 0, 12);
        var breedEggB = AnimalStateMatch.BuildKey(AnimalKind.Egg, 4, 0, 0f, true, 0, 0, 12);
        var breedEggOther = AnimalStateMatch.BuildKey(AnimalKind.Egg, 4, 0, 0f, true, 0, 0, 13);

        Check(AnimalStateMatch.AreCompatible(shopEgg, penEgg), "Animal_OrdinaryShopAndPenEgg_Compatible");
        Check(AnimalStateMatch.AreCompatible(breedEggA, breedEggB), "Animal_SameBreedEgg_Compatible");
        Check(!AnimalStateMatch.AreCompatible(penEgg, breedEggA), "Animal_PlainVsBreedEgg_Rejected");
        Check(!AnimalStateMatch.AreCompatible(breedEggA, breedEggOther), "Animal_DiffBreedEgg_Rejected");

        // 整只满次、完整度与入笼原地扣减
        CheckEqual(AnimalStateMatch.ComputeLiveUnitUses(4, 0), 4, "Husbandry_UnitUses_NormalRabbit4");
        CheckEqual(AnimalStateMatch.ComputeLiveUnitUses(4, AnimalStateMatch.TraitBigMask), 8, "Husbandry_UnitUses_TraitBigRabbit8");

        Check(!AnimalStateMatch.IsIntactMergedLive(3, 4, 4, 0), "Husbandry_Intact_UnmergedUsed3Of4_False");
        Check(!AnimalStateMatch.IsIntactMergedLive(4, 4, 4, 0), "Husbandry_Intact_UnmergedFull4Of4_FalseForModOverride");
        Check(AnimalStateMatch.IsIntactMergedLive(7, 8, 4, 0), "Husbandry_Intact_Merged7Of8_True");
        Check(!AnimalStateMatch.IsIntactMergedLive(3, 8, 4, 0), "Husbandry_Intact_Merged3Of8_False");
        Check(AnimalStateMatch.IsIntactMergedLive(15, 16, 4, AnimalStateMatch.TraitBigMask), "Husbandry_Intact_TraitBig15Of16_True");
        Check(!AnimalStateMatch.IsIntactMergedLive(7, 16, 4, AnimalStateMatch.TraitBigMask), "Husbandry_Intact_TraitBig7Of16_False");

        Check(AnimalStateMatch.TryPlanHusbandryPutDeduction(1, 8, 4, 0, out int uNext, out int uMax), "Husbandry_Put8Of4_Deducts");
        CheckEqual(uNext, 4, "Husbandry_Put8Of4_NextUses4");
        CheckEqual(uMax, 4, "Husbandry_Put8Of4_NextMax4");

        Check(AnimalStateMatch.TryPlanHusbandryPutDeduction(1, 7, 4, 0, out uNext, out uMax), "Husbandry_Put7Of4_Deducts");
        CheckEqual(uNext, 3, "Husbandry_Put7Of4_NextUses3");
        CheckEqual(uMax, 4, "Husbandry_Put7Of4_NextMax4");

        Check(!AnimalStateMatch.TryPlanHusbandryPutDeduction(1, 4, 4, 0, out _, out _), "Husbandry_Put4Of4_FallthroughVanilla");
        Check(AnimalStateMatch.TryPlanHusbandryPutDeduction(1, 16, 4, AnimalStateMatch.TraitBigMask, out uNext, out uMax), "Husbandry_PutBig16Of8_Deducts");
        CheckEqual(uNext, 8, "Husbandry_PutBig16Of8_NextUses8");
        CheckEqual(uMax, 8, "Husbandry_PutBig16Of8_NextMax8");
        Check(!AnimalStateMatch.TryPlanHusbandryPutDeduction(1, 8, 4, AnimalStateMatch.TraitBigMask, out _, out _), "Husbandry_PutBig8Of8_FallthroughVanilla");
        Check(!AnimalStateMatch.TryPlanHusbandryPutDeduction(5, 1, 1, 0, out _, out _), "Husbandry_PutCountStack_FallthroughVanilla");

        // 养殖动物合堆默认开关与寿命合并策略
        var defSettings = new StackSettings();
        Check(!defSettings.AllowAnimalStateMerge, "Settings_AllowAnimalStateMerge_DefaultFalse");
        CheckEqual(defSettings.AnimalLifeRule, AnimalLifeRule.WeightedAverage, "Settings_AnimalLifeRule_DefaultWeightedAvg");

        CheckNear(AnimalStateMatch.MergeLifeDays(48f, 4, 44f, 4, AnimalLifeRule.WeightedAverage), 46f, 0.001f, "AnimalLife_WeightedAvg_48And44_Is46");
        CheckNear(AnimalStateMatch.MergeLifeDays(48f, 8, 44f, 4, AnimalLifeRule.WeightedAverage), 46.667f, 0.01f, "AnimalLife_WeightedAvg_Weight2To1");
        CheckNear(AnimalStateMatch.MergeLifeDays(48f, 4, 44f, 4, AnimalLifeRule.Shortest), 44f, 0.001f, "AnimalLife_Shortest_Is44");
        CheckNear(AnimalStateMatch.MergeLifeDays(48f, 4, 44f, 4, AnimalLifeRule.Longest), 48f, 0.001f, "AnimalLife_Longest_Is48");
        CheckNear(AnimalStateMatch.MergeLifeDays(0f, 4, 48f, 4, AnimalLifeRule.WeightedAverage), 48f, 0.001f, "AnimalLife_WildDstPenSrc_Takes48");
        CheckNear(AnimalStateMatch.MergeLifeDays(48f, 4, 0f, 4, AnimalLifeRule.Shortest), 48f, 0.001f, "AnimalLife_PenDstWildSrc_Keeps48");
        CheckNear(AnimalStateMatch.MergeLifeDays(0f, 4, 0f, 4, AnimalLifeRule.WeightedAverage), 0f, 0.001f, "AnimalLife_BothWild_Stays0");

        // Legacy AnimalState 仅替换 bits 17..26 寿命天数，保留性状/生病/成长/留种位不变
        int rabbit48 = 1080135681; // 0x40619001: keep=True, grow=100%, lifeDays=48, flag=1
        int rabbit46 = AnimalStateMatch.ReplaceLegacyLifeDays(rabbit48, 46f);
        CheckEqual((rabbit46 >> 17) & 0x3FF, 46, "AnimalLife_LegacyPack_LifeDays46");
        CheckEqual(rabbit46 & ~(0x3FF << 17), rabbit48 & ~(0x3FF << 17), "AnimalLife_LegacyPack_PreservesOtherBits");
        CheckEqual(AnimalStateMatch.ReplaceLegacyLifeDays(0, 46f), 0, "AnimalLife_LegacyPack_ZeroUntouched");
    }

    private static void TestConsumerMathSafety()
    {
        // 压制机整堆展开：单件不展开，多件按 N-1 份补齐
        CheckEqual(ConsumerMath.ComputeExtraCopies(0), 0, "Compressor_ExtraCopies_0");
        CheckEqual(ConsumerMath.ComputeExtraCopies(1), 0, "Compressor_ExtraCopies_1");
        CheckEqual(ConsumerMath.ComputeExtraCopies(2), 1, "Compressor_ExtraCopies_2");
        CheckEqual(ConsumerMath.ComputeExtraCopies(3), 2, "Compressor_ExtraCopies_3");
        CheckEqual(ConsumerMath.ComputeExtraCopies(999), 998, "Compressor_ExtraCopies_999");

        // 陷阱诱饵判定：堆叠单次件（含已归零旧坏堆）走按件扣减；单件、多次合堆、无限次走原版
        Check(ConsumerMath.ShouldUseCountConsumeForTrapBait(itemCount: 5, useTimes: 1, cfgUses: 1, isInfiniteUse: false), "TrapBait_StackedSingle_CountPath");
        Check(ConsumerMath.ShouldUseCountConsumeForTrapBait(itemCount: 4, useTimes: 0, cfgUses: 1, isInfiniteUse: false), "TrapBait_StackedZeroCorrupted_CountPath");
        Check(!ConsumerMath.ShouldUseCountConsumeForTrapBait(itemCount: 1, useTimes: 1, cfgUses: 1, isInfiniteUse: false), "TrapBait_Single_VanillaPath");
        Check(!ConsumerMath.ShouldUseCountConsumeForTrapBait(itemCount: 1, useTimes: 8, cfgUses: 4, isInfiniteUse: false), "TrapBait_MultiUseMerged_VanillaPath");
        Check(!ConsumerMath.ShouldUseCountConsumeForTrapBait(itemCount: 5, useTimes: -1, cfgUses: -1, isInfiniteUse: true), "TrapBait_Infinite_VanillaPath");

        // 逐次消耗空瓶返还（陷阱/宠物食盆）：2 瓶 4 次合堆共 8 次，仅在 5->4 跨瓶补发 1 次，1->0 留给原版，总计 2 瓶
        int modReturns8 = 0;
        for (int uses = 8; uses >= 1; uses--)
            modReturns8 += ConsumerMath.ComputeExtraReturnAfterSinglePortion(uses, cfgUses: 4, noPackage: false, isInfiniteUse: false);
        CheckEqual(modReturns8, 1, "SinglePortion_Merged8Of4_ModReturns1PlusVanilla1");
        CheckEqual(ConsumerMath.ComputeExtraReturnAfterSinglePortion(5, 4, false, false), 1, "SinglePortion_AtBoundary5To4_Returns1");
        CheckEqual(ConsumerMath.ComputeExtraReturnAfterSinglePortion(4, 4, false, false), 0, "SinglePortion_At4To3_Returns0");
        CheckEqual(ConsumerMath.ComputeExtraReturnAfterSinglePortion(1, 4, false, false), 0, "SinglePortion_At1To0_LeavesToVanilla");

        // 半瓶+满瓶（6 次 = 2 瓶）与 3 瓶（12 次 = 3 瓶）及无包装/无限次保护
        int modReturns6 = 0;
        for (int uses = 6; uses >= 1; uses--)
            modReturns6 += ConsumerMath.ComputeExtraReturnAfterSinglePortion(uses, cfgUses: 4, noPackage: false, isInfiniteUse: false);
        CheckEqual(modReturns6, 1, "SinglePortion_Merged6Of4_ModReturns1PlusVanilla1");

        int modReturns12 = 0;
        for (int uses = 12; uses >= 1; uses--)
            modReturns12 += ConsumerMath.ComputeExtraReturnAfterSinglePortion(uses, cfgUses: 4, noPackage: false, isInfiniteUse: false);
        CheckEqual(modReturns12, 2, "SinglePortion_Merged12Of4_ModReturns2PlusVanilla1");

        CheckEqual(ConsumerMath.ComputeExtraReturnAfterSinglePortion(5, 4, noPackage: true, isInfiniteUse: false), 0, "SinglePortion_NoPackage_Returns0");
        CheckEqual(ConsumerMath.ComputeExtraReturnAfterSinglePortion(5, 4, noPackage: false, isInfiniteUse: true), 0, "SinglePortion_Infinite_Returns0");

        // 鼠笼整格消耗空瓶返还：仅针对 ItemCount==1 且合并超单瓶的多次品补发；堆叠单次品每次只扣 1 件不补发
        CheckEqual(ConsumerMath.ComputeRatCageExtraReturns(itemCount: 1, useTimes: 12, cfgUses: 4), 2, "RatCage_Merged12Of4_Extra2");
        CheckEqual(ConsumerMath.ComputeRatCageExtraReturns(itemCount: 1, useTimes: 6, cfgUses: 4), 1, "RatCage_Merged6Of4_Extra1");
        CheckEqual(ConsumerMath.ComputeRatCageExtraReturns(itemCount: 1, useTimes: 4, cfgUses: 4), 0, "RatCage_Unmerged4Of4_Extra0");
        CheckEqual(ConsumerMath.ComputeRatCageExtraReturns(itemCount: 5, useTimes: 1, cfgUses: 1), 0, "RatCage_CountStack5_Extra0");

        // 酿酒整格消耗空瓶返还：兼顾堆叠件数与多次品合并瓶数
        CheckEqual(ConsumerMath.ComputeWholeSlotExtraReturns(itemCount: 3, useTimes: 1, cfgUses: 1), 2, "Brew_CountStack3_Extra2");
        CheckEqual(ConsumerMath.ComputeWholeSlotExtraReturns(itemCount: 1, useTimes: 8, cfgUses: 4), 1, "Brew_Merged8Of4_Extra1");
        CheckEqual(ConsumerMath.ComputeWholeSlotExtraReturns(itemCount: 1, useTimes: 4, cfgUses: 4), 0, "Brew_Single4Of4_Extra0");

        // 交易估值 MaxUseTimes 归一化：多次品合堆抬高 MaxUseTimes 时压回单件配置次数，避免原版按 useTimes/maxUseTimes 折价
        CheckEqual(ConsumerMath.NormalizeTradeMaxUseTimes(cfgUses: 10, useTimes: 200, maxUseTimes: 200), 10, "TradeMaxUses_Merged200Of10_NormalizedTo10");
        CheckEqual(ConsumerMath.NormalizeTradeMaxUseTimes(cfgUses: 10, useTimes: 5, maxUseTimes: 200), 10, "TradeMaxUses_MergedUsed5Of200_NormalizedTo10");
        CheckEqual(ConsumerMath.NormalizeTradeMaxUseTimes(cfgUses: 10, useTimes: 10, maxUseTimes: 10), 10, "TradeMaxUses_Unmerged10Of10_Kept10");
        CheckEqual(ConsumerMath.NormalizeTradeMaxUseTimes(cfgUses: 10, useTimes: 6, maxUseTimes: 0), 0, "TradeMaxUses_UnsetMax0_Kept0");
        CheckEqual(ConsumerMath.NormalizeTradeMaxUseTimes(cfgUses: 10, useTimes: 0, maxUseTimes: 200), 200, "TradeMaxUses_ZeroUseTimes_KeptOriginal");
        CheckEqual(ConsumerMath.NormalizeTradeMaxUseTimes(cfgUses: 1, useTimes: 1, maxUseTimes: 1), 1, "TradeMaxUses_SingleUseItem_Kept1");
        CheckEqual(ConsumerMath.NormalizeTradeMaxUseTimes(cfgUses: -1, useTimes: -1, maxUseTimes: 0), 0, "TradeMaxUses_InfiniteUse_Kept0");
    }

    private static void TestQuickMoveMath()
    {
        // 单份基准：常规配置表多次品 / 养殖大体型活体 x2 / 动态多次料理（乱炖）
        CheckEqual(QuickMoveMath.ResolveUnitUses(cfgUseTimes: 15, itemMaxUseTimes: 45, isLiveAnimal: false, animalTraits: 0), 15, "UnitUses_RepairParts_15");
        CheckEqual(QuickMoveMath.ResolveUnitUses(cfgUseTimes: 4, itemMaxUseTimes: 16, isLiveAnimal: true, animalTraits: AnimalStateMatch.TraitBigMask), 8, "UnitUses_BigLiveAnimal_8");
        CheckEqual(QuickMoveMath.ResolveUnitUses(cfgUseTimes: 4, itemMaxUseTimes: 12, isLiveAnimal: true, animalTraits: 0), 4, "UnitUses_NormalLiveAnimal_4");
        CheckEqual(QuickMoveMath.ResolveUnitUses(cfgUseTimes: 1, itemMaxUseTimes: 4, isLiveAnimal: false, animalTraits: 0), 4, "UnitUses_DynamicDish4_4");
        CheckEqual(QuickMoveMath.ResolveUnitUses(cfgUseTimes: 1, itemMaxUseTimes: 1, isLiveAnimal: false, animalTraits: 0), 1, "UnitUses_Single_1");

        // 45/45 维修零件（单份 15）→ 拆出 15/15，源堆剩 30/30
        var p45 = QuickMoveMath.PlanMultiUseMove(itemUseTimes: 45, unitUses: 15);
        Check(p45.ShouldSplit, "QuickMove_45Of15_ShouldSplit");
        CheckEqual(p45.MoveUses, 15, "QuickMove_45Of15_Move15");
        CheckEqual(p45.RemainingUses, 30, "QuickMove_45Of15_Rem30");
        CheckEqual(p45.NewMaxUses, 15, "QuickMove_45Of15_NewMax15");
        CheckEqual(p45.SrcMaxUses, 30, "QuickMove_45Of15_SrcMax30");

        // 22/22 维修零件（单份 15）→ 拆出 15/15，源堆剩 7/15（SrcMaxUses 保持单份 15）
        var p22 = QuickMoveMath.PlanMultiUseMove(itemUseTimes: 22, unitUses: 15);
        Check(p22.ShouldSplit, "QuickMove_22Of15_ShouldSplit");
        CheckEqual(p22.MoveUses, 15, "QuickMove_22Of15_Move15");
        CheckEqual(p22.RemainingUses, 7, "QuickMove_22Of15_Rem7");
        CheckEqual(p22.NewMaxUses, 15, "QuickMove_22Of15_NewMax15");
        CheckEqual(p22.SrcMaxUses, 15, "QuickMove_22Of15_SrcMax15");

        // 15/15 单份与 7/15 零头 → 不拆，整件移走
        var p15 = QuickMoveMath.PlanMultiUseMove(itemUseTimes: 15, unitUses: 15);
        Check(!p15.ShouldSplit, "QuickMove_15Of15_WholeMove");
        var p7 = QuickMoveMath.PlanMultiUseMove(itemUseTimes: 7, unitUses: 15);
        Check(!p7.ShouldSplit, "QuickMove_7Of15_WholeMove");

        // 大体型活体 16/16（单只 8 次）→ 拆 8/8，剩 8/8
        var pBig = QuickMoveMath.PlanMultiUseMove(itemUseTimes: 16, unitUses: 8);
        Check(pBig.ShouldSplit && pBig.MoveUses == 8 && pBig.RemainingUses == 8 && pBig.NewMaxUses == 8 && pBig.SrcMaxUses == 8, "QuickMove_BigLive16Of8_Split8");

        // 4/4 动态乱炖（unitUses=4）→ 不拆，整碗移走
        var pDish = QuickMoveMath.PlanMultiUseMove(itemUseTimes: 4, unitUses: 4);
        Check(!pDish.ShouldSplit, "QuickMove_DynamicDish4_WholeMove");
    }

    private static void TestHotkeyBindingAndSettingsConflict()
    {
        // 旧配置与常用单键/组合键规范化
        var m2 = HotkeyBinding.Parse("Mouse2");
        Check(m2.Valid && !m2.IsNone && m2.IsMiddleMouse && !m2.Ctrl && !m2.Alt && !m2.Shift && m2.Canonical == "Mouse2", "Hotkey_Mouse2");

        var combo = HotkeyBinding.Parse(" shift + ctrl + k ");
        Check(combo.Valid && combo.Ctrl && !combo.Alt && combo.Shift && combo.MainKeyName == "K" && combo.Canonical == "Ctrl+Shift+K", "Hotkey_OrderAndTrim");

        var comboMouse = HotkeyBinding.Parse("alt+mouse2");
        Check(comboMouse.Valid && comboMouse.Alt && comboMouse.IsMiddleMouse && comboMouse.Canonical == "Alt+Mouse2", "Hotkey_AltMouse2");

        var side = HotkeyBinding.Parse("mouse4");
        Check(side.Valid && !side.IsMiddleMouse && side.MainKeyName == "Mouse4" && side.Canonical == "Mouse4", "Hotkey_SideMouse4");

        var none = HotkeyBinding.Parse("None");
        Check(none.Valid && none.IsNone && none.Canonical == "None", "Hotkey_None");

        // 禁止左键/右键（含组合）、Escape、纯修饰键、无效键
        Check(!HotkeyBinding.Parse("Mouse0").Valid, "Hotkey_Reject_Mouse0");
        Check(!HotkeyBinding.Parse("Ctrl+Mouse0").Valid, "Hotkey_Reject_CtrlMouse0");
        Check(!HotkeyBinding.Parse("Mouse1").Valid, "Hotkey_Reject_Mouse1");
        Check(!HotkeyBinding.Parse("Shift+Mouse1").Valid, "Hotkey_Reject_ShiftMouse1");
        Check(!HotkeyBinding.Parse("Escape").Valid, "Hotkey_Reject_Escape");
        Check(!HotkeyBinding.Parse("Ctrl+Shift").Valid, "Hotkey_Reject_ModifiersOnly");
        Check(!HotkeyBinding.Parse("NotAKey").Valid, "Hotkey_Reject_Unknown");
        CheckEqual(HotkeyBinding.NormalizeOrNone("Ctrl+Mouse1"), "None", "Hotkey_NormalizeInvalid_None");

        // 冲突判定按规范串比较：shift+k 与 K 不冲突，shift+k 与 Shift+K 冲突且弹窗优先
        Check(StackSettings.IsKeyConflict("shift + k", "Shift+K"), "Settings_Conflict_NormalizedCombo");
        Check(!StackSettings.IsKeyConflict("Shift+K", "K"), "Settings_NoConflict_ComboVsSingle");
        var stConflict = new StackSettings(splitOneKey: "shift + k", splitPopupKey: "Shift+K");
        CheckEqual(stConflict.SplitPopupKey, "Shift+K", "Settings_PopupWins");
        CheckEqual(stConflict.SplitOneKey, "None", "Settings_OneYieldsOnConflict");
    }
}
