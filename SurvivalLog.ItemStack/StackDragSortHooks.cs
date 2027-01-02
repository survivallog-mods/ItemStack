using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
using HarmonyLib;
using Il2CppInterop.Runtime;

namespace SurvivalLog.ItemStack;

internal static class StackDragSortHooks
{
    [ThreadStatic] private static long _preferredMergeTargetId;
    [ThreadStatic] private static int _manualDragDepth;
    [ThreadStatic] private static int _suppressMergeDepth;
    [ThreadStatic] private static Stack<(bool PushedDrag, long PrevTarget, bool PushedSuppress)> _dragFrames;

    private static readonly Il2CppSystem.Type BackpackUiType = Il2CppType.From(typeof(WebUI_BackpackUI));
    private static readonly Il2CppSystem.Type CookingUiType = Il2CppType.From(typeof(WebUI_Cooking));
    private static readonly Il2CppSystem.Type ToolTableUiType = Il2CppType.From(typeof(WebUI_ToolTable));
    private static readonly Il2CppSystem.Type CompressorUiType = Il2CppType.From(typeof(WebUI_Compressor));
    private static readonly Il2CppSystem.Type ShredderUiType = Il2CppType.From(typeof(WebUI_Shredder));
    private static readonly Il2CppSystem.Type DroneHubUiType = Il2CppType.From(typeof(WebUI_DroneHub));
    private static readonly Il2CppSystem.Type GreenhouseUiType = Il2CppType.From(typeof(WebUI_GreenhouseBuild));
    private static readonly Il2CppSystem.Type HusbandryUiType = Il2CppType.From(typeof(WebUI_HusbandryUpgrade));

    private static bool _findTargetWarned, _mergeOwnerWarned, _smartDropWarned, _swapWarned, _sortWarned, _hubWarned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("合并钩子(拖拽/整理)", "Harmony 实例为空"); return; }

            static MethodInfo FindIm(string name, int arity) =>
                AccessTools.GetDeclaredMethods(typeof(ItemManager)).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == arity);

            var findMerge = FindIm("FindMergeTarget", 3);
            var tryMerge = FindIm("TryMergeIntoOwner", 2);
            var smartDrop = FindIm("ExecuteSmartDrop", 1);
            var swap = FindIm("ExecuteSwap", 2);
            var hubMerge = FindIm("MergeStacksForHub", 1);

            if (findMerge == null || tryMerge == null || smartDrop == null || swap == null || hubMerge == null)
            {
                StackMergeOps.Fail("合并钩子(拖拽/整理)", "找不到 FindMergeTarget / TryMergeIntoOwner / ExecuteSmartDrop / ExecuteSwap / MergeStacksForHub");
                return;
            }

            harmony.Patch(findMerge, prefix: new HarmonyMethod(typeof(StackDragSortHooks), nameof(FindMergeTargetPrefix)));
            harmony.Patch(tryMerge, prefix: new HarmonyMethod(typeof(StackDragSortHooks), nameof(TryMergeIntoOwnerPrefix)));
            harmony.Patch(smartDrop,
                prefix: new HarmonyMethod(typeof(StackDragSortHooks), nameof(ExecuteSmartDropPrefix)),
                finalizer: new HarmonyMethod(typeof(StackDragSortHooks), nameof(PopDragContextFinalizer)));
            harmony.Patch(swap,
                prefix: new HarmonyMethod(typeof(StackDragSortHooks), nameof(ExecuteSwapPrefix)),
                finalizer: new HarmonyMethod(typeof(StackDragSortHooks), nameof(PopDragContextFinalizer)));
            harmony.Patch(hubMerge, prefix: new HarmonyMethod(typeof(StackDragSortHooks), nameof(MergeStacksForHubPrefix)));

            var sortTargets = new (Type type, string method, string prefix)[]
            {
                (typeof(Reducer_Web_BackpackUI), "Trigger_RA_Sort", nameof(SortBackpackPrefix)),
                (typeof(Reducer_Web_Cooking), "Trigger_RA_SortBag", nameof(SortCookingPrefix)),
                (typeof(Reducer_Web_ToolTable), "Trigger_RA_Sort", nameof(SortToolTablePrefix)),
                (typeof(Reducer_Web_Compressor), "Trigger_RA_Sort", nameof(SortCompressorPrefix)),
                (typeof(Reducer_Web_Shredder), "Trigger_RA_Sort", nameof(SortShredderPrefix)),
                (typeof(Reducer_Web_DroneHub), "Trigger_RA_Sort", nameof(SortDroneHubPrefix)),
                (typeof(Reducer_Web_GreenhouseBuild), "Trigger_RA_Sort", nameof(SortGreenhousePrefix)),
                (typeof(Reducer_Web_HusbandryUpgrade), "Trigger_RA_Sort", nameof(SortHusbandryPrefix)),
                (typeof(Reducer_Web_TradeUI), "Trigger_RA_Sort", nameof(SortTradePrefix)),
            };
            var patchedSorts = new List<MethodBase>(sortTargets.Length);
            foreach (var (t, mName, pName) in sortTargets)
            {
                var m = AccessTools.Method(t, mName, new[] { typeof(BaseReduxAction) });
                if (m == null) { StackMergeOps.Fail("合并钩子(拖拽/整理)", $"找不到 {t.Name}.{mName}"); return; }
                harmony.Patch(m, prefix: new HarmonyMethod(typeof(StackDragSortHooks), pName));
                patchedSorts.Add(m);
            }
            if (!StackMergeOps.HasPrefix(findMerge, harmony.Id) || !StackMergeOps.HasPrefix(tryMerge, harmony.Id)
                || !StackMergeOps.HasPrefix(smartDrop, harmony.Id) || !StackMergeOps.HasFinalizer(smartDrop, harmony.Id)
                || !StackMergeOps.HasPrefix(swap, harmony.Id) || !StackMergeOps.HasFinalizer(swap, harmony.Id)
                || !StackMergeOps.HasPrefix(hubMerge, harmony.Id) || patchedSorts.Any(m => !StackMergeOps.HasPrefix(m, harmony.Id)))
            { StackMergeOps.Fail("合并钩子(拖拽/整理)", "补丁校验失败"); return; }

            var msg = "合并钩子(拖拽/整理)已挂上：FindMergeTarget、TryMergeIntoOwner、ExecuteSmartDrop、ExecuteSwap、MergeStacksForHub 及 9 处 Trigger_RA_Sort";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("合并钩子(拖拽/整理)", e.Message); }
    }

    private static void PushDragFrame(bool pushedDrag, long prevTarget, bool pushedSuppress)
        => (_dragFrames ??= new Stack<(bool, long, bool)>()).Push((pushedDrag, prevTarget, pushedSuppress));

    private static Exception PopDragContextFinalizer(Exception __exception)
    {
        if (_dragFrames != null && _dragFrames.Count > 0)
        {
            var (pushedDrag, prevTarget, pushedSuppress) = _dragFrames.Pop();
            if (pushedDrag) { if (_manualDragDepth > 0) _manualDragDepth--; _preferredMergeTargetId = prevTarget; }
            if (pushedSuppress && _suppressMergeDepth > 0) _suppressMergeDepth--;
        }
        return __exception;
    }

    private static bool IsPerishableMultiUseOverride(Config_Item cfg, ItemData item, StackMode mode, in StackSettings s)
    {
        bool multiUse = cfg.UseTimes > 1
            || (item != null && StackEligibility.IsDynamicMultiUse(cfg.UseTimes, item.UseTimes, item.MaxUseTimes, item.IsInfiniteUse));
        return mode == StackMode.Excluded && s.AllowPerishableStack
            && multiUse && cfg.Life > 0 && cfg.StackLimit <= 1 && cfg.Category != 4;
    }

    private static bool FindMergeTargetPrefix(
        ItemManager __instance, ItemData __0, long __1, ref int __2, ref ItemData __result)
    {
        try
        {
            if (_suppressMergeDepth > 0) { __2 = 0; __result = null; return false; }

            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || __0 == null || StackMergeHelper.IsProtectedContainer(__instance, __1)) return true;

            var cfg = StackTableManager.Cm()?.Get_Config_Item(__0.ItemConfigId);
            if (cfg == null) return true;

            var spec = StackTableManager.ToSpec(cfg);
            var mode = StackEligibility.ClassifyInstance(in spec, __0.UseTimes, __0.MaxUseTimes, __0.IsInfiniteUse, in s);
            if (mode != StackMode.UseTimesMerge && !IsPerishableMultiUseOverride(cfg, __0, mode, in s)) return true;

            __2 = 0;
            __result = null;
            if (__0.ItemCount != 1 || __0.UseTimes <= 0 || __0.IsInfiniteUse) return false;
            if (__instance.OwnerCache == null || !__instance.OwnerCache.TryGetValue(__1, out var dict) || dict == null)
                return false;

            float nowHours = StackMergeHelper.GetNowHours();
            bool isManual = _manualDragDepth > 0;
            bool isFullMulti = mode == StackMode.UseTimesMerge;
            int cap = isFullMulti
                ? StackEligibility.ComputeInstanceUseTimesMergeCap(
                    in spec, StackEligibility.EffectiveUnitUses(cfg.UseTimes, __0.UseTimes, __0.MaxUseTimes), in s)
                : ItemValueDisplayHelper.GetEffectiveMaxUseTimes(__0, cfg);

            if (_preferredMergeTargetId > 0 && dict.TryGetValue(_preferredMergeTargetId, out var pref) && pref != null && pref.ItemCount == 1)
            {
                int prefLimit = isFullMulti ? cap : ItemValueDisplayHelper.GetEffectiveMaxUseTimes(pref, cfg);
                if ((isFullMulti || prefLimit == cap) && pref.UseTimes < prefLimit
                    && StackMergeHelper.CanMergeInstances(__0, pref, cfg, in s, nowHours, isManual))
                {
                    __2 = prefLimit;
                    __result = pref;
                    return false;
                }
            }

            foreach (var kv in dict)
            {
                var dst = kv.Value;
                if (dst == null || dst.ItemCount != 1) continue;
                int limit = isFullMulti ? cap : ItemValueDisplayHelper.GetEffectiveMaxUseTimes(dst, cfg);
                if (!isFullMulti && limit != cap) continue;
                if (dst.UseTimes >= limit) continue;
                if (!StackMergeHelper.CanMergeInstances(__0, dst, cfg, in s, nowHours, isManual)) continue;

                __2 = limit;
                __result = dst;
                return false;
            }
            return false;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _findTargetWarned, "FindMergeTarget", e);
            return true;
        }
    }

    private static void NormalizeIfLegacy(ItemManager im, ItemData item, Config_Item cfg)
    {
        if (item.ItemCount > 1 && item.UseTimes > 1 && StackMergeHelper.NormalizeLegacyMultiUseStack(im, item, cfg))
            WeightHooks.SyncOwnerWeightCache(im, item.OwnerId);
    }

    private static bool TryMergeIntoOwnerPrefix(
        ItemManager __instance, long __0, long __1, ref bool __result)
    {
        try
        {
            if (_suppressMergeDepth > 0) { __result = false; return false; }

            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || StackMergeHelper.IsProtectedContainer(__instance, __1)) return true;

            if (__instance.Cache == null || !__instance.Cache.TryGetValue(__0, out var src) || src == null) return true;
            if (StackMergeHelper.IsProtectedContainer(__instance, src.OwnerId)) return true;

            var cfg = StackTableManager.Cm()?.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return true;

            NormalizeIfLegacy(__instance, src, cfg);

            var spec = StackTableManager.ToSpec(cfg);
            var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);
            if (mode != StackMode.UseTimesMerge && !IsPerishableMultiUseOverride(cfg, src, mode, in s)) return true;

            if (src.OwnerId != __1 && !StackMergeOps.PassContainerCrossGates(src, src.OwnerId, __1))
            {
                __result = false;
                return false;
            }

            var dst = __instance.FindMergeTarget(src, __1, out int targetMax);
            if (dst == null || targetMax <= dst.UseTimes) { __result = false; return false; }

            int xfer = Math.Min(src.UseTimes, targetMax - dst.UseTimes);
            if (src.OwnerId != __1
                && __instance.TryGetTargetBagConfig(__1, out _, out float maxWeight, out bool checkBurden)
                && checkBurden)
            {
                float remW = Math.Max(0f, maxWeight - __instance.GetBagCurrentWeight(__1));
                xfer = StackMergeOps.ClampByWeight(cfg, dst, true, xfer, remW);
            }
            if (xfer <= 0) { __result = false; return false; }

            StackMergeOps.TransferUseTimes(__instance, src, dst, cfg, xfer, StackMergeHelper.GetNowHours(), s.PerishableLifeRule, s.AnimalLifeRule);
            __result = true;
            return false;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _mergeOwnerWarned, "TryMergeIntoOwner", e);
            return true;
        }
    }

    private static bool ExecuteSmartDropPrefix(
        ItemManager __instance, SmartDropRequest __0, ref SmartDropResult __result)
    {
        bool pushedDrag = false, pushedSuppress = false;
        long prevTarget = _preferredMergeTargetId;
        try
        {
            if (__0 == null) return true;
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || !SmartDropFeature.Enabled) return true;

            if (__instance.Cache == null || !__instance.Cache.TryGetValue(__0.ItemId, out var src) || src == null || src.ItemCount <= 0)
                return true;

            long fromOwnerId = src.OwnerId, toOwnerId = __0.ToOwnerId;
            if (StackMergeHelper.IsProtectedContainer(__instance, fromOwnerId)
                || StackMergeHelper.IsProtectedContainer(__instance, toOwnerId))
                return true;

            var fromPolicy = __instance.GetDropPolicy(fromOwnerId);
            var toPolicy = fromOwnerId == toOwnerId ? fromPolicy : __instance.GetDropPolicy(toOwnerId);
            if (!fromPolicy.AllowSwap || !toPolicy.AllowSwap || __0.DenySwap) return true;

            var hitItem = StackMergeOps.FindHitItemAtCursor(__instance, toOwnerId, src.InstanceId, __0.Cursor);
            if (hitItem == null || hitItem.ItemConfigId != src.ItemConfigId) return true;
            if (fromOwnerId != toOwnerId && ItemManager.IsCookingFurniture(toOwnerId)) return true;

            var cfg = StackTableManager.Cm()?.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return true;

            NormalizeIfLegacy(__instance, src, cfg);
            NormalizeIfLegacy(__instance, hitItem, cfg);

            var spec = StackTableManager.ToSpec(cfg);
            var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);
            bool handleMulti = mode == StackMode.UseTimesMerge || IsPerishableMultiUseOverride(cfg, src, mode, in s);
            if (!handleMulti && mode != StackMode.CountStack) return true;

            if (fromOwnerId != toOwnerId && !PassRequestCallbacks(src, toOwnerId, __0))
            {
                __instance.SyncSingleBag(fromOwnerId);
                __instance.SyncSingleBag(toOwnerId);
                __result = new SmartDropResult { Kind = SmartDropKind.Reject, ActualItemId = __0.ItemId };
                return false;
            }

            if (handleMulti)
            {
                if (fromOwnerId != toOwnerId && !StackMergeOps.PassContainerCrossGates(src, fromOwnerId, toOwnerId))
                {
                    _suppressMergeDepth++;
                    pushedSuppress = true;
                    return true;
                }
                _manualDragDepth++;
                _preferredMergeTargetId = hitItem.InstanceId;
                pushedDrag = true;
                return true;
            }

            if (!TryManualCountStackMerge(__instance, src, hitItem, cfg, in spec, in s)) return true;

            if (fromOwnerId != toOwnerId) __instance.RefreshCookingPendingIfSource(fromOwnerId);
            __result = new SmartDropResult { Kind = SmartDropKind.Merge, ActualItemId = __0.ItemId };
            return false;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _smartDropWarned, "ExecuteSmartDrop", e);
            return true;
        }
        finally { PushDragFrame(pushedDrag, prevTarget, pushedSuppress); }
    }

    private static bool ExecuteSwapPrefix(
        ItemManager __instance, long __0, long __1, ref SmartDropKind __result)
    {
        bool pushedDrag = false, pushedSuppress = false;
        long prevTarget = _preferredMergeTargetId;
        try
        {
            if (__0 == __1) return true;
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || __instance.Cache == null) return true;

            if (!__instance.Cache.TryGetValue(__0, out var src) || src == null || src.ItemCount <= 0) return true;
            if (!__instance.Cache.TryGetValue(__1, out var dst) || dst == null || dst.ItemCount <= 0) return true;
            if (src.ItemConfigId != dst.ItemConfigId) return true;

            long fromOwnerId = src.OwnerId, toOwnerId = dst.OwnerId;
            if (StackMergeHelper.IsProtectedContainer(__instance, fromOwnerId)
                || StackMergeHelper.IsProtectedContainer(__instance, toOwnerId))
                return true;

            if (!__instance.GetDropPolicy(fromOwnerId).AllowSwap) return true;
            if (fromOwnerId != toOwnerId && !__instance.GetDropPolicy(toOwnerId).AllowSwap) return true;

            var cfg = StackTableManager.Cm()?.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return true;

            NormalizeIfLegacy(__instance, src, cfg);
            NormalizeIfLegacy(__instance, dst, cfg);

            var spec = StackTableManager.ToSpec(cfg);
            var mode = StackEligibility.ClassifyInstance(in spec, src.UseTimes, src.MaxUseTimes, src.IsInfiniteUse, in s);

            if (mode == StackMode.UseTimesMerge || IsPerishableMultiUseOverride(cfg, src, mode, in s))
            {
                if (fromOwnerId != toOwnerId && !StackMergeOps.PassContainerCrossGates(src, fromOwnerId, toOwnerId))
                {
                    _suppressMergeDepth++;
                    pushedSuppress = true;
                    return true;
                }
                _manualDragDepth++;
                _preferredMergeTargetId = dst.InstanceId;
                pushedDrag = true;
                return true;
            }

            if (mode != StackMode.CountStack) return true;
            if (!TryManualCountStackMerge(__instance, src, dst, cfg, in spec, in s)) return true;

            __result = SmartDropKind.Merge;
            return false;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _swapWarned, "ExecuteSwap", e);
            return true;
        }
        finally { PushDragFrame(pushedDrag, prevTarget, pushedSuppress); }
    }

    private static bool TryManualCountStackMerge(
        ItemManager im, ItemData src, ItemData dst, Config_Item cfg, in ItemSpec spec, in StackSettings s)
    {
        if (src.UseTimes > 1 || src.MaxUseTimes > 1 || dst.UseTimes > 1 || dst.MaxUseTimes > 1) return false;
        int cap = StackEligibility.ComputeCountStackLimit(in spec, in s);
        if (dst.ItemCount >= cap) return false;

        float nowHours = StackMergeHelper.GetNowHours();
        if (!StackMergeHelper.CanMergeInstances(src, dst, cfg, in s, nowHours, isManualDrag: true)) return false;

        long fromOwnerId = src.OwnerId, toOwnerId = dst.OwnerId;
        int xfer = Math.Min(src.ItemCount, cap - dst.ItemCount);

        if (fromOwnerId != toOwnerId)
        {
            if (!StackMergeOps.PassContainerCrossGates(src, fromOwnerId, toOwnerId)) return false;
            if (im.TryGetTargetBagConfig(toOwnerId, out _, out float maxWeight, out bool checkBurden) && checkBurden)
            {
                float remW = Math.Max(0f, maxWeight - im.GetBagCurrentWeight(toOwnerId));
                xfer = StackMergeOps.ClampByWeight(cfg, dst, false, xfer, remW);
            }
        }
        if (xfer <= 0) return false;

        StackMergeOps.TransferCountStack(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
        WeightHooks.SyncOwnerWeightCache(im, fromOwnerId);
        if (fromOwnerId != toOwnerId) WeightHooks.SyncOwnerWeightCache(im, toOwnerId);
        im.SyncBothBags(fromOwnerId, toOwnerId);
        return true;
    }

    private static bool PassRequestCallbacks(ItemData src, long toOwnerId, SmartDropRequest req)
    {
        return (req?.CanLeave == null || req.CanLeave.Invoke(src.InstanceId))
            && (req?.CanEnter == null || req.CanEnter.Invoke(src.InstanceId, toOwnerId));
    }

    private static bool MergeStacksForHubPrefix(ItemManager __instance, long __0)
    {
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled || StackMergeHelper.IsProtectedOwner(__instance, __0)) return true;
            bool inTrade = StackMergeHelper.IsTradeUiActive();
            if (inTrade && !StackMergeHelper.IsTradeUiReadyForSplit()) return false;
            int merges = StackMergeHelper.ConsolidateOwner(__instance, __0, includeVanillaMultiUse: true, allowInTrade: inTrade);
            if (inTrade && merges > 0) SplitUiBridge.RequestTradeRefresh();
            return false;
        }
        catch (Exception e)
        {
            StackMergeOps.WarnOnce(ref _hubWarned, "MergeStacksForHub", e);
            return true;
        }
    }

    private static void SortBackpackPrefix(BaseReduxAction __0) => TryConsolidateForSort("BackpackUI", () =>
    {
        var st = GetUiState<State_Web_BackpackUI>(BackpackUiType);
        if (st == null) return 0;
        var ac = __0?.TryCast<Ac_BackpackUI_Sort>();
        return ac != null && ac.Side == "B" && st.IsDualBag ? st.OwnerId_B : st.OwnerId_A;
    });

    private static void SortCookingPrefix() => TryConsolidateForSort("Cooking", () =>
        GetUiState<State_Web_Cooking>(CookingUiType)?.BagOwnerId?.Value ?? 0);

    private static void SortToolTablePrefix() => TryConsolidateForSort("ToolTable", () =>
    {
        long id = GetUiState<State_Web_ToolTable>(ToolTableUiType)?.BagOwnerId?.Value ?? 0;
        return id > 0 && !ItemManager.IsMaterialRackOwner(id) ? id : 0;
    });

    private static void SortCompressorPrefix(BaseReduxAction __0) => TryConsolidateForSort("Compressor", () =>
        IsIndexZeroJson(__0?.TryCast<Ac_Compressor_Sort>()?.JsonData)
            ? (GetUiState<State_Web_Compressor>(CompressorUiType)?.CartOwnerId?.Value ?? 0) : 0);

    private static void SortShredderPrefix(BaseReduxAction __0) => TryConsolidateForSort("Shredder", () =>
    {
        if (!IsIndexZeroJson(__0?.TryCast<Ac_Shredder_Sort>()?.JsonData)) return 0;
        var st = GetUiState<State_Web_Shredder>(ShredderUiType);
        return st != null && !(st.CartIsRack?.Value ?? false) ? (st.CartOwnerId?.Value ?? 0) : 0;
    });

    private static void SortDroneHubPrefix(BaseReduxAction __0) => TryConsolidateForSort("DroneHub", () =>
    {
        var ac = __0?.TryCast<Ac_DroneHub_Sort>();
        var st = GetUiState<State_Web_DroneHub>(DroneHubUiType);
        if (ac == null || st == null) return 0;
        return ac.Store ? (st.StoreOwnerId?.Value ?? 0) : ((st.BagIsRack?.Value ?? false) ? 0 : (st.BagOwnerId?.Value ?? 0));
    });

    private static void SortGreenhousePrefix() => TryConsolidateForSort("GreenhouseBuild", () =>
        GetUiState<State_Web_GreenhouseBuild>(GreenhouseUiType) is { } st && !(st.CartIsRack?.Value ?? false) ? (st.CartOwnerId?.Value ?? 0) : 0);

    private static void SortHusbandryPrefix() => TryConsolidateForSort("HusbandryUpgrade", () =>
        GetUiState<State_Web_HusbandryUpgrade>(HusbandryUiType) is { } st && !(st.CartIsRack?.Value ?? false) ? (st.CartOwnerId?.Value ?? 0) : 0);

    private static void SortTradePrefix() => TryConsolidateForSort("TradeUI", () =>
        StackMergeHelper.IsTradeUiReadyForSplit() && StackMergeHelper.TryGetActiveTradeState() is { } st && !(st.BagIsRack?.Value ?? false) ? st.OwnerId : 0, allowInTrade: true);

    private static void TryConsolidateForSort(string source, Func<long> resolveOwner, bool allowInTrade = false)
    {
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled) return;
            var im = StackMergeHelper.World()?._ItemManager;
            if (im == null) return;
            long ownerId = resolveOwner();
            if (ownerId <= 0) return;
            int merges = StackMergeHelper.ConsolidateOwner(im, ownerId, allowInTrade: allowInTrade);
            if (allowInTrade && merges > 0)
            {
                try { Ac_TradeUI_RefreshBag.SendAction(); } catch { }
            }
        }
        catch (Exception e) { StackMergeOps.WarnOnce(ref _sortWarned, "Sort/" + source, e); }
    }

    private static T GetUiState<T>(Il2CppSystem.Type uiType) where T : BaseReduxState
    {
        if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return null;
        return BaseSingleton<ReduxUISystem>.Instance?.GetStateByUI(uiType)?.TryCast<T>();
    }

    private static bool IsIndexZeroJson(string json)
    {
        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("index", out var prop) && prop.GetInt32() == 0;
        }
        catch { return false; }
    }
}
