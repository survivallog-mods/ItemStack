using System;
using System.Collections.Generic;
using System.Text.Json;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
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
            if (IsSplitBlockedContainer(im, ownerId))
                return false;

            var cfg = cm.Get_Config_Item(src.ItemConfigId);
            if (cfg == null)
                return false;

            int effectiveCfgUses = ResolveSplitUnitUses(cfg, src);
            var plan = SplitMath.TryPlan(
                src.ItemCount,
                src.UseTimes,
                effectiveCfgUses,
                s.AllowMultiUseMerge,
                requestedQty,
                src.MaxUseTimes);
            if (!plan.Valid)
                return false;

            if (plan.IsUseTimesSplit && (src.IsInfiniteUse || !IsUseTimesSplittable(cfg, src)))
                return false;

            if (!HasTradeDroneRoomIfHold(ownerId, src))
            {
                PopBagNoSpace();
                return false;
            }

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
                    plannedLoadPos: new Il2CppSystem.Nullable<Vector2Int>(),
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
            TryRefreshAllBagViews();
            if (StackMergeHelper.IsTradeUiActive())
                TryRefreshTradeBagView();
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

    internal static int ResolveQuickMoveUnitUses(Config_Item cfg, ItemData src)
    {
        if (cfg == null) return 1;
        bool isLive = cfg.UseTimes > 1 && StackTableManager.Cm()?.FindHusbandryByLiveItem(cfg.ID) != null;
        int traits = isLive && src != null ? HusbandryRules.UnpackTraits(src.AnimalState) : 0;
        return QuickMoveMath.ResolveUnitUses(cfg.UseTimes, src?.MaxUseTimes ?? 0, isLive, traits);
    }

    internal static int ResolveSplitUnitUses(Config_Item cfg, ItemData src)
    {
        if (cfg == null || cfg.UseTimes <= 1) return cfg?.UseTimes ?? 1;
        bool isLive = StackTableManager.Cm()?.FindHusbandryByLiveItem(cfg.ID) != null;
        int traits = isLive && src != null ? HusbandryRules.UnpackTraits(src.AnimalState) : 0;
        return isLive ? AnimalStateMatch.ComputeLiveUnitUses(cfg.UseTimes, traits) : cfg.UseTimes;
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

    private static bool IsUseTimesSplittable(Config_Item cfg, ItemData src = null)
    {
        bool multiUse = cfg.UseTimes > 1
            || (src != null && !src.IsInfiniteUse && (src.UseTimes > 1 || src.MaxUseTimes > 1));
        return cfg.ID > 0
            && multiUse
            && cfg.CutProductId <= 0
            && !StackEligibility.IsExcludedCategory(cfg.Category);
    }

    internal static string TryBuildModalInfoJson(long itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled) return null;

            var im = StackMergeHelper.World()?._ItemManager;
            var cm = StackTableManager.Cm();
            if (im?.Cache == null || cm == null) return null;
            if (!im.Cache.TryGetValue(itemId, out var src) || src == null) return null;
            if (IsSplitBlockedContainer(im, src.OwnerId)) return null;

            var cfg = cm.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return null;

            string name = !string.IsNullOrEmpty(cfg.ItemName_Local)
                ? cfg.ItemName_Local
                : (!string.IsNullOrEmpty(cfg.ItemName) ? cfg.ItemName : "物品");

            if (src.ItemCount > 1)
            {
                return JsonSerializer.Serialize(new
                {
                    itemId = src.InstanceId,
                    cfgId = cfg.ID,
                    name,
                    isUseTimes = false,
                    total = src.ItemCount,
                    unit = "个",
                    singleUses = 0
                });
            }

            if (s.AllowMultiUseMerge && src.ItemCount == 1 && src.UseTimes > 1
                && !src.IsInfiniteUse && IsUseTimesSplittable(cfg, src))
            {
                int singleUses = ResolveSplitUnitUses(cfg, src);
                return JsonSerializer.Serialize(new
                {
                    itemId = src.InstanceId,
                    cfgId = cfg.ID,
                    name,
                    isUseTimes = true,
                    total = src.UseTimes,
                    unit = "次",
                    singleUses = singleUses > 1 ? singleUses : 1
                });
            }
            return null;
        }
        catch { return null; }
    }

    internal static void PopBagNoSpace()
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

    private static bool IsSplitBlockedContainer(ItemManager im, long ownerId)
    {
        if (StackMergeHelper.IsProtectedOwner(im, ownerId) || ItemManager.IsLockedBagOwner(ownerId))
            return true;
        return StackMergeHelper.IsTradeUiActive() && !StackMergeHelper.IsTradeUiReadyForSplit();
    }

    private static bool HasTradeDroneRoomIfHold(long ownerId, ItemData src)
    {
        try
        {
            var st = StackMergeHelper.TryGetActiveTradeState();
            if (st == null || st.DroneOwnerId <= 0 || ownerId != st.DroneOwnerId)
                return true;
            int totalCells = (st.DroneCols?.Value ?? 0) * (st.DroneRows?.Value ?? 0);
            if (totalCells <= 0) return true;
            int usedCells = st.DroneUsedCells?.Value ?? 0;
            var size = src.ItemSize;
            int needCells = Math.Max(1, size.x) * Math.Max(1, size.y);
            return usedCells + needCells <= totalCells;
        }
        catch { return true; }
    }

    private static void TryRefreshAllBagViews()
    {
        try { Ac_Item_RefreshAllBagViews.SendAction(); }
        catch { }
    }

    private static void TryRefreshTradeBagView()
    {
        try { Ac_TradeUI_RefreshBag.SendAction(); }
        catch { }
    }
}
