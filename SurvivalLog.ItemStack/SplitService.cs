using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
using GameCore.HotUpdate.StrangerTrade;
using UnityEngine;

namespace SurvivalLog.ItemStack;

internal static class SplitService
{
    private static bool _execWarned;

    internal static bool ExecuteSplit(long itemId, int requestedQty)
    {
        try
        {
            if (itemId <= 0 || requestedQty <= 0)
                return false;

            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled)
                return false;

            var im = StackMergeHelper.World()?._ItemManager;
            var cm = StackTableManager.Cm();
            if (im == null || cm == null || im.Cache == null)
                return false;

            if (!im.Cache.TryGetValue(itemId, out var src) || src == null)
                return false;

            long ownerId = src.OwnerId;
            if (StackMergeHelper.IsProtectedContainer(im, ownerId))
                return false;

            if (src.IsInfiniteUse)
                return false;

            var cfg = cm.Get_Config_Item(src.ItemConfigId);
            if (cfg == null)
                return false;

            var plan = SplitMath.TryPlan(
                src.ItemCount,
                src.UseTimes,
                cfg.UseTimes,
                s.AllowMultiUseMerge,
                requestedQty);
            if (!plan.Valid)
                return false;

            if (plan.IsUseTimesSplit && !IsUseTimesSplittable(cfg))
                return false;

            if (!im.TryFindStackSplitPos(ownerId, cfg, out Vector2Int emptyPos))
            {
                PopBagNoSpace();
                return false;
            }

            int addCount = plan.IsUseTimesSplit ? 1 : plan.SplitQty;
            int addUseTimes = plan.IsUseTimesSplit ? plan.SplitQty : src.UseTimes;
            int addMaxUseTimes = plan.IsUseTimesSplit ? plan.NewMaxUseTimes : src.MaxUseTimes;
            int origLife = src.OriginalTimeLeft;

            ItemData newItem;
            bool prevSuppress = StackMergeHelper.SuppressAutoStackForSplit;
            StackMergeHelper.SuppressAutoStackForSplit = true;
            try
            {
                newItem = im.AddItem(
                    ownerId,
                    src.ItemConfigId,
                    addCount,
                    src.StartTime,
                    src.TimeLeft,
                    emptyPos,
                    addUseTimes,
                    skipBagPos: false,
                    timeScale: src.TimeScale,
                    instanceVD: src.InstanceVD,
                    instanceEffectEnd: src.InstanceEffectEnd,
                    maxUseTimes: addMaxUseTimes,
                    instanceBurnValue: src.InstanceBurnValue,
                    polluted: src.Polluted,
                    isMapPreset: src.IsMapPreset,
                    noPackage: src.NoPackage,
                    instanceWeight: src.InstanceWeight,
                    animalState: src.AnimalState,
                    soaked: src.Soaked,
                    originalTimeLeft: origLife,
                    plannedLoadPos: default,
                    ownStack: true);
            }
            finally
            {
                StackMergeHelper.SuppressAutoStackForSplit = prevSuppress;
            }

            if (newItem == null || newItem.InstanceId == src.InstanceId)
                return false;

            newItem.TimeLeftFrac = src.TimeLeftFrac;
            if (origLife > 0)
                newItem.OriginalTimeLeft = origLife;

            if (plan.IsUseTimesSplit)
            {
                newItem.MaxUseTimes = plan.NewMaxUseTimes;
                if (newItem.UseTimes != plan.SplitQty)
                    im.SetUseTimes(newItem, plan.SplitQty);

                src.MaxUseTimes = plan.SrcMaxUseTimes;
                im.SetUseTimes(src, plan.Remaining);
            }
            else
            {
                im.DecreaseItemCount(src, plan.SplitQty);
            }

            WeightHooks.SyncOwnerWeightCache(im, ownerId);
            StackMergeHelper.NotifyItemUpdated(src);
            StackMergeHelper.NotifyItemUpdated(newItem);
            im.SyncSingleBag(ownerId);
            return true;
        }
        catch (Exception e)
        {
            if (!_execWarned)
            {
                _execWarned = true;
                try { ItemStackPlugin.Log?.LogWarning("[ItemStack] 拆分执行异常（后续静默）：" + e.Message); } catch { }
                ItemStackTrace.Write("[警告] 拆分执行异常：" + e.Message);
            }
            return false;
        }
    }

    internal static Dictionary<int, int> BuildMultiUseDefaultsMap()
    {
        var map = new Dictionary<int, int>();
        try
        {
            var dict = StackTableManager.Cm()?._Config_Item_Dict;
            if (dict == null)
                return map;

            foreach (var kv in dict)
            {
                var row = kv.Value;
                if (row != null && IsUseTimesSplittable(row))
                    map[row.ID] = row.UseTimes;
            }
        }
        catch
        {
            // 配置表未就绪时返回空映射，后续热更/开包自动重推
        }
        return map;
    }

    private static bool IsUseTimesSplittable(Config_Item cfg)
    {
        return cfg.ID > 0
            && cfg.UseTimes > 1
            && cfg.CutProductId <= 0
            && !StackEligibility.IsExcludedCategory(cfg.Category)
            && !GiveAwayRules.IsTaskItem(cfg.ID);
    }

    private static void PopBagNoSpace()
    {
        try
        {
            var text = GameKey.Text_ItemManager_BagNoSpace;
            Ac_PopText_AddPopText.SendAction(string.IsNullOrEmpty(text) ? "背包空间不足" : text);
        }
        catch
        {
        }
    }
}
