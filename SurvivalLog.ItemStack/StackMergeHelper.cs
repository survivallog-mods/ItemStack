using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
using GameCore.HotUpdate.StrangerTrade;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace SurvivalLog.ItemStack;

internal readonly struct MergeSourceProps
{
    internal readonly long InstanceId;
    internal readonly int ItemConfigId;
    internal readonly bool IsInfiniteUse;
    internal readonly int InstanceWeight;
    internal readonly bool Polluted;
    internal readonly bool Soaked;
    internal readonly int AnimalState;
    internal readonly bool NoPackage;
    internal readonly int InstanceBurnValue;
    internal readonly bool Locked;
    internal readonly Il2CppStructArray<float> InstanceVD;
    internal readonly Il2CppStructArray<float> InstanceEffectEnd;
    internal readonly ShelfLifeSample ShelfLife;

    internal MergeSourceProps(
        long instanceId, int itemConfigId, bool isInfiniteUse, int instanceWeight,
        bool polluted, bool soaked, int animalState, bool noPackage, int instanceBurnValue,
        bool locked, Il2CppStructArray<float> instanceVD, Il2CppStructArray<float> instanceEffectEnd,
        in ShelfLifeSample shelfLife)
    {
        InstanceId = instanceId; ItemConfigId = itemConfigId; IsInfiniteUse = isInfiniteUse;
        InstanceWeight = instanceWeight; Polluted = polluted; Soaked = soaked;
        AnimalState = animalState; NoPackage = noPackage; InstanceBurnValue = instanceBurnValue;
        Locked = locked; InstanceVD = instanceVD; InstanceEffectEnd = instanceEffectEnd;
        ShelfLife = shelfLife;
    }

    internal static MergeSourceProps FromItem(ItemData item)
    {
        var sample = StackMergeHelper.SampleOf(item);
        return new MergeSourceProps(
            item.InstanceId, item.ItemConfigId, item.IsInfiniteUse, item.InstanceWeight,
            item.Polluted, item.Soaked, item.AnimalState, item.NoPackage,
            item.InstanceBurnValue, item.Locked, item.InstanceVD, item.InstanceEffectEnd, in sample);
    }
}

internal static class StackMergeHelper
{
    [ThreadStatic] private static bool _suppressAutoStackForSplit;

    internal static bool SuppressAutoStackForSplit
    {
        get => _suppressAutoStackForSplit;
        set => _suppressAutoStackForSplit = value;
    }

    private static readonly Il2CppSystem.Type TradeUiType = Il2CppType.From(typeof(WebUI_TradeUI));

    internal static BattleLogicWorld World()
    {
        try { return BaseSingleton<BattleLogicWorld>.IsInstanceCreated ? BaseSingleton<BattleLogicWorld>.Instance : null; }
        catch { return null; }
    }

    internal static float GetNowHours()
    {
        try
        {
            var gtm = World()?._GameTimeManager;
            return gtm != null ? gtm.GetTotalSeconds() / 3600f : 0f;
        }
        catch { return 0f; }
    }

    internal static bool IsTradeUiActive()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return false;
            var rus = BaseSingleton<ReduxUISystem>.Instance;
            if (rus == null || !rus.IsUIActive(TradeUiType)) return false;
            var st = rus.GetStateByUI(TradeUiType)?.TryCast<State_Web_TradeUI>();
            return st == null || !st.IsClearedByClearUI;
        }
        catch { return false; }
    }

    internal static bool IsProtectedOwner(ItemManager im, long ownerId)
    {
        if (ownerId <= 0 || im == null) return true;
        if (ItemManager.IsSyntheticBagOwner(ownerId)) return true;
        return ItemManager.IsNoMergeCookingBench(ownerId);
    }

    internal static bool IsProtectedContainer(ItemManager im, long ownerId)
    {
        return IsProtectedOwner(im, ownerId) || IsTradeUiActive();
    }

    internal static ShelfLifeSample SampleOf(ItemData item)
    {
        return new ShelfLifeSample(item.StartTime, item.TimeLeft, item.TimeLeftFrac, item.TimeScale, item.OriginalTimeLeft);
    }

    internal static bool CanMergeProps(
        in MergeSourceProps src, ItemData dst, Config_Item cfg, in StackSettings s, float nowHours, bool isManualDrag)
    {
        if (dst == null || cfg == null) return false;
        if (src.InstanceId != 0 && src.InstanceId == dst.InstanceId) return false;
        if (src.ItemConfigId != dst.ItemConfigId || dst.ItemConfigId != cfg.ID) return false;
        if (src.IsInfiniteUse || dst.IsInfiniteUse) return false;
        if (src.InstanceWeight != 0 || dst.InstanceWeight != 0) return false;
        if (GiveAwayRules.IsTaskItem(cfg.ID)) return false;
        if (src.Locked || (!isManualDrag && dst.Locked)) return false;
        if (src.Polluted != dst.Polluted || src.Soaked != dst.Soaked || src.AnimalState != dst.AnimalState
            || src.NoPackage != dst.NoPackage || src.InstanceBurnValue != dst.InstanceBurnValue)
            return false;
        if (!ItemValueDisplayHelper.AreVdEqual(src.InstanceVD, dst.InstanceVD)) return false;
        if (!ItemValueDisplayHelper.AreVdEqual(src.InstanceEffectEnd, dst.InstanceEffectEnd)) return false;

        if (cfg.Life > 0)
        {
            if (!s.AllowPerishableStack) return false;
            float remDst = ShelfLifeMath.BaseRemainingHours(dst.StartTime, dst.TimeLeft, dst.TimeLeftFrac, dst.TimeScale, nowHours);
            float remSrc = ShelfLifeMath.BaseRemainingHours(
                src.ShelfLife.StartTime, src.ShelfLife.TimeLeft, src.ShelfLife.TimeLeftFrac, src.ShelfLife.TimeScale, nowHours);
            if (!ShelfLifeMath.CanMergePerishable(remDst, remSrc, s.PerishableLifeRule)) return false;
        }
        return true;
    }

    internal static bool CanMergeInstances(
        ItemData src, ItemData dst, Config_Item cfg, in StackSettings s, float nowHours, bool isManualDrag)
    {
        if (src == null || dst == null) return false;
        var props = MergeSourceProps.FromItem(src);
        return CanMergeProps(in props, dst, cfg, in s, nowHours, isManualDrag);
    }

    internal static void ApplyMergedShelfLife(
        ItemData dst, int oldWeight, in ShelfLifeSample srcSample, int addedWeight,
        Config_Item cfg, float nowHours, PerishableLifeRule rule)
    {
        if (dst == null || cfg == null || cfg.Life <= 0 || addedWeight <= 0) return;
        var dstSample = SampleOf(dst);
        var res = ShelfLifeMath.Merge(in dstSample, oldWeight, in srcSample, addedWeight, nowHours, rule);
        dst.TimeLeft = res.TimeLeft;
        dst.TimeLeftFrac = res.TimeLeftFrac;
        dst.OriginalTimeLeft = res.OriginalTimeLeft;
    }

    internal static void NotifyItemUpdated(ItemData item)
    {
        if (item == null) return;
        EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.AddOrNotifyItem, ItemDataExtensions.ToDto(item));
    }

    internal static void NotifyItemDeleted(long itemId)
    {
        if (itemId <= 0) return;
        EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.DelItem, itemId);
    }

    internal static int ConsolidateOwner(ItemManager im, long ownerId, bool includeVanillaMultiUse = false)
    {
        var s = ItemStackConfig.Snapshot();
        if (!s.Enabled || IsProtectedContainer(im, ownerId)) return 0;

        var items = StackMergeOps.SnapshotOwnerItems(im, ownerId);
        if (items.Count < 2) return 0;

        var cm = StackTableManager.Cm();
        if (cm == null) return 0;

        var groups = new Dictionary<int, List<ItemData>>();
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it == null || it.Locked || it.ItemCount <= 0) continue;
            if (!groups.TryGetValue(it.ItemConfigId, out var g)) groups[it.ItemConfigId] = g = new List<ItemData>();
            g.Add(it);
        }

        float nowHours = GetNowHours();
        int merges = 0;
        foreach (var kv in groups)
        {
            var group = kv.Value;
            if (group.Count < 2) continue;
            var cfg = cm.Get_Config_Item(kv.Key);
            if (cfg == null) continue;

            var spec = StackTableManager.ToSpec(cfg);
            var mode = StackEligibility.Classify(in spec, in s);
            bool vanillaMulti = mode == StackMode.Excluded && includeVanillaMultiUse
                && cfg.UseTimes > 1 && cfg.CutProductId <= 0 && !StackEligibility.IsExcludedCategory(cfg.Category)
                && (cfg.Life <= 0 || s.AllowPerishableStack);
            if (mode == StackMode.Excluded && !vanillaMulti) continue;

            if (cfg.Life > 0 && s.PerishableLifeRule == PerishableLifeRule.Within1Day)
            {
                group.Sort((a, b) => ShelfLifeMath.BaseRemainingHours(a.StartTime, a.TimeLeft, a.TimeLeftFrac, a.TimeScale, nowHours)
                    .CompareTo(ShelfLifeMath.BaseRemainingHours(b.StartTime, b.TimeLeft, b.TimeLeftFrac, b.TimeScale, nowHours)));
            }

            bool isCount = mode == StackMode.CountStack;
            int cap = isCount
                ? StackEligibility.ComputeCountStackLimit(in spec, in s)
                : (mode == StackMode.UseTimesMerge ? StackEligibility.ComputeUseTimesMergeCap(in spec, in s) : cfg.UseTimes);
            merges += ConsolidateGroup(im, group, cfg, isCount, cap, in s, nowHours);
        }

        if (merges > 0)
        {
            WeightHooks.SyncOwnerWeightCache(im, ownerId);
            im.SyncSingleBag(ownerId);
        }
        return merges;
    }

    private static int ConsolidateGroup(
        ItemManager im, List<ItemData> group, Config_Item cfg, bool isCount, int cap, in StackSettings s, float nowHours)
    {
        int merges = 0;
        var targets = new List<ItemData>(group.Count);
        for (int i = 0; i < group.Count; i++)
        {
            var src = group[i];
            long srcId = src.InstanceId;
            if (!StackMergeOps.IsItemAlive(im, srcId)) continue;
            if (isCount ? src.ItemCount <= 0 : src.UseTimes <= 0) continue;

            bool gone = false;
            for (int j = 0; j < targets.Count; j++)
            {
                var dst = targets[j];
                int dstCur = isCount ? dst.ItemCount : dst.UseTimes;
                if (dstCur >= cap) continue;
                if (!CanMergeInstances(src, dst, cfg, in s, nowHours, isManualDrag: false)) continue;

                int srcCur = isCount ? src.ItemCount : src.UseTimes;
                int xfer = Math.Min(srcCur, cap - dstCur);
                if (xfer <= 0) continue;

                gone = isCount
                    ? StackMergeOps.TransferCountStack(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule)
                    : StackMergeOps.TransferUseTimes(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule);
                merges++;
                if (gone) break;
            }
            if (!gone && StackMergeOps.IsItemAlive(im, srcId)) targets.Add(src);
        }
        return merges;
    }
}
