using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;
using UnityEngine;

namespace SurvivalLog.ItemStack;

internal static class StackMergeOps
{
    internal static bool IsItemAlive(ItemManager im, long itemId)
    {
        return im != null && itemId > 0 && im.Cache != null && im.Cache.ContainsKey(itemId);
    }

    internal static List<ItemData> SnapshotOwnerItems(ItemManager im, long ownerId)
    {
        var list = new List<ItemData>();
        if (im == null || im.OwnerCache == null) return list;
        if (!im.OwnerCache.TryGetValue(ownerId, out var dict) || dict == null) return list;
        foreach (var kv in dict)
        {
            if (kv.Value != null) list.Add(kv.Value);
        }
        return list;
    }

    internal static bool TransferCountStack(
        ItemManager im, ItemData src, ItemData dst, Config_Item cfg, int xfer,
        float nowHours, PerishableLifeRule rule, AnimalLifeRule animalRule)
    {
        if (im == null || src == null || dst == null || xfer <= 0 || src.ItemCount <= 0) return false;
        xfer = Math.Min(xfer, src.ItemCount);
        long srcId = src.InstanceId;
        long srcOwner = src.OwnerId;
        int oldDst = Math.Max(1, dst.ItemCount);
        var srcSample = StackMergeHelper.SampleOf(src);

        StackMergeHelper.ApplyMergedShelfLife(dst, oldDst, in srcSample, xfer, cfg, nowHours, rule);
        StackMergeHelper.ApplyMergedAnimalLife(dst, oldDst, src.AnimalState, xfer, cfg, animalRule);
        im.IncreaseItemCount(dst, xfer);
        StackMergeHelper.NotifyItemUpdated(dst);

        im.RemoveItem(srcOwner, srcId, xfer);
        bool destroyed = !IsItemAlive(im, srcId);
        if (destroyed) NotifyActionDestroyed(srcId);
        return destroyed;
    }

    internal static bool TransferUseTimes(
        ItemManager im, ItemData src, ItemData dst, Config_Item cfg, int xfer,
        float nowHours, PerishableLifeRule rule, AnimalLifeRule animalRule)
    {
        if (im == null || src == null || dst == null || xfer <= 0 || src.UseTimes <= 0) return false;
        xfer = Math.Min(xfer, src.UseTimes);
        long srcId = src.InstanceId;
        long srcOwner = src.OwnerId;
        long dstOwner = dst.OwnerId;
        int oldDstUses = Math.Max(1, dst.UseTimes);
        var srcSample = StackMergeHelper.SampleOf(src);

        StackMergeHelper.ApplyMergedShelfLife(dst, oldDstUses, in srcSample, xfer, cfg, nowHours, rule);
        StackMergeHelper.ApplyMergedAnimalLife(dst, oldDstUses, src.AnimalState, xfer, cfg, animalRule);
        int newDstUses = dst.UseTimes + xfer;
        dst.MaxUseTimes = Math.Max(Math.Max(Math.Max(cfg.UseTimes, 1), dst.MaxUseTimes), newDstUses);
        if (xfer >= src.UseTimes && !src.NoPackage) dst.NoPackage = false;
        im.SetUseTimes(dst, newDstUses);
        StackMergeHelper.NotifyItemUpdated(dst);

        bool destroyed;
        if (xfer >= src.UseTimes)
        {
            im.RemoveItem(srcId);
            destroyed = !IsItemAlive(im, srcId);
            if (destroyed) NotifyActionDestroyed(srcId);
        }
        else
        {
            int rem = src.UseTimes - xfer;
            src.MaxUseTimes = Math.Max(Math.Max(cfg.UseTimes, 1), rem);
            im.SetUseTimes(src, rem);
            StackMergeHelper.NotifyItemUpdated(src);
            destroyed = false;
        }

        WeightHooks.SyncOwnerWeightCache(im, dstOwner);
        if (srcOwner != dstOwner) WeightHooks.SyncOwnerWeightCache(im, srcOwner);
        return destroyed;
    }

    internal static int ClampByWeight(Config_Item cfg, ItemData dst, bool isUseTimes, int maxXfer, float remWeight)
    {
        if (maxXfer <= 0) return 0;
        float budget = Math.Max(0f, remWeight);
        int oldW = ItemWeightRules.GetActualWeight(cfg, isUseTimes ? 1 : dst.ItemCount, dst.UseTimes, dst.InstanceWeight);
        int fullW = isUseTimes
            ? ItemWeightRules.GetActualWeight(cfg, 1, dst.UseTimes + maxXfer, dst.InstanceWeight)
            : ItemWeightRules.GetActualWeight(cfg, dst.ItemCount + maxXfer, dst.UseTimes, dst.InstanceWeight);
        int deltaFull = fullW - oldW;
        if (deltaFull <= 0 || deltaFull <= budget) return maxXfer;

        int lo = 0, hi = maxXfer - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            int w = isUseTimes
                ? ItemWeightRules.GetActualWeight(cfg, 1, dst.UseTimes + mid, dst.InstanceWeight)
                : ItemWeightRules.GetActualWeight(cfg, dst.ItemCount + mid, dst.UseTimes, dst.InstanceWeight);
            if (w - oldW <= budget) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    internal static bool TryComputeAddBudget(
        long ownerId, Config_Item cfg, int count, int effectiveUses, bool allowPartial,
        out int budgetCount, out bool hasBurden, out int remBurden)
    {
        budgetCount = count;
        hasBurden = false;
        remBurden = int.MaxValue;

        int unitW = ItemWeightRules.GetActualWeight(cfg, 1, effectiveUses, 0);
        int totalW = unitW * count;
        if (totalW <= 0) return true;

        var agent = StackMergeHelper.World()?._AgentManager?.GetAgent(ownerId);
        if (agent == null) return true;

        var bagComp = AgentTools.GetAgentComponent<BagComponent>(agent);
        if (bagComp != null)
            return EvalBurden(bagComp.CanAddWeight(totalW), bagComp.GetRemainingBurden(), count, unitW, allowPartial,
                out budgetCount, out hasBurden, out remBurden);

        var stateComp = AgentTools.GetAgentComponent<BagStateComponent>(agent);
        if (stateComp != null)
            return EvalBurden(stateComp.CanAddWeight(totalW), stateComp.GetRemainingBurden(), count, unitW, allowPartial,
                out budgetCount, out hasBurden, out remBurden);

        return true;
    }

    internal static bool MergeItemIntoTargetList(
        ItemManager im, ItemData src, Config_Item cfg, in ItemSpec spec, StackMode mode,
        List<ItemData> targetItems, long toOwnerId, bool checkBurden, float maxWeight,
        bool checkMold, float nowHours, in StackSettings s)
    {
        long srcId = src.InstanceId;
        bool movedAny = false;
        bool isUseTimes = mode == StackMode.UseTimesMerge;
        int cap = isUseTimes
            ? StackEligibility.ComputeInstanceUseTimesMergeCap(in spec, StackEligibility.EffectiveUnitUses(cfg.UseTimes, src.UseTimes, src.MaxUseTimes), in s)
            : StackEligibility.ComputeCountStackLimit(in spec, in s);

        for (int i = 0; i < targetItems.Count; i++)
        {
            if (!IsItemAlive(im, srcId)) break;
            var dst = targetItems[i];
            if (dst == null || dst.ItemConfigId != src.ItemConfigId) continue;
            if (isUseTimes ? dst.ItemCount != 1 : (dst.UseTimes > 1 || dst.MaxUseTimes > 1)) continue;
            if (checkMold && ItemManager.IsRobotStackOnMold(dst)) continue;
            if (!StackMergeHelper.CanMergeInstances(src, dst, cfg, in s, nowHours, isManualDrag: false)) continue;

            int dstCur = isUseTimes ? dst.UseTimes : dst.ItemCount;
            if (dstCur >= cap) continue;
            int srcCur = isUseTimes ? src.UseTimes : src.ItemCount;
            int xfer = Math.Min(srcCur, cap - dstCur);
            if (checkBurden)
            {
                float remW = Math.Max(0f, maxWeight - im.GetBagCurrentWeight(toOwnerId));
                xfer = ClampByWeight(cfg, dst, isUseTimes, xfer, remW);
            }
            if (xfer <= 0) continue;

            if (isUseTimes) TransferUseTimes(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
            else TransferCountStack(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
            movedAny = true;
        }
        return movedAny;
    }

    internal static bool HasPrefix(MethodBase m, string id) => Harmony.GetPatchInfo(m)?.Prefixes.Any(p => p.owner == id) == true;
    internal static bool HasFinalizer(MethodBase m, string id) => Harmony.GetPatchInfo(m)?.Finalizers.Any(p => p.owner == id) == true;

    internal static bool PassContainerCrossGates(ItemData src, long fromOwnerId, long toOwnerId)
    {
        return !ItemManager.IsBagLockedBlocked(fromOwnerId, toOwnerId, true)
            && !ItemManager.IsDoorBoxPutInBlocked(toOwnerId)
            && !ItemManager.IsNeighborBasketForbidden(toOwnerId, src.ItemConfigId)
            && !ItemManager.IsBagCategoryBlocked(toOwnerId, src.ItemConfigId, true);
    }

    internal static ItemData FindHitItemAtCursor(ItemManager im, long toOwnerId, long excludeId, Vector2Int cursor)
    {
        if (im.OwnerCache == null || !im.OwnerCache.TryGetValue(toOwnerId, out var dict) || dict == null) return null;
        foreach (var kv in dict)
        {
            var cand = kv.Value;
            if (cand == null || cand.InstanceId == excludeId) continue;
            var pos = cand.BagPos;
            var size = cand.ItemSize;
            if (cursor.x >= pos.x && cursor.x < pos.x + size.x && cursor.y >= pos.y && cursor.y < pos.y + size.y)
                return cand;
        }
        return null;
    }

    internal static void Fail(string scope, string why)
    {
        var msg = $"{scope}未生效：{why}";
        try { ItemStackPlugin.Log?.LogError("[ItemStack] " + msg); } catch { }
        ItemStackTrace.Write("[错误] " + msg);
    }

    internal static void WarnOnce(ref bool warned, string stage, Exception e)
    {
        if (warned) return;
        warned = true;
        try { ItemStackPlugin.Log?.LogWarning($"[ItemStack] 合并钩子 {stage} 异常（后续静默）：{e.Message}"); } catch { }
        ItemStackTrace.Write($"[警告] 合并钩子 {stage} 异常：{e.Message}");
    }

    private static bool EvalBurden(
        bool canAddAll, int remainingBurden, int count, int unitW, bool allowPartial,
        out int budgetCount, out bool hasBurden, out int remBurden)
    {
        hasBurden = true;
        remBurden = Math.Max(0, remainingBurden);
        budgetCount = count;
        if (canAddAll) return true;
        if (!allowPartial) return false;
        int fit = Math.Min(count, remBurden / Math.Max(1, unitW));
        if (fit <= 0) return false;
        budgetCount = fit;
        return true;
    }

    private static void NotifyActionDestroyed(long itemId)
    {
        try { StackMergeHelper.World()?._ActionManager?.OnItemInstanceDestroyed(itemId); }
        catch { }
    }
}
