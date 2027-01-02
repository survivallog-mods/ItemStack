using System;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;
using UnityEngine;

namespace SurvivalLog.ItemStack;

internal static class AidDepotQuickMove
{
    private readonly record struct AidListState(long SrcId, long SplitId, bool IsUseSplit);

    private static bool _warned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("求援站按份上架钩子", "Harmony 实例为空"); return; }

            var tryDepotList = AccessTools.Method(typeof(AidPlatformManager), "TryDepotList",
                new[] { typeof(long), typeof(int) });
            if (tryDepotList == null)
            {
                StackMergeOps.Fail("求援站按份上架钩子", "找不到 AidPlatformManager.TryDepotList(long, int)");
                return;
            }

            harmony.Patch(tryDepotList,
                prefix: new HarmonyMethod(typeof(AidDepotQuickMove), nameof(TryDepotListPrefix)),
                finalizer: new HarmonyMethod(typeof(AidDepotQuickMove), nameof(TryDepotListFinalizer)));

            if (!StackMergeOps.HasPrefix(tryDepotList, harmony.Id) || !StackMergeOps.HasFinalizer(tryDepotList, harmony.Id))
            {
                StackMergeOps.Fail("求援站按份上架钩子", "补丁校验失败");
                return;
            }

            const string msg = "求援站按份上架钩子已挂上：AidPlatformManager.TryDepotList";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("求援站按份上架钩子", e.Message); }
    }

    internal static bool TryPlanUnitSplit(ItemData src, Config_Item cfg, out bool isUseSplit, out MultiUseQuickMovePlan usePlan)
    {
        isUseSplit = false;
        usePlan = default;
        if (src == null || cfg == null || src.ItemCount <= 0) return false;
        if (src.ItemCount > 1) return true;

        if ((cfg.UseTimes > 1 || src.MaxUseTimes > 1) && src.UseTimes > 1 && !src.IsInfiniteUse && cfg.CutProductId <= 0)
        {
            int unitUses = SplitService.ResolveQuickMoveUnitUses(cfg, src);
            usePlan = QuickMoveMath.PlanMultiUseMove(src.UseTimes, unitUses);
            if (usePlan.ShouldSplit)
            {
                isUseSplit = true;
                return true;
            }
        }
        return false;
    }

    internal static ItemData CreateSplitInOwner(
        ItemManager im, ItemData src, Config_Item cfg, long targetOwnerId,
        bool isUseSplit, in MultiUseQuickMovePlan usePlan, bool allowSkipBagPos, out bool usedSkipPos)
    {
        usedSkipPos = false;
        Vector2Int pos = src.BagPos;
        bool skipPos = false;
        if (im.TryFindStackSplitPos(targetOwnerId, cfg, out Vector2Int emptyPos))
        {
            pos = emptyPos;
        }
        else if (allowSkipBagPos && targetOwnerId == src.OwnerId)
        {
            skipPos = true;
            usedSkipPos = true;
        }
        else
        {
            return null;
        }

        int addUseTimes = isUseSplit ? usePlan.MoveUses : src.UseTimes;
        int addMaxUseTimes = isUseSplit ? usePlan.NewMaxUses : src.MaxUseTimes;
        int origLife = src.OriginalTimeLeft;

        ItemData created;
        bool prevSuppress = StackMergeHelper.SuppressAutoStackForSplit;
        StackMergeHelper.SuppressAutoStackForSplit = true;
        try
        {
            created = im.AddItem(
                targetOwnerId,
                src.ItemConfigId,
                1,
                src.StartTime,
                src.TimeLeft,
                pos,
                addUseTimes,
                skipBagPos: skipPos,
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

        if (created == null || created.InstanceId == src.InstanceId) return null;

        created.TimeLeftFrac = src.TimeLeftFrac;
        if (origLife > 0) created.OriginalTimeLeft = origLife;
        if (isUseSplit)
        {
            created.MaxUseTimes = addMaxUseTimes;
            src.MaxUseTimes = usePlan.SrcMaxUses;
            im.SetUseTimes(src, usePlan.RemainingUses);
        }
        else
        {
            im.DecreaseItemCount(src, 1);
        }
        return created;
    }

    private static void TryDepotListPrefix(ref long __0, out AidListState __state)
    {
        __state = default;
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || __0 <= 0) return;

            var im = StackMergeHelper.World()?._ItemManager;
            var cm = StackTableManager.Cm();
            if (im?.Cache == null || cm == null) return;
            if (!im.Cache.TryGetValue(__0, out var src) || src == null || src.ItemCount <= 0) return;

            var cfg = cm.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return;

            if (src.ItemCount > 1 && src.UseTimes > 1
                && StackMergeHelper.NormalizeLegacyMultiUseStack(im, src, cfg))
            {
                WeightHooks.SyncOwnerWeightCache(im, src.OwnerId);
            }

            if (!TryPlanUnitSplit(src, cfg, out bool isUseSplit, out var usePlan)) return;

            var split = CreateSplitInOwner(im, src, cfg, src.OwnerId, isUseSplit, in usePlan, allowSkipBagPos: true, out _);
            if (split == null) return;

            __state = new AidListState(src.InstanceId, split.InstanceId, isUseSplit);
            __0 = split.InstanceId;
        }
        catch (Exception e) { StackMergeOps.WarnOnce(ref _warned, "TryDepotListPrefix", e); }
    }

    private static Exception TryDepotListFinalizer(AidListState __state, Exception __exception)
    {
        try
        {
            if (__state.SplitId <= 0) return __exception;
            var im = StackMergeHelper.World()?._ItemManager;
            if (im?.Cache == null) return __exception;

            if (im.Cache.TryGetValue(__state.SplitId, out var split) && split != null && split.ItemCount > 0)
            {
                if (im.Cache.TryGetValue(__state.SrcId, out var src) && src != null && src.ItemCount > 0)
                {
                    var cfg = StackTableManager.Cm()?.Get_Config_Item(split.ItemConfigId);
                    var s = ItemStackConfig.Snapshot();
                    float nowHours = StackMergeHelper.GetNowHours();
                    if (cfg != null)
                    {
                        if (__state.IsUseSplit)
                            StackMergeOps.TransferUseTimes(im, split, src, cfg, split.UseTimes, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
                        else
                            StackMergeOps.TransferCountStack(im, split, src, cfg, split.ItemCount, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
                    }
                    WeightHooks.SyncOwnerWeightCache(im, src.OwnerId);
                    im.SyncSingleBag(src.OwnerId);
                }
            }
            else if (im.Cache.TryGetValue(__state.SrcId, out var aliveSrc) && aliveSrc != null)
            {
                WeightHooks.SyncOwnerWeightCache(im, aliveSrc.OwnerId);
                StackMergeHelper.NotifyItemUpdated(aliveSrc);
                im.SyncSingleBag(aliveSrc.OwnerId);
            }
        }
        catch (Exception e) { StackMergeOps.WarnOnce(ref _warned, "TryDepotListFinalizer", e); }
        return __exception;
    }
}
