using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
using HarmonyLib;
using UnityEngine;

namespace SurvivalLog.ItemStack;

internal static class TradeQuickMove
{
    private readonly record struct TradeSplitRec(long SrcId, long OwnerId, bool UsedSkipPos);

    private readonly record struct ClickState(long PendingBagSplitId, long PendingDroneReturnId, State_Web_TradeUI State);

    private static readonly Dictionary<long, TradeSplitRec> _tradeSplits = new();
    private static MethodInfo _tradeRefreshMethod;
    private static bool _warned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("交易按份移物钩子", "Harmony 实例为空"); return; }

            var tradeType = typeof(Reducer_Web_TradeUI);
            var clickCore = AccessTools.Method(tradeType, "ClickItemCore",
                new[] { typeof(string), typeof(string), typeof(bool), typeof(State_Web_TradeUI) });
            var raReset = AccessTools.Method(tradeType, "RA_Reset",
                new[] { typeof(Ac_TradeUI_Reset), typeof(State_Web_TradeUI) });
            var raClose = AccessTools.Method(tradeType, "RA_Close",
                new[] { typeof(Ac_TradeUI_Close), typeof(State_Web_TradeUI) });
            var raClear = AccessTools.Method(tradeType, "RA_ClearUI",
                new[] { typeof(Ac_ClearUI), typeof(State_Web_TradeUI) });
            var backRoster = AccessTools.Method(tradeType, "BackToRoster",
                new[] { typeof(State_Web_TradeUI) });
            _tradeRefreshMethod = AccessTools.Method(tradeType, "Refresh",
                new[] { typeof(State_Web_TradeUI) });

            if (clickCore == null || raReset == null || raClose == null || raClear == null || backRoster == null)
            {
                StackMergeOps.Fail("交易按份移物钩子", "找不到 Reducer_Web_TradeUI 目标方法");
                return;
            }

            harmony.Patch(clickCore,
                prefix: new HarmonyMethod(typeof(TradeQuickMove), nameof(ClickItemCorePrefix)),
                finalizer: new HarmonyMethod(typeof(TradeQuickMove), nameof(ClickItemCoreFinalizer)));
            harmony.Patch(raReset, postfix: new HarmonyMethod(typeof(TradeQuickMove), nameof(ReconcileAfterTradeChangePostfix)));
            harmony.Patch(backRoster, postfix: new HarmonyMethod(typeof(TradeQuickMove), nameof(ReconcileAfterTradeChangePostfix)));
            harmony.Patch(raClose, postfix: new HarmonyMethod(typeof(TradeQuickMove), nameof(ReconcileAllOnClosePostfix)));
            harmony.Patch(raClear, postfix: new HarmonyMethod(typeof(TradeQuickMove), nameof(ReconcileAllOnClosePostfix)));

            if (!StackMergeOps.HasPrefix(clickCore, harmony.Id) || !StackMergeOps.HasFinalizer(clickCore, harmony.Id))
            {
                StackMergeOps.Fail("交易按份移物钩子", "补丁校验失败");
                return;
            }

            const string msg = "交易按份移物钩子已挂上：Reducer_Web_TradeUI.ClickItemCore/RA_Reset/BackToRoster/RA_Close/RA_ClearUI";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("交易按份移物钩子", e.Message); }
    }

    private static bool ClickItemCorePrefix(
        ref string __0, string __1, bool __2, State_Web_TradeUI __3,
        ref State_Web_TradeUI __result, out ClickState __state)
    {
        __state = default;
        try
        {
            if (!__2 || __3 == null || string.IsNullOrEmpty(__0)) return true;
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || !string.Equals(__3.Phase?.Value, "trade", StringComparison.Ordinal)) return true;
            if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) return true;
            if (!long.TryParse(__0, out long itemId) || itemId <= 0) return true;

            var im = StackMergeHelper.World()?._ItemManager;
            var cm = StackTableManager.Cm();
            if (im?.Cache == null || cm == null) return true;
            if (!im.Cache.TryGetValue(itemId, out var src) || src == null || src.ItemCount <= 0) return true;

            var cfg = cm.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return true;

            if (src.ItemCount > 1 && src.UseTimes > 1
                && StackMergeHelper.NormalizeLegacyMultiUseStack(im, src, cfg))
            {
                WeightHooks.SyncOwnerWeightCache(im, src.OwnerId);
            }

            if (string.Equals(__1, "bag", StringComparison.Ordinal))
            {
                if (ItemManager.IsMaterialRackOwner(src.OwnerId) || (__3.BagIsRack?.Value ?? false))
                    return true;
                return HandleTradeBagToDrone(im, src, cfg, __3, in s, ref __0, ref __result, out __state);
            }

            if (string.Equals(__1, "drone", StringComparison.Ordinal))
                return HandleTradeDroneToBag(im, src, cfg, __3, in s, ref __result, out __state);

            return true;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _warned, "TradeClickItemCorePrefix", e);
            return true;
        }
    }

    private static bool HandleTradeBagToDrone(
        ItemManager im, ItemData src, Config_Item cfg, State_Web_TradeUI state, in StackSettings s,
        ref string itemKey, ref State_Web_TradeUI result, out ClickState clickState)
    {
        clickState = default;
        bool canSplit = AidDepotQuickMove.TryPlanUnitSplit(src, cfg, out bool isUseSplit, out var usePlan);
        bool isMultiUse = src.ItemCount == 1 && (cfg.UseTimes > 1 || src.MaxUseTimes > 1)
            && src.UseTimes > 0 && !src.IsInfiniteUse && cfg.CutProductId <= 0;
        int moveUses = isUseSplit ? usePlan.MoveUses : (isMultiUse ? src.UseTimes : 0);

        var give = Reducer_Web_TradeUI.ParseGive(state.GiveJson);
        float nowHours = StackMergeHelper.GetNowHours();
        var spec = StackTableManager.ToSpec(cfg);
        var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);

        if (give != null)
        {
            long srcId = src.InstanceId;
            long srcOwnerId = src.OwnerId;
            Vector2Int srcBagPos = src.BagPos;
            if (TryMergeIntoExistingGive(im, src, cfg, in spec, mode, isMultiUse, moveUses, give, nowHours, in s, out var mergedDst))
            {
                if (!StackMergeOps.IsItemAlive(im, srcId) && mergedDst != null
                    && _tradeSplits.TryGetValue(mergedDst.InstanceId, out var rec) && rec.UsedSkipPos)
                {
                    mergedDst.BagPos = srcBagPos;
                    _tradeSplits[mergedDst.InstanceId] = rec with { UsedSkipPos = false };
                    StackMergeHelper.NotifyItemUpdated(mergedDst);
                }
                WeightHooks.SyncOwnerWeightCache(im, srcOwnerId);
                im.SyncSingleBag(srcOwnerId);
                RefreshTradeState(state);
                result = state;
                return false;
            }
        }

        if (!canSplit) return true;

        var split = AidDepotQuickMove.CreateSplitInOwner(im, src, cfg, src.OwnerId, isUseSplit, in usePlan, allowSkipBagPos: true, out bool usedSkip);
        if (split == null) return true;

        _tradeSplits[split.InstanceId] = new TradeSplitRec(src.InstanceId, src.OwnerId, usedSkip);
        WeightHooks.SyncOwnerWeightCache(im, src.OwnerId);
        StackMergeHelper.NotifyItemUpdated(src);
        StackMergeHelper.NotifyItemUpdated(split);
        itemKey = split.InstanceId.ToString();
        clickState = new ClickState(split.InstanceId, 0L, state);
        return true;
    }

    private static bool HandleTradeDroneToBag(
        ItemManager im, ItemData src, Config_Item cfg, State_Web_TradeUI state, in StackSettings s,
        ref State_Web_TradeUI result, out ClickState clickState)
    {
        clickState = default;
        var give = Reducer_Web_TradeUI.ParseGive(state.GiveJson);
        State_Web_TradeUI.GiveEntry hitEntry = null;
        if (give != null)
        {
            for (int i = 0; i < give.Count; i++)
                if (give[i] != null && give[i].id == src.InstanceId) { hitEntry = give[i]; break; }
        }

        bool isHoldEntity = (hitEntry != null && state.DroneOwnerId > 0 && hitEntry.o == state.DroneOwnerId)
            || (state.DroneOwnerId > 0 && src.OwnerId == state.DroneOwnerId);

        if (isHoldEntity)
        {
            bool canSplit = AidDepotQuickMove.TryPlanUnitSplit(src, cfg, out bool isUseSplit, out var usePlan);
            long toOwner = state.OwnerId;
            if (toOwner <= 0 || toOwner == src.OwnerId || (state.BagIsRack?.Value ?? false)
                || ItemManager.IsMaterialRackOwner(toOwner)
                || !StackMergeOps.PassContainerCrossGates(src, src.OwnerId, toOwner))
                return true;

            bool isMulti = src.ItemCount == 1 && (cfg.UseTimes > 1 || src.MaxUseTimes > 1)
                && src.UseTimes > 0 && !src.IsInfiniteUse && cfg.CutProductId <= 0;
            if (TransferOneUnitCrossOwner(im, src, cfg, toOwner, canSplit, isMulti, in usePlan, CollectGiveIds(give), in s))
            {
                RefreshTradeState(state);
                result = state;
                return false;
            }
            return true;
        }

        if (!AidDepotQuickMove.TryPlanUnitSplit(src, cfg, out bool isUse, out var plan))
        {
            clickState = new ClickState(0L, src.InstanceId, state);
            return true;
        }

        long ownerId = src.OwnerId;
        var giveIds = CollectGiveIds(give);
        float nowHours = StackMergeHelper.GetNowHours();
        var spec = StackTableManager.ToSpec(cfg);
        var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);

        ItemData returnDst = FindReturnTargetInOwner(im, src, cfg, in spec, mode, isUse, isUse ? plan.MoveUses : 1, ownerId, giveIds, nowHours, in s);
        if (returnDst != null)
        {
            if (isUse)
                StackMergeOps.TransferUseTimes(im, src, returnDst, cfg, plan.MoveUses, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
            else
                StackMergeOps.TransferCountStack(im, src, returnDst, cfg, 1, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);

            WeightHooks.SyncOwnerWeightCache(im, ownerId);
            StackMergeHelper.NotifyItemUpdated(src);
            StackMergeHelper.NotifyItemUpdated(returnDst);
            im.SyncSingleBag(ownerId);
            RefreshTradeState(state);
            result = state;
            return false;
        }

        if (im.TryFindStackSplitPos(ownerId, cfg, out _))
        {
            var created = AidDepotQuickMove.CreateSplitInOwner(im, src, cfg, ownerId, isUse, in plan, allowSkipBagPos: false, out _);
            if (created != null)
            {
                WeightHooks.SyncOwnerWeightCache(im, ownerId);
                StackMergeHelper.NotifyItemUpdated(src);
                StackMergeHelper.NotifyItemUpdated(created);
                im.SyncSingleBag(ownerId);
                RefreshTradeState(state);
                result = state;
                return false;
            }
        }
        return true;
    }

    private static Exception ClickItemCoreFinalizer(ClickState __state, Exception __exception)
    {
        try
        {
            if (__state.PendingBagSplitId <= 0 && __state.PendingDroneReturnId <= 0) return __exception;
            var im = StackMergeHelper.World()?._ItemManager;
            if (im == null) return __exception;

            var giveIds = CollectGiveIds(__state.State != null ? Reducer_Web_TradeUI.ParseGive(__state.State.GiveJson) : null);

            if (__state.PendingBagSplitId > 0 && !giveIds.Contains(__state.PendingBagSplitId))
            {
                RestoreOrRelocateSplit(im, __state.PendingBagSplitId, giveIds);
                RefreshTradeState(__state.State);
            }

            if (__state.PendingDroneReturnId > 0 && !giveIds.Contains(__state.PendingDroneReturnId))
            {
                RestoreOrRelocateSplit(im, __state.PendingDroneReturnId, giveIds);
                RefreshTradeState(__state.State);
            }
        }
        catch (Exception e) { StackMergeOps.WarnOnce(ref _warned, "TradeClickItemCoreFinalizer", e); }
        return __exception;
    }

    private static void ReconcileAfterTradeChangePostfix(State_Web_TradeUI __result)
    {
        try
        {
            if (_tradeSplits.Count == 0) return;
            var im = StackMergeHelper.World()?._ItemManager;
            if (im == null) { _tradeSplits.Clear(); return; }
            var giveIds = CollectGiveIds(__result != null ? Reducer_Web_TradeUI.ParseGive(__result.GiveJson) : null);
            bool any = ReconcileSplitsCore(im, giveIds);
            if (any && __result != null) RefreshTradeState(__result);
        }
        catch (Exception e) { StackMergeOps.WarnOnce(ref _warned, "TradeReconcile", e); }
    }

    private static void ReconcileAllOnClosePostfix()
    {
        try
        {
            if (_tradeSplits.Count == 0) return;
            var im = StackMergeHelper.World()?._ItemManager;
            if (im == null) { _tradeSplits.Clear(); return; }
            ReconcileSplitsCore(im, null);
        }
        catch (Exception e) { StackMergeOps.WarnOnce(ref _warned, "TradeCloseReconcile", e); }
    }

    private static bool ReconcileSplitsCore(ItemManager im, HashSet<long> activeGiveIds)
    {
        bool changed = false;
        var keys = _tradeSplits.Keys.ToList();
        for (int i = 0; i < keys.Count; i++)
        {
            long splitId = keys[i];
            if (activeGiveIds != null && activeGiveIds.Contains(splitId)) continue;
            if (RestoreOrRelocateSplit(im, splitId, activeGiveIds))
                changed = true;
        }
        return changed;
    }

    private static bool RestoreOrRelocateSplit(ItemManager im, long splitId, HashSet<long> excludeIds)
    {
        bool hadRec = _tradeSplits.Remove(splitId, out var rec);
        if (im?.Cache == null || !im.Cache.TryGetValue(splitId, out var split) || split == null || split.ItemCount <= 0)
            return false;

        var cfg = StackTableManager.Cm()?.Get_Config_Item(split.ItemConfigId);
        if (cfg == null) return false;

        long ownerId = split.OwnerId;
        var s = ItemStackConfig.Snapshot();
        float nowHours = StackMergeHelper.GetNowHours();
        bool isUse = split.ItemCount == 1 && (cfg.UseTimes > 1 || split.MaxUseTimes > 1) && split.UseTimes > 0 && !split.IsInfiniteUse && cfg.CutProductId <= 0;
        var spec = StackTableManager.ToSpec(cfg);
        var mode = StackEligibility.ClassifyInstance(in spec, split.UseTimes, split.MaxUseTimes, split.IsInfiniteUse, in s);
        int moveQty = isUse ? split.UseTimes : split.ItemCount;

        ItemData target = null;
        if (hadRec && rec.SrcId > 0 && rec.SrcId != splitId
            && (excludeIds == null || !excludeIds.Contains(rec.SrcId))
            && im.Cache.TryGetValue(rec.SrcId, out var origSrc) && origSrc != null
            && origSrc.OwnerId == ownerId && origSrc.ItemConfigId == split.ItemConfigId && origSrc.ItemCount > 0)
        {
            target = origSrc;
        }
        else
        {
            target = FindReturnTargetInOwner(im, split, cfg, in spec, mode, isUse, moveQty, ownerId, excludeIds, nowHours, in s);
        }

        if (target != null)
        {
            if (isUse)
                StackMergeOps.TransferUseTimes(im, split, target, cfg, split.UseTimes, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
            else
                StackMergeOps.TransferCountStack(im, split, target, cfg, split.ItemCount, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);

            WeightHooks.SyncOwnerWeightCache(im, ownerId);
            im.SyncSingleBag(ownerId);
            return true;
        }

        if (hadRec && rec.UsedSkipPos && im.TryFindStackSplitPos(ownerId, cfg, out Vector2Int emptyPos))
        {
            split.BagPos = emptyPos;
            StackMergeHelper.NotifyItemUpdated(split);
            im.SyncSingleBag(ownerId);
            return true;
        }
        return false;
    }

    private static bool TryMergeIntoExistingGive(
        ItemManager im, ItemData src, Config_Item cfg, in ItemSpec spec, StackMode mode,
        bool isMultiUse, int moveUses,
        Il2CppSystem.Collections.Generic.List<State_Web_TradeUI.GiveEntry> give,
        float nowHours, in StackSettings s, out ItemData mergedDst)
    {
        mergedDst = null;
        int cap = ComputeCap(src, cfg, in spec, mode, isMultiUse, in s);
        for (int i = 0; i < give.Count; i++)
        {
            var entry = give[i];
            if (entry == null || entry.id <= 0 || entry.id == src.InstanceId) continue;
            if (!im.Cache.TryGetValue(entry.id, out var dst) || dst == null) continue;
            if (dst.OwnerId != src.OwnerId || dst.ItemConfigId != src.ItemConfigId) continue;
            if (!StackMergeHelper.CanMergeInstances(src, dst, cfg, in s, nowHours, isManualDrag: false)) continue;

            if (isMultiUse)
            {
                if (dst.ItemCount != 1 || dst.UseTimes <= 0 || moveUses <= 0 || dst.UseTimes + moveUses > cap) continue;
                StackMergeOps.TransferUseTimes(im, src, dst, cfg, moveUses, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
                mergedDst = dst;
                return true;
            }

            if (dst.ItemCount <= 0 || dst.UseTimes > 1 || dst.MaxUseTimes > 1 || dst.ItemCount >= cap) continue;
            StackMergeOps.TransferCountStack(im, src, dst, cfg, 1, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
            mergedDst = dst;
            return true;
        }
        return false;
    }

    private static ItemData FindReturnTargetInOwner(
        ItemManager im, ItemData src, Config_Item cfg, in ItemSpec spec, StackMode mode,
        bool isUse, int moveQty, long ownerId, HashSet<long> giveIds, float nowHours, in StackSettings s)
    {
        int cap = ComputeCap(src, cfg, in spec, mode, isUse, in s);
        var settings = s;
        bool CanAccept(ItemData dst)
        {
            if (dst == null || dst.InstanceId == src.InstanceId || dst.OwnerId != ownerId) return false;
            if (giveIds != null && giveIds.Contains(dst.InstanceId)) return false;
            if (dst.ItemConfigId != src.ItemConfigId) return false;
            if (!StackMergeHelper.CanMergeInstances(src, dst, cfg, in settings, nowHours, isManualDrag: false)) return false;
            return isUse
                ? (dst.ItemCount == 1 && dst.UseTimes > 0 && moveQty > 0 && dst.UseTimes + moveQty <= cap)
                : (dst.ItemCount > 0 && dst.UseTimes <= 1 && dst.MaxUseTimes <= 1 && moveQty > 0 && dst.ItemCount + moveQty <= cap);
        }

        if (_tradeSplits.TryGetValue(src.InstanceId, out var rec) && rec.SrcId > 0
            && im.Cache.TryGetValue(rec.SrcId, out var orig) && CanAccept(orig))
            return orig;

        var items = StackMergeOps.SnapshotOwnerItems(im, ownerId);
        for (int i = 0; i < items.Count; i++)
            if (CanAccept(items[i])) return items[i];
        return null;
    }

    private static bool TransferOneUnitCrossOwner(
        ItemManager im, ItemData src, Config_Item cfg, long toOwnerId,
        bool canSplit, bool isMultiUse, in MultiUseQuickMovePlan usePlan, HashSet<long> giveIds, in StackSettings s)
    {
        if (!im.TryGetTargetBagConfig(toOwnerId, out _, out float maxWeight, out bool checkBurden)) return false;
        float remW = checkBurden ? Math.Max(0f, maxWeight - im.GetBagCurrentWeight(toOwnerId)) : float.MaxValue;
        float nowHours = StackMergeHelper.GetNowHours();
        var spec = StackTableManager.ToSpec(cfg);
        var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);

        int reqQty = isMultiUse ? (canSplit ? usePlan.MoveUses : src.UseTimes) : 1;
        long srcOwnerId = src.OwnerId;
        var dst = FindReturnTargetInOwner(im, src, cfg, in spec, mode, isMultiUse, reqQty, toOwnerId, giveIds, nowHours, in s);
        if (dst != null && (!checkBurden || StackMergeOps.ClampByWeight(cfg, dst, isMultiUse, reqQty, remW) >= reqQty))
        {
            if (isMultiUse)
                StackMergeOps.TransferUseTimes(im, src, dst, cfg, reqQty, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
            else
                StackMergeOps.TransferCountStack(im, src, dst, cfg, 1, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);

            WeightHooks.SyncOwnerWeightCache(im, srcOwnerId);
            WeightHooks.SyncOwnerWeightCache(im, toOwnerId);
            im.SyncBothBags(srcOwnerId, toOwnerId);
            return true;
        }

        if (!canSplit) return false;

        if (checkBurden && ItemWeightRules.GetActualWeight(cfg, 1, isMultiUse ? reqQty : src.UseTimes, src.InstanceWeight) > remW)
            return false;

        var created = AidDepotQuickMove.CreateSplitInOwner(im, src, cfg, toOwnerId, isMultiUse, in usePlan, allowSkipBagPos: false, out _);
        if (created == null) return false;
        im.UpdateItemTimeScaleByOwner(created);
        WeightHooks.SyncOwnerWeightCache(im, srcOwnerId);
        WeightHooks.SyncOwnerWeightCache(im, toOwnerId);
        im.SyncBothBags(srcOwnerId, toOwnerId);
        return true;
    }

    private static int ComputeCap(ItemData src, Config_Item cfg, in ItemSpec spec, StackMode mode, bool isUseSplit, in StackSettings s)
    {
        if (isUseSplit)
            return mode == StackMode.UseTimesMerge
                ? StackEligibility.ComputeInstanceUseTimesMergeCap(
                    in spec, StackEligibility.EffectiveUnitUses(cfg.UseTimes, src.UseTimes, src.MaxUseTimes), in s)
                : ItemValueDisplayHelper.GetEffectiveMaxUseTimes(src, cfg);
        return mode == StackMode.CountStack
            ? StackEligibility.ComputeCountStackLimit(in spec, in s)
            : Math.Max(1, cfg.StackLimit);
    }

    private static HashSet<long> CollectGiveIds(Il2CppSystem.Collections.Generic.List<State_Web_TradeUI.GiveEntry> give)
    {
        var set = new HashSet<long>();
        if (give == null) return set;
        for (int i = 0; i < give.Count; i++)
            if (give[i] != null && give[i].id > 0) set.Add(give[i].id);
        return set;
    }

    private static void RefreshTradeState(State_Web_TradeUI state)
    {
        if (state == null) return;
        try { _tradeRefreshMethod?.Invoke(null, new object[] { state }); }
        catch { try { Ac_TradeUI_RefreshBag.SendAction(); } catch { } }
    }
}
