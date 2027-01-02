using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;
using UnityEngine;

namespace SurvivalLog.ItemStack;

internal static class FurnitureQuickMove
{
    private static bool _warned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("功能家具右键移1钩子", "Harmony 实例为空"); return; }

            var onQuick = AccessTools.Method(
                typeof(ItemManager),
                "OnQuickMoveItem",
                new[] { typeof(long), typeof(long), typeof(long) });
            if (onQuick == null)
            {
                StackMergeOps.Fail("功能家具右键移1钩子", "找不到 ItemManager.OnQuickMoveItem(3)");
                return;
            }

            harmony.Patch(onQuick, prefix: new HarmonyMethod(typeof(FurnitureQuickMove), nameof(OnQuickMoveItemPrefix)));
            if (!StackMergeOps.HasPrefix(onQuick, harmony.Id))
            {
                StackMergeOps.Fail("功能家具右键移1钩子", "补丁校验失败");
                return;
            }

            const string msg = "功能家具右键移1钩子已挂上：ItemManager.OnQuickMoveItem(3)";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("功能家具右键移1钩子", e.Message); }
    }

    internal static bool IsFunctionalFurnitureTarget(long toOwnerId)
    {
        if (toOwnerId <= 0) return false;
        if (HusbandryStageConfig.IsStageOwner(toOwnerId)) return true;

        var agent = StackMergeHelper.World()?._AgentManager?.GetAgent(toOwnerId);
        var furn = agent?.TryCast<Furniture>();
        if (furn == null) return false;

        if (AgentTools.GetAgentComponent<HusbandryComponent>(furn) != null) return true;
        if (AgentTools.GetAgentComponent<RatCageComponent>(furn) != null) return true;

        return furn.IsBrewFurniture()
            || furn.IsShredderFurniture()
            || furn.IsCompressorFurniture()
            || furn.IsDyeVat()
            || furn.IsFeedMill()
            || furn.IsBartendFurniture()
            || furn.IsGreenhouseBuildFurniture()
            || furn.IsPetBowl();
    }

    private static bool OnQuickMoveItemPrefix(ItemManager __instance, long __0, long __1, long __2)
    {
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || __1 == __2
                || (!IsFunctionalFurnitureTarget(__1) && !IsFunctionalFurnitureTarget(__2)))
                return true;
            if (StackMergeHelper.IsProtectedContainer(__instance, __1)
                || StackMergeHelper.IsProtectedContainer(__instance, __2))
                return true;

            if (__instance.Cache == null || !__instance.Cache.TryGetValue(__0, out var src) || src == null || src.ItemCount <= 0)
                return true;

            var cfg = StackTableManager.Cm()?.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return true;

            if (src.ItemCount > 1 && src.UseTimes > 1
                && StackMergeHelper.NormalizeLegacyMultiUseStack(__instance, src, cfg))
            {
                WeightHooks.SyncOwnerWeightCache(__instance, __1);
            }

            bool isCountSplit = src.ItemCount > 1;
            int unitUses = 1;
            MultiUseQuickMovePlan usePlan = default;
            bool isUseSplit = false;
            if (!isCountSplit && (cfg.UseTimes > 1 || src.MaxUseTimes > 1) && src.UseTimes > 1
                && !src.IsInfiniteUse && cfg.CutProductId <= 0)
            {
                unitUses = SplitService.ResolveQuickMoveUnitUses(cfg, src);
                usePlan = QuickMoveMath.PlanMultiUseMove(src.UseTimes, unitUses);
                isUseSplit = usePlan.ShouldSplit;
            }
            if (!isCountSplit && !isUseSplit) return true;

            if (!__instance.TryGetTargetBagConfig(__2, out _, out float maxWeight, out bool checkBurden)) return true;
            if (ItemManager.IsMaterialRackOwner(__2)
                || ItemManager.IsNeighborBasketForbidden(__2, src.ItemConfigId)
                || ItemManager.IsBagLockedBlocked(__1, __2, true)
                || VehicleConfig.IsBoxOwner(__2)
                || ItemManager.IsBagCategoryBlocked(__2, src.ItemConfigId, true))
                return true;

            float remW = checkBurden ? Math.Max(0f, maxWeight - __instance.GetBagCurrentWeight(__2)) : float.MaxValue;
            float nowHours = StackMergeHelper.GetNowHours();
            var spec = StackTableManager.ToSpec(cfg);
            var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);
            var targetItems = StackMergeOps.SnapshotOwnerItems(__instance, __2);
            int moveQty = isUseSplit ? usePlan.MoveUses : 1;

            if (TryMergeUnitIntoTarget(__instance, src, cfg, in spec, mode, isUseSplit, moveQty, requireFull: true, targetItems, checkBurden, remW, nowHours, in s))
            {
                WeightHooks.SyncOwnerWeightCache(__instance, __1);
                WeightHooks.SyncOwnerWeightCache(__instance, __2);
                __instance.SyncBothBags(__1, __2);
                return false;
            }

            bool burdenOk = true;
            if (checkBurden)
            {
                int newWeight = ItemWeightRules.GetActualWeight(cfg, 1, isUseSplit ? moveQty : src.UseTimes, src.InstanceWeight);
                burdenOk = newWeight <= remW;
            }

            if (burdenOk && __instance.TryFindStackSplitPos(__2, cfg, out Vector2Int emptyPos))
            {
                if (CreateUnitInTarget(__instance, src, cfg, __1, __2, emptyPos, isUseSplit, in usePlan))
                    return false;
                return true;
            }

            if (isUseSplit && TryMergeUnitIntoTarget(__instance, src, cfg, in spec, mode, isUseSplit: true, moveQty, requireFull: false, targetItems, checkBurden, remW, nowHours, in s))
            {
                WeightHooks.SyncOwnerWeightCache(__instance, __1);
                WeightHooks.SyncOwnerWeightCache(__instance, __2);
                __instance.SyncBothBags(__1, __2);
                return false;
            }

            if (!burdenOk) return true;
            SplitService.PopBagNoSpace();
            return false;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _warned, "FurnitureQuickMove", e);
            return true;
        }
    }

    private static bool TryMergeUnitIntoTarget(
        ItemManager im, ItemData src, Config_Item cfg, in ItemSpec spec, StackMode mode, bool isUseSplit,
        int wantQty, bool requireFull,
        List<ItemData> targetItems, bool checkBurden, float remW, float nowHours, in StackSettings s)
    {
        for (int i = 0; i < targetItems.Count; i++)
        {
            var dst = targetItems[i];
            if (dst == null || dst.ItemConfigId != src.ItemConfigId) continue;

            if (isUseSplit)
            {
                if (dst.ItemCount != 1 || dst.UseTimes <= 0) continue;
                int cap = mode == StackMode.UseTimesMerge
                    ? StackEligibility.ComputeInstanceUseTimesMergeCap(
                        in spec, StackEligibility.EffectiveUnitUses(cfg.UseTimes, src.UseTimes, src.MaxUseTimes), in s)
                    : ItemValueDisplayHelper.GetEffectiveMaxUseTimes(dst, cfg);
                int space = cap - dst.UseTimes;
                if (space <= 0) continue;
                if (!StackMergeHelper.CanMergeInstances(src, dst, cfg, in s, nowHours, isManualDrag: false)) continue;

                int xfer = Math.Min(wantQty, space);
                if (checkBurden) xfer = StackMergeOps.ClampByWeight(cfg, dst, true, xfer, remW);
                if (xfer <= 0 || (requireFull && xfer < wantQty)) continue;

                StackMergeOps.TransferUseTimes(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
                return true;
            }

            if (dst.ItemCount <= 0 || dst.UseTimes > 1 || dst.MaxUseTimes > 1) continue;
            int countCap = mode == StackMode.CountStack
                ? StackEligibility.ComputeCountStackLimit(in spec, in s)
                : Math.Max(1, cfg.StackLimit);
            if (dst.ItemCount >= countCap) continue;
            if (!StackMergeHelper.CanMergeInstances(src, dst, cfg, in s, nowHours, isManualDrag: false)) continue;
            if (checkBurden && StackMergeOps.ClampByWeight(cfg, dst, false, 1, remW) <= 0) continue;

            StackMergeOps.TransferCountStack(im, src, dst, cfg, 1, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
            return true;
        }
        return false;
    }

    private static bool CreateUnitInTarget(
        ItemManager im, ItemData src, Config_Item cfg, long fromOwnerId, long toOwnerId,
        Vector2Int emptyPos, bool isUseSplit, in MultiUseQuickMovePlan usePlan)
    {
        int addUseTimes = isUseSplit ? usePlan.MoveUses : src.UseTimes;
        int addMaxUseTimes = isUseSplit ? usePlan.NewMaxUses : src.MaxUseTimes;
        bool addNoPackage = src.NoPackage;
        int origLife = src.OriginalTimeLeft;

        ItemData newItem;
        bool prevSuppress = StackMergeHelper.SuppressAutoStackForSplit;
        StackMergeHelper.SuppressAutoStackForSplit = true;
        try
        {
            newItem = im.AddItem(
                toOwnerId,
                src.ItemConfigId,
                1,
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
                noPackage: addNoPackage,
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
        if (isUseSplit)
            newItem.MaxUseTimes = addMaxUseTimes;
        im.UpdateItemTimeScaleByOwner(newItem);

        if (isUseSplit)
        {
            src.MaxUseTimes = usePlan.SrcMaxUses;
            im.SetUseTimes(src, usePlan.RemainingUses);
        }
        else
        {
            im.DecreaseItemCount(src, 1);
        }

        WeightHooks.SyncOwnerWeightCache(im, fromOwnerId);
        WeightHooks.SyncOwnerWeightCache(im, toOwnerId);
        im.SyncBothBags(fromOwnerId, toOwnerId);
        return true;
    }
}
