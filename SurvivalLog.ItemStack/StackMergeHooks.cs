using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace SurvivalLog.ItemStack;

internal static class StackMergeHooks
{
    [ThreadStatic] private static int _skipVanillaFindStackDepth;
    [ThreadStatic] private static Stack<bool> _skipFlags;

    private static bool _addWarned;
    private static bool _findWarned;
    private static bool _quickWarned;
    private static bool _moveBagWarned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("合并钩子(入包/转移)", "Harmony 实例为空"); return; }

            var tryAdd = AccessTools.GetDeclaredMethods(typeof(ItemManager))
                .FirstOrDefault(m => m.Name == "TryAddItemToBag" && m.GetParameters().Length == 20);
            var findStack = AccessTools.GetDeclaredMethods(typeof(ItemManager))
                .FirstOrDefault(m => m.Name == "FindStackableItem" && m.GetParameters().Length == 7);
            var quickMove = AccessTools.GetDeclaredMethods(typeof(ItemManager))
                .FirstOrDefault(m => m.Name == "TryQuickMoveItem" && m.GetParameters().Length == 5);
            var moveBag = AccessTools.GetDeclaredMethods(typeof(ItemManager))
                .FirstOrDefault(m => m.Name == "ExecuteMoveBag" && m.GetParameters().Length == 6);

            if (tryAdd == null || findStack == null || quickMove == null || moveBag == null)
            {
                StackMergeOps.Fail("合并钩子(入包/转移)", "找不到 TryAddItemToBag(20) / FindStackableItem(7) / TryQuickMoveItem(5) / ExecuteMoveBag(6)");
                return;
            }

            harmony.Patch(tryAdd,
                prefix: new HarmonyMethod(typeof(StackMergeHooks), nameof(TryAddItemToBagPrefix)),
                finalizer: new HarmonyMethod(typeof(StackMergeHooks), nameof(PopSkipFinalizer)));
            harmony.Patch(findStack,
                prefix: new HarmonyMethod(typeof(StackMergeHooks), nameof(FindStackableItemPrefix)));
            harmony.Patch(quickMove,
                prefix: new HarmonyMethod(typeof(StackMergeHooks), nameof(TryQuickMoveItemPrefix)),
                finalizer: new HarmonyMethod(typeof(StackMergeHooks), nameof(PopSkipFinalizer)));
            harmony.Patch(moveBag,
                prefix: new HarmonyMethod(typeof(StackMergeHooks), nameof(ExecuteMoveBagPrefix)),
                finalizer: new HarmonyMethod(typeof(StackMergeHooks), nameof(PopSkipFinalizer)));

            if (!StackMergeOps.HasPrefix(tryAdd, harmony.Id) || !StackMergeOps.HasFinalizer(tryAdd, harmony.Id)
                || !StackMergeOps.HasPrefix(findStack, harmony.Id)
                || !StackMergeOps.HasPrefix(quickMove, harmony.Id) || !StackMergeOps.HasFinalizer(quickMove, harmony.Id)
                || !StackMergeOps.HasPrefix(moveBag, harmony.Id) || !StackMergeOps.HasFinalizer(moveBag, harmony.Id))
            {
                StackMergeOps.Fail("合并钩子(入包/转移)", "补丁校验失败");
                return;
            }

            var msg = "合并钩子(入包/转移)已挂上：TryAddItemToBag(20)、FindStackableItem(7)、TryQuickMoveItem(5)、ExecuteMoveBag(6)";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("合并钩子(入包/转移)", e.Message); }
    }

    private static void PushSkipFlag(bool pushed) => (_skipFlags ??= new Stack<bool>()).Push(pushed);

    private static Exception PopSkipFinalizer(Exception __exception)
    {
        if (_skipFlags != null && _skipFlags.Count > 0 && _skipFlags.Pop() && _skipVanillaFindStackDepth > 0)
            _skipVanillaFindStackDepth--;
        return __exception;
    }

    private static bool TryAddItemToBagPrefix(
        ItemManager __instance,
        long __0, int __1, ref int __2, int __3, int __4, int __5, float __6, int __8,
        Il2CppStructArray<float> __9, Il2CppStructArray<float> __10,
        int __11, int __12, bool __13, bool __15, bool __16, int __17, int __18, bool __19,
        ref bool __result)
    {
        bool pushed = false;
        try
        {
            if (__2 <= 0) return true;
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || StackMergeHelper.SuppressAutoStackForSplit
                || StackMergeHelper.IsProtectedOwner(__instance, __0))
                return true;

            var cfg = StackTableManager.Cm()?.Get_Config_Item(__1);
            if (cfg == null) return true;

            int effectiveUses = __5 != 0 ? __5 : cfg.UseTimes;
            int effectiveMaxUses = __8 > 0 ? __8 : Math.Max(cfg.UseTimes, effectiveUses);
            bool isInf = effectiveUses < 0;
            bool isDynamicMulti = StackEligibility.IsDynamicMultiUse(cfg.UseTimes, effectiveUses, effectiveMaxUses, isInf);
            var spec = StackTableManager.ToSpec(cfg);
            var mode = StackEligibility.ClassifyInstance(in spec, effectiveUses, effectiveMaxUses, isInf, in s);
            if (mode == StackMode.Excluded)
            {
                if (isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
                return true;
            }

            if (__17 != 0)
            {
                if (mode == StackMode.CountStack || isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
                return true;
            }

            if (!StackMergeOps.TryComputeAddBudget(__0, cfg, __2, effectiveUses, __16, out int budgetCount, out bool hasBurden, out int remBurden))
            {
                if (isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
                return true;
            }

            int origLife = __11 > 0 ? __11 : (__4 > 0 ? __4 : cfg.Life);
            float safeScale = __6 > 0.0001f ? __6 : 1.0f;
            var srcSample = new ShelfLifeSample(__3, __4, 0f, safeScale, origLife);
            bool isMultiUse = !isInf && (effectiveUses > 1 || effectiveMaxUses > 1);
            var srcProps = new MergeSourceProps(
                0, __1, isInf, 0, __13, __19, __18, __15, __12, false, __9, __10, in srcSample, isMultiUse);

            float nowHours = StackMergeHelper.GetNowHours();
            var ownerItems = StackMergeOps.SnapshotOwnerItems(__instance, __0);

            if (mode == StackMode.CountStack)
            {
                int cap = StackEligibility.ComputeCountStackLimit(in spec, in s);
                int absorbed = AbsorbCountIntoOwner(
                    __instance, ownerItems, in srcProps, in srcSample, cfg, cap, budgetCount, hasBurden, remBurden, nowHours, in s);
                if (absorbed > 0)
                {
                    WeightHooks.SyncOwnerWeightCache(__instance, __0);
                    __2 -= absorbed;
                    if (__2 <= 0)
                    {
                        __instance.NotifyRobotDirtyOnItemChanged(__0);
                        __result = true;
                        return false;
                    }
                }
                _skipVanillaFindStackDepth++;
                pushed = true;
                return true;
            }

            int unitUses = StackEligibility.EffectiveUnitUses(cfg.UseTimes, effectiveUses, effectiveMaxUses);
            int usesCap = StackEligibility.ComputeInstanceUseTimesMergeCap(in spec, unitUses, in s);
            if (mode == StackMode.UseTimesMerge && effectiveUses > 0
                && AbsorbUsesIntoOwner(
                    __instance, __0, ownerItems, in srcProps, in srcSample, cfg,
                    usesCap, budgetCount, effectiveUses, hasBurden, remBurden, nowHours, in s, ref __2))
            {
                __instance.NotifyRobotDirtyOnItemChanged(__0);
                __result = true;
                return false;
            }
            if (isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
            return true;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _addWarned, "TryAddItemToBag", e);
            return true;
        }
        finally { PushSkipFlag(pushed); }
    }

    private static int AbsorbCountIntoOwner(
        ItemManager im, List<ItemData> ownerItems, in MergeSourceProps srcProps, in ShelfLifeSample srcSample,
        Config_Item cfg, int cap, int budgetCount, bool hasBurden, int remBurden, float nowHours, in StackSettings s)
    {
        int remaining = budgetCount, absorbed = 0;
        float remW = remBurden;

        for (int i = 0; i < ownerItems.Count && remaining > 0; i++)
        {
            var dst = ownerItems[i];
            if (dst == null || dst.ItemCount <= 0 || dst.ItemCount >= cap) continue;
            if (dst.UseTimes > 1 || dst.MaxUseTimes > 1) continue;
            if (!StackMergeHelper.CanMergeProps(in srcProps, dst, cfg, in s, nowHours, isManualDrag: false)) continue;

            int xfer = Math.Min(remaining, cap - dst.ItemCount);
            if (hasBurden) xfer = StackMergeOps.ClampByWeight(cfg, dst, false, xfer, remW);
            if (xfer <= 0) continue;

            int oldW = hasBurden ? ItemWeightRules.GetActualWeight(cfg, dst.ItemCount, dst.UseTimes, dst.InstanceWeight) : 0;
            int oldDstCount = Math.Max(1, dst.ItemCount);
            StackMergeHelper.ApplyMergedShelfLife(dst, oldDstCount, in srcSample, xfer, cfg, nowHours, s.PerishableLifeRule);
            StackMergeHelper.ApplyMergedAnimalLife(dst, oldDstCount, srcProps.AnimalState, xfer, cfg, s.AnimalLifeRule);
            im.IncreaseItemCount(dst, xfer);
            StackMergeHelper.NotifyItemUpdated(dst);

            if (hasBurden)
            {
                int newW = ItemWeightRules.GetActualWeight(cfg, dst.ItemCount, dst.UseTimes, dst.InstanceWeight);
                remW = Math.Max(0f, remW - Math.Max(0, newW - oldW));
            }
            remaining -= xfer;
            absorbed += xfer;
        }
        return absorbed;
    }

    private static bool AbsorbUsesIntoOwner(
        ItemManager im, long ownerId, List<ItemData> ownerItems, in MergeSourceProps srcProps, in ShelfLifeSample srcSample,
        Config_Item cfg, int cap, int budgetCount, int unitUses, bool hasBurden, int remBurden,
        float nowHours, in StackSettings s, ref int itemCount)
    {
        var plan = new List<(ItemData Dst, int Space)>();
        long totalSpace = 0;
        float scanRemW = remBurden;
        for (int i = 0; i < ownerItems.Count; i++)
        {
            var dst = ownerItems[i];
            if (dst == null || dst.ItemCount != 1 || dst.UseTimes <= 0 || dst.UseTimes >= cap) continue;
            if (!StackMergeHelper.CanMergeProps(in srcProps, dst, cfg, in s, nowHours, isManualDrag: false)) continue;
            int space = cap - dst.UseTimes;
            if (hasBurden)
            {
                space = StackMergeOps.ClampByWeight(cfg, dst, true, space, scanRemW);
                if (space > 0)
                {
                    int w0 = ItemWeightRules.GetActualWeight(cfg, 1, dst.UseTimes, dst.InstanceWeight);
                    int w1 = ItemWeightRules.GetActualWeight(cfg, 1, dst.UseTimes + space, dst.InstanceWeight);
                    scanRemW = Math.Max(0f, scanRemW - Math.Max(0, w1 - w0));
                }
            }
            if (space <= 0) continue;
            plan.Add((dst, space));
            totalSpace += space;
        }
        if (plan.Count == 0 || totalSpace <= 0) return false;

        long incoming = (long)budgetCount * unitUses;
        long targetAbsorb = totalSpace >= incoming ? incoming : (totalSpace / unitUses) * unitUses;
        if (targetAbsorb <= 0) return false;

        long packagesToTransfer = !srcProps.NoPackage ? (targetAbsorb / unitUses) : 0;
        long left = targetAbsorb, absorbed = 0;
        for (int i = 0; i < plan.Count && left > 0; i++)
        {
            var (dst, space) = plan[i];
            int want = (int)Math.Min(left, space);
            if (want <= 0) continue;

            int oldDstUses = Math.Max(1, dst.UseTimes);
            StackMergeHelper.ApplyMergedShelfLife(dst, oldDstUses, in srcSample, want, cfg, nowHours, s.PerishableLifeRule);
            StackMergeHelper.ApplyMergedAnimalLife(dst, oldDstUses, srcProps.AnimalState, want, cfg, s.AnimalLifeRule);
            int newUses = dst.UseTimes + want;
            dst.MaxUseTimes = Math.Max(Math.Max(Math.Max(cfg.UseTimes, 1), dst.MaxUseTimes), newUses);
            if (packagesToTransfer > 0 && dst.NoPackage)
            {
                dst.NoPackage = false;
                packagesToTransfer--;
            }
            im.SetUseTimes(dst, newUses);
            StackMergeHelper.NotifyItemUpdated(dst);

            left -= want;
            absorbed += want;
        }

        if (absorbed <= 0) return false;
        WeightHooks.SyncOwnerWeightCache(im, ownerId);

        itemCount -= (int)(absorbed / unitUses);
        return itemCount <= 0;
    }

    private static bool FindStackableItemPrefix(
        ItemManager __instance,
        long __0, int __1, Il2CppSystem.Func<ItemData, bool> __2, bool __3, int __5, bool __6,
        ref ItemData __result)
    {
        try
        {
            if (StackMergeHelper.SuppressAutoStackForSplit)
            {
                __result = null;
                return false;
            }

            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || StackMergeHelper.IsProtectedOwner(__instance, __0)) return true;

            var cfg = StackTableManager.Cm()?.Get_Config_Item(__1);
            if (cfg == null) return true;

            var spec = StackTableManager.ToSpec(cfg);
            if (StackEligibility.Classify(in spec, in s) != StackMode.CountStack) return true;

            if (_skipVanillaFindStackDepth > 0 || cfg.Life > 0)
            {
                __result = null;
                return false;
            }

            int cap = StackEligibility.ComputeCountStackLimit(in spec, in s);
            if (__instance.OwnerCache == null || !__instance.OwnerCache.TryGetValue(__0, out var dict) || dict == null)
            {
                __result = null;
                return false;
            }

            foreach (var kv in dict)
            {
                var dst = kv.Value;
                if (dst == null || dst.ItemConfigId != __1 || dst.ItemCount <= 0 || dst.ItemCount >= cap) continue;
                if (dst.UseTimes > 1 || dst.MaxUseTimes > 1) continue;
                if (dst.Locked || dst.InstanceWeight != 0 || (dst.IsInfiniteUse && cfg.UseTimes >= 0)) continue;
                if (dst.Polluted != __3 || dst.Soaked != __6
                    || !StackMergeHelper.AreAnimalStatesCompatible(__1, __5, dst.AnimalState, s.AllowAnimalStateMerge)) continue;
                if (__2 != null && !__2.Invoke(dst)) continue;
                __result = dst;
                return false;
            }
            __result = null;
            return false;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _findWarned, "FindStackableItem", e);
            return true;
        }
    }

    private static bool TryQuickMoveItemPrefix(
        ItemManager __instance, long __0, long __1, long __2, bool __4, ref bool __result)
    {
        bool pushed = false;
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || __1 == __2) return true;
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

            var spec = StackTableManager.ToSpec(cfg);
            bool isDynamicMulti = StackEligibility.IsDynamicMultiUse(cfg.UseTimes, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse);
            var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);
            if (mode == StackMode.Excluded)
            {
                if (isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
                return true;
            }

            if (!__instance.TryGetTargetBagConfig(__2, out _, out float maxWeight, out bool checkBurden))
            {
                if (isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
                return true;
            }
            if (ItemManager.IsNeighborBasketForbidden(__2, src.ItemConfigId)
                || ItemManager.IsBagLockedBlocked(__1, __2, true)
                || VehicleConfig.IsBoxOwner(__2)
                || ItemManager.IsBagCategoryBlocked(__2, src.ItemConfigId, true))
            {
                if (isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
                return true;
            }

            bool checkMold = __4 && !ItemManager.IsMaterialRackOwner(__2);
            float nowHours = StackMergeHelper.GetNowHours();
            var targetItems = StackMergeOps.SnapshotOwnerItems(__instance, __2);
            bool movedAny = StackMergeOps.MergeItemIntoTargetList(
                __instance, src, cfg, in spec, mode, targetItems, __2, checkBurden, maxWeight, checkMold, nowHours, in s);

            if (!StackMergeOps.IsItemAlive(__instance, __0))
            {
                WeightHooks.SyncOwnerWeightCache(__instance, __1);
                WeightHooks.SyncOwnerWeightCache(__instance, __2);
                __instance.SyncBothBags(__1, __2);
                __result = true;
                return false;
            }

            if (movedAny)
            {
                WeightHooks.SyncOwnerWeightCache(__instance, __1);
                WeightHooks.SyncOwnerWeightCache(__instance, __2);
                __instance.SyncBothBags(__1, __2);
            }

            if (mode == StackMode.CountStack || isDynamicMulti) { _skipVanillaFindStackDepth++; pushed = true; }
            return true;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _quickWarned, "TryQuickMoveItem", e);
            return true;
        }
        finally { PushSkipFlag(pushed); }
    }

    private static bool ExecuteMoveBagPrefix(
        ItemManager __instance,
        long __0, long __1, int __2, bool __4, Il2CppSystem.Collections.Generic.IReadOnlyList<int> __5,
        ref bool __result)
    {
        bool pushed = false;
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || __0 == __1) return true;
            if (StackMergeHelper.IsProtectedContainer(__instance, __0)
                || StackMergeHelper.IsProtectedContainer(__instance, __1))
                return true;

            if (!__instance.TryGetTargetBagConfig(__1, out _, out float maxWeight, out bool checkBurden)) return true;

            var srcItems = StackMergeOps.SnapshotOwnerItems(__instance, __0);
            var cm = StackTableManager.Cm();
            if (srcItems.Count == 0 || cm == null) return true;

            float nowHours = StackMergeHelper.GetNowHours();
            var targetItems = StackMergeOps.SnapshotOwnerItems(__instance, __1);
            bool movedAny = false, anyRemainingEligible = false;

            for (int i = srcItems.Count - 1; i >= 0; i--)
            {
                var src = srcItems[i];
                if (src == null || src.Locked || src.ItemCount <= 0) continue;
                long srcId = src.InstanceId;
                var cfg = cm.Get_Config_Item(src.ItemConfigId);
                if (cfg == null) continue;

                if ((__2 > 0 || __2 == -2) && FurnitureTagRules.GetPickCategoryId(cfg) != __2) continue;
                if (__4 && ItemManager.IsNeighborBasketForbidden(__1, src.ItemConfigId)) { anyRemainingEligible = true; continue; }
                if (ItemManager.IsBagCategoryRejected(__1, src.ItemConfigId)) { anyRemainingEligible = true; continue; }
                if (__2 == -1 && !ItemManager.IsNeedsRefrigeration(cfg, src, nowHours)) continue;
                if (__5 != null && !ItemManager.MatchesFurnitureTagRule(__5, cfg, src, nowHours, 0)) continue;

                if (src.ItemCount > 1 && src.UseTimes > 1
                    && StackMergeHelper.NormalizeLegacyMultiUseStack(__instance, src, cfg))
                {
                    movedAny = true;
                }

                var spec = StackTableManager.ToSpec(cfg);
                var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);
                if (mode != StackMode.Excluded
                    && StackMergeOps.MergeItemIntoTargetList(
                        __instance, src, cfg, in spec, mode, targetItems, __1, checkBurden, maxWeight, false, nowHours, in s))
                    movedAny = true;

                if (StackMergeOps.IsItemAlive(__instance, srcId)) anyRemainingEligible = true;
            }

            if (movedAny)
            {
                WeightHooks.SyncOwnerWeightCache(__instance, __0);
                WeightHooks.SyncOwnerWeightCache(__instance, __1);
                if (!anyRemainingEligible)
                {
                    __instance.SyncBothBags(__0, __1);
                    __result = true;
                    return false;
                }
            }

            _skipVanillaFindStackDepth++;
            pushed = true;
            return true;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _moveBagWarned, "ExecuteMoveBag", e);
            return true;
        }
        finally { PushSkipFlag(pushed); }
    }
}
