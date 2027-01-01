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

internal static class HusbandrySafetyHooks
{
    private readonly record struct ExpireFrame(long OrigId, long OwnerId, Vector2Int BagPos, int OrigUses, int OrigMaxUses);

    [ThreadStatic] private static int _putDepth;
    [ThreadStatic] private static Stack<ExpireFrame> _expireFrames;
    private static bool _putWarned, _intactWarned, _expireWarned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("养殖活体防吞钩子", "Harmony 实例为空"); return; }

            static MethodInfo M(Type t, string n, params Type[] p) => AccessTools.Method(t, n, p);
            Type furn = typeof(Furniture), im = typeof(ItemManager);
            var id = harmony.Id;

            if (!Patch(harmony, id, M(furn, "PutHusbandryItem", typeof(long), typeof(long), typeof(int), typeof(int), typeof(bool)), pre: nameof(EnterPutPrefix), fin: nameof(ExitPutFinalizer))
                || !Patch(harmony, id, M(furn, "PutAquariumFish", typeof(AquariumComponent), typeof(long)), pre: nameof(EnterPutPrefix), fin: nameof(ExitPutFinalizer))
                || !Patch(harmony, id, M(furn, "TryRatCageMouseAdd", typeof(long)), pre: nameof(EnterPutPrefix), fin: nameof(ExitPutFinalizer))
                || !Patch(harmony, id, M(im, "CostItem", typeof(long), typeof(long), typeof(int), typeof(bool)), pre: nameof(CostItemPrefix))
                || !Patch(harmony, id, M(furn, "IsHusbandryIntact", typeof(ItemData)), post: nameof(IsHusbandryIntactPostfix))
                || !Patch(harmony, id, M(furn, "IsIntactLiveMouse", typeof(ItemData)), post: nameof(IsIntactLiveMouseItemPostfix))
                || !Patch(harmony, id, M(typeof(Reducer_Web_Husbandry), "IsIntactLive", typeof(Data_Item)), post: nameof(IsIntactDataItemPostfix))
                || !Patch(harmony, id, M(typeof(Reducer_Web_RatCage), "IsIntactLiveMouse", typeof(Data_Item), typeof(Config_Item)), post: nameof(IsIntactRatMouseDataPostfix))
                || !Patch(harmony, id, M(typeof(Reducer_Web_RatCage), "IsIntactLiveMouseById", typeof(State_Data_Item), typeof(long)), post: nameof(IsIntactRatMouseByIdPostfix))
                || !Patch(harmony, id, M(im, "TryExpireHusbandryAnimal", typeof(ItemData), typeof(Config_Item), typeof(int)), pre: nameof(TryExpirePrefix), post: nameof(TryExpirePostfix), fin: nameof(TryExpireFinalizer)))
                return;

            const string msg = "养殖活体防吞钩子已挂上：入笼/入鱼缸/入鼠笼原地扣 1 整只、合并活体完整度判定、活体过期变尸体保留总次数";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("养殖活体防吞钩子", e.Message); }
    }

    private static bool Patch(Harmony h, string id, MethodBase m, string pre = null, string post = null, string fin = null)
    {
        if (m == null) { StackMergeOps.Fail("养殖活体防吞钩子", $"找不到目标方法（{pre ?? post ?? fin}）"); return false; }
        HarmonyMethod Hm(string n) => n != null ? new HarmonyMethod(typeof(HusbandrySafetyHooks), n) : null;
        h.Patch(m, Hm(pre), Hm(post), finalizer: Hm(fin));
        var info = Harmony.GetPatchInfo(m);
        if ((pre != null && info?.Prefixes.Any(p => p.owner == id) != true)
            || (post != null && info?.Postfixes.Any(p => p.owner == id) != true)
            || (fin != null && info?.Finalizers.Any(p => p.owner == id) != true))
        {
            StackMergeOps.Fail("养殖活体防吞钩子", $"补丁校验失败：{m.DeclaringType?.Name}.{m.Name}");
            return false;
        }
        return true;
    }

    private static void EnterPutPrefix() => _putDepth++;

    private static Exception ExitPutFinalizer(Exception __exception)
    {
        if (_putDepth > 0) _putDepth--;
        return __exception;
    }

    private static bool CostItemPrefix(ItemManager __instance, long __1, int __2)
    {
        if (_putDepth <= 0 || __2 != 1) return true;
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled || __instance?.Cache == null) return true;
            if (!__instance.Cache.TryGetValue(__1, out var item) || item == null) return true;
            if (item.ItemCount != 1 || item.IsInfiniteUse) return true;

            var cm = StackTableManager.Cm();
            if (cm == null) return true;
            var cfg = cm.Get_Config_Item(item.ItemConfigId);
            if (cfg == null || cfg.UseTimes <= 1 || cm.FindHusbandryByLiveItem(cfg.ID) == null) return true;

            int traits = HusbandryRules.UnpackTraits(item.AnimalState);
            if (!AnimalStateMatch.TryPlanHusbandryPutDeduction(
                    item.ItemCount, item.UseTimes, cfg.UseTimes, traits,
                    out int nextUses, out int nextMaxUses))
                return true;

            item.MaxUseTimes = nextMaxUses;
            __instance.SetUseTimes(item, nextUses);
            WeightHooks.SyncOwnerWeightCache(__instance, item.OwnerId);
            StackMergeHelper.NotifyItemUpdated(item);
            __instance.SyncSingleBag(item.OwnerId);
            try { Ac_Item_RefreshAllBagViews.SendAction(); } catch { }
            return false;
        }
        catch (Exception e)
        {
            WarnOnce(ref _putWarned, "CostItem", e);
            return true;
        }
    }

    private static void IsHusbandryIntactPostfix(ItemData __0, ref bool __result)
    {
        if (__result || __0 == null) return;
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled) return;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(__0.ItemConfigId);
            if (cfg == null || cfg.UseTimes <= 1) return;
            int traits = HusbandryRules.UnpackTraits(__0.AnimalState);
            if (AnimalStateMatch.IsIntactMergedLive(__0.UseTimes, __0.MaxUseTimes, cfg.UseTimes, traits))
                __result = true;
        }
        catch (Exception e) { WarnOnce(ref _intactWarned, "IsHusbandryIntact", e); }
    }

    private static void IsIntactLiveMouseItemPostfix(ItemData __0, ref bool __result)
        => IsHusbandryIntactPostfix(__0, ref __result);

    private static void IsIntactDataItemPostfix(Data_Item __0, ref bool __result)
    {
        if (__result || __0 == null) return;
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled) return;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(__0.ItemConfigId);
            if (cfg == null || cfg.UseTimes <= 1) return;
            int traits = HusbandryRules.UnpackTraits(__0.AnimalState);
            if (AnimalStateMatch.IsIntactMergedLive(__0.UseTimes, __0.MaxUseTimes, cfg.UseTimes, traits))
                __result = true;
        }
        catch (Exception e) { WarnOnce(ref _intactWarned, "IsIntactDataItem", e); }
    }

    private static void IsIntactRatMouseDataPostfix(Data_Item __0, Config_Item __1, ref bool __result)
    {
        if (__result || __0 == null || __1 == null || __1.UseTimes <= 1) return;
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled) return;
            int traits = HusbandryRules.UnpackTraits(__0.AnimalState);
            if (AnimalStateMatch.IsIntactMergedLive(__0.UseTimes, __0.MaxUseTimes, __1.UseTimes, traits))
                __result = true;
        }
        catch (Exception e) { WarnOnce(ref _intactWarned, "IsIntactRatMouseData", e); }
    }

    private static void IsIntactRatMouseByIdPostfix(State_Data_Item __0, long __1, ref bool __result)
    {
        if (__result || __0?.Cache == null) return;
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled) return;
            if (!__0.Cache.TryGetValue(__1, out var data) || data == null) return;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(data.ItemConfigId);
            if (cfg == null || cfg.UseTimes <= 1) return;
            int traits = HusbandryRules.UnpackTraits(data.AnimalState);
            if (AnimalStateMatch.IsIntactMergedLive(data.UseTimes, data.MaxUseTimes, cfg.UseTimes, traits))
                __result = true;
        }
        catch (Exception e) { WarnOnce(ref _intactWarned, "IsIntactRatMouseById", e); }
    }

    private static void TryExpirePrefix(ItemData __0, Config_Item __1)
    {
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled || __0 == null || __1 == null || __1.UseTimes <= 1) return;
            int traits = HusbandryRules.UnpackTraits(__0.AnimalState);
            int unitUses = AnimalStateMatch.ComputeLiveUnitUses(__1.UseTimes, traits);
            if (__0.UseTimes <= unitUses) return;

            (_expireFrames ??= new()).Push(new ExpireFrame(
                __0.InstanceId, __0.OwnerId, __0.BagPos, __0.UseTimes, __0.MaxUseTimes));
        }
        catch (Exception e) { WarnOnce(ref _expireWarned, "TryExpirePrefix", e); }
    }

    private static void TryExpirePostfix(ItemManager __instance, ItemData __0, bool __result)
    {
        try
        {
            if (!__result || __0 == null || _expireFrames == null || _expireFrames.Count == 0) return;
            var frame = _expireFrames.Peek();
            if (frame.OrigId != __0.InstanceId) return;

            if (__instance?.OwnerCache == null
                || !__instance.OwnerCache.TryGetValue(frame.OwnerId, out var dict)
                || dict == null)
                return;

            var cm = StackTableManager.Cm();
            if (cm == null) return;

            foreach (var kv in dict)
            {
                var cand = kv.Value;
                if (cand == null || cand.InstanceId == frame.OrigId) continue;
                if (cand.BagPos.x != frame.BagPos.x || cand.BagPos.y != frame.BagPos.y) continue;
                var cCfg = cm.Get_Config_Item(cand.ItemConfigId);
                if (cCfg == null || cCfg.UseTimes <= 1 || cand.UseTimes >= frame.OrigUses) continue;

                cand.MaxUseTimes = Math.Max(Math.Max(cand.MaxUseTimes, frame.OrigMaxUses), frame.OrigUses);
                __instance.SetUseTimes(cand, frame.OrigUses);
                WeightHooks.SyncOwnerWeightCache(__instance, frame.OwnerId);
                StackMergeHelper.NotifyItemUpdated(cand);
                __instance.SyncSingleBag(frame.OwnerId);
                break;
            }
        }
        catch (Exception e) { WarnOnce(ref _expireWarned, "TryExpirePostfix", e); }
    }

    private static Exception TryExpireFinalizer(ItemData __0, Exception __exception)
    {
        try
        {
            if (_expireFrames != null && _expireFrames.Count > 0 && __0 != null && _expireFrames.Peek().OrigId == __0.InstanceId)
                _expireFrames.Pop();
        }
        catch (Exception e) { WarnOnce(ref _expireWarned, "TryExpireFinalizer", e); }
        return __exception;
    }

    private static void WarnOnce(ref bool warned, string stage, Exception e)
    {
        if (warned) return;
        warned = true;
        try { ItemStackPlugin.Log?.LogWarning($"[ItemStack] 养殖活体防吞钩子 {stage} 异常（后续静默）：{e.Message}"); } catch { }
        ItemStackTrace.Write($"[警告] 养殖活体防吞钩子 {stage} 异常：{e.Message}");
    }
}
