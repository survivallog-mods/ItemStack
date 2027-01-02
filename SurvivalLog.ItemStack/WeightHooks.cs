using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
using HarmonyLib;

namespace SurvivalLog.ItemStack;

internal static class WeightHooks
{
    private const float RatioEpsilon = 0.0001f;

    [ThreadStatic] private static bool _inSync;
    [ThreadStatic] private static int _deferRemoveDepth;

    private static bool _weightWarned;
    private static bool _syncWarned;
    private static bool _startWarned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { Fail("Harmony 实例为空"); return; }

            var getActualWeight = AccessTools.Method(typeof(ItemWeightRules), "GetActualWeight",
                new[] { typeof(Config_Item), typeof(int), typeof(int), typeof(int) });
            var updateOwnerBagWeight = AccessTools.Method(typeof(ItemManager), "UpdateOwnerBagWeight",
                new[] { typeof(long), typeof(int), typeof(int), typeof(int) });
            var removeFromOwner = AccessTools.Method(typeof(ItemManager), "RemoveItemFromOwnerCache",
                new[] { typeof(long), typeof(long), typeof(bool) });
            var detachFromOwner = AccessTools.Method(typeof(ItemManager), "DetachItemFromOwnerCaches",
                new[] { typeof(ItemData), typeof(long) });
            var startBattle = AccessTools.Method(typeof(ItemManager), "StartBattle",
                new[] { typeof(GameSaveData) });

            if (getActualWeight == null || updateOwnerBagWeight == null
                || removeFromOwner == null || detachFromOwner == null || startBattle == null)
            {
                Fail("找不到 ItemWeightRules.GetActualWeight / UpdateOwnerBagWeight / RemoveItemFromOwnerCache / DetachItemFromOwnerCaches / StartBattle");
                return;
            }

            harmony.Patch(getActualWeight, prefix: new HarmonyMethod(typeof(WeightHooks), nameof(GetActualWeightPrefix)));
            harmony.Patch(updateOwnerBagWeight, postfix: new HarmonyMethod(typeof(WeightHooks), nameof(UpdateOwnerBagWeightPostfix)));
            harmony.Patch(removeFromOwner,
                prefix: new HarmonyMethod(typeof(WeightHooks), nameof(RemoveFromOwnerPrefix)),
                finalizer: new HarmonyMethod(typeof(WeightHooks), nameof(RemoveFromOwnerFinalizer)));
            harmony.Patch(detachFromOwner, postfix: new HarmonyMethod(typeof(WeightHooks), nameof(DetachFromOwnerCachesPostfix)));
            harmony.Patch(startBattle, postfix: new HarmonyMethod(typeof(WeightHooks), nameof(StartBattlePostfix)));

            if (!HasPrefix(getActualWeight, harmony.Id)
                || !HasPostfix(updateOwnerBagWeight, harmony.Id)
                || !HasPrefix(removeFromOwner, harmony.Id)
                || !HasFinalizer(removeFromOwner, harmony.Id)
                || !HasPostfix(detachFromOwner, harmony.Id)
                || !HasPostfix(startBattle, harmony.Id))
            {
                Fail("补丁校验失败：负重钩子未完整挂上");
                return;
            }

            var msg = "负重钩子已挂上：GetActualWeight prefix、UpdateOwnerBagWeight postfix、RemoveItemFromOwnerCache prefix/finalizer、DetachItemFromOwnerCaches postfix、StartBattle postfix";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { Fail(e.Message); }
    }

    internal static void SyncOwnerWeightCache(ItemManager im, long ownerId) => _ = SyncOwnerWeightCacheCore(im, ownerId);

    internal static void RefreshAllLoadedOwners() => RefreshOwners(World()?._ItemManager, "热更");

    private static bool GetActualWeightPrefix(Config_Item __0, int __1, int __2, int __3, ref int __result)
    {
        try
        {
            if (__0 == null) return true;
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled)
            {
                if (__1 > 1 || (__0.UseTimes > 1 && __2 > __0.UseTimes))
                {
                    var disabledSpec = new WeightItemSpec(__0.StackLimit, __0.weight, __0.UseTimes, __0.CutProductId, __0.KeepWeightOnUse);
                    __result = WeightMath.ComputeBaseWeight(in disabledSpec, __1, __2, __3);
                    return false;
                }
                return true;
            }

            var spec = new WeightItemSpec(__0.StackLimit, __0.weight, __0.UseTimes, __0.CutProductId, __0.KeepWeightOnUse);
            __result = WeightMath.ComputeActualWeight(in spec, __1, __2, __3, s.WeightRatio);
            return false;
        }
        catch (Exception e)
        {
            WarnOnce(ref _weightWarned, "GetActualWeight", e);
            return true;
        }
    }

    private static void UpdateOwnerBagWeightPostfix(ItemManager __instance, long __0, int __2, int __3)
    {
        if (_inSync || _deferRemoveDepth > 0) return;
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (ShouldSyncOnWeightChange(__instance, __0, in s, __2, __3))
                SyncOwnerWeightCache(__instance, __0);
        }
        catch (Exception e) { WarnOnce(ref _syncWarned, "UpdateOwnerBagWeight", e); }
    }

    private static void RemoveFromOwnerPrefix() => _deferRemoveDepth++;

    private static Exception RemoveFromOwnerFinalizer(
        ItemManager __instance, long __0, bool __2, ItemData __result, Exception __exception)
    {
        if (_deferRemoveDepth > 0) _deferRemoveDepth--;
        if (__exception == null && _deferRemoveDepth == 0 && __result != null && !_inSync
            && (__2 || __result.ItemCount <= 0))
        {
            try
            {
                var s = ItemStackConfig.Snapshot();
                if (ShouldSyncOnWeightChange(__instance, __0, in s, __result.ItemConfigId, __result.ItemCount, __result))
                    SyncOwnerWeightCache(__instance, __0);
            }
            catch (Exception e) { WarnOnce(ref _syncWarned, "RemoveItemFromOwnerCache", e); }
        }
        return __exception;
    }

    private static void DetachFromOwnerCachesPostfix(ItemManager __instance, ItemData __0, long __1)
    {
        if (_inSync || __0 == null) return;
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (__1 > 0 && ShouldSyncOnWeightChange(__instance, __1, in s, __0.ItemConfigId, __0.ItemCount, __0))
                SyncOwnerWeightCache(__instance, __1);
            long itemOwner = __0.OwnerId;
            if (itemOwner > 0 && itemOwner != __1
                && ShouldSyncOnWeightChange(__instance, itemOwner, in s, __0.ItemConfigId, __0.ItemCount, __0))
                SyncOwnerWeightCache(__instance, itemOwner);
        }
        catch (Exception e) { WarnOnce(ref _syncWarned, "DetachItemFromOwnerCaches", e); }
    }

    private static void StartBattlePostfix(ItemManager __instance)
    {
        try
        {
            var im = __instance ?? World()?._ItemManager;
            var s = ItemStackConfig.Snapshot();
            if (s.Enabled || AnyOwnerHasLegacyStackedOrMerged(im))
                RefreshOwners(im, "进档");
        }
        catch (Exception e) { WarnOnce(ref _startWarned, "StartBattle", e); }
    }

    private static bool ShouldSyncOnWeightChange(
        ItemManager im, long ownerId, in StackSettings s, int itemConfigId, int itemCountHint = 0, ItemData item = null)
    {
        if (s.Enabled && (Math.Abs(s.WeightRatio - 1.0f) > RatioEpsilon || s.AllowMultiUseMerge))
            return true;
        if (Math.Abs(itemCountHint) > 1)
            return true;
        if (item != null && (item.ItemCount <= 0 || IsLegacyStackedOrMerged(item)))
            return true;
        if (itemConfigId <= 0 || IsMultiUseConfig(itemConfigId))
            return true;
        return OwnerHasLegacyStackedOrMerged(im, ownerId);
    }

    private static bool IsMultiUseConfig(int itemConfigId)
    {
        try
        {
            var cfg = StackTableManager.Cm()?.Get_Config_Item(itemConfigId);
            return cfg != null && cfg.UseTimes > 1;
        }
        catch { return false; }
    }

    private static bool IsLegacyStackedOrMerged(ItemData item)
    {
        if (item == null) return false;
        try
        {
            var cfg = StackTableManager.Cm()?.Get_Config_Item(item.ItemConfigId);
            if (cfg == null) return item.ItemCount > 1;
            if (item.ItemCount > 1 && item.ItemCount > cfg.StackLimit) return true;
            int cfgUses = Math.Max(1, cfg.UseTimes);
            return item.UseTimes > cfgUses || item.MaxUseTimes > cfgUses;
        }
        catch { return false; }
    }

    private static bool OwnerHasLegacyStackedOrMerged(ItemManager im, long ownerId)
    {
        try
        {
            if (im == null || ownerId <= 0 || im.OwnerCache == null) return false;
            if (!im.OwnerCache.TryGetValue(ownerId, out var dict) || dict == null) return false;
            foreach (var kv in dict)
            {
                if (IsLegacyStackedOrMerged(kv.Value)) return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static bool AnyOwnerHasLegacyStackedOrMerged(ItemManager im)
    {
        try
        {
            if (im?.OwnerCache == null) return false;
            foreach (var entry in im.OwnerCache)
            {
                if (OwnerHasLegacyStackedOrMerged(im, entry.Key)) return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static bool SyncOwnerWeightCacheCore(ItemManager im, long ownerId)
    {
        if (_inSync || im == null || ownerId <= 0) return false;

        _inSync = true;
        try
        {
            if (ItemManager.IsSyntheticBagOwner(ownerId)) return false;

            var agent = World()?._AgentManager?.GetAgent(ownerId);
            if (agent == null) return false;

            var bagComp = AgentTools.GetAgentComponent<BagComponent>(agent);
            var stateComp = AgentTools.GetAgentComponent<BagStateComponent>(agent);
            if (bagComp == null && stateComp == null) return false;

            int exactWeight = CalcOwnerWeightReadOnly(im, ownerId);
            bool changed = false;
            if (bagComp != null && SyncBagComponent(bagComp, exactWeight)) changed = true;
            if (stateComp != null && SyncBagStateComponent(stateComp, exactWeight)) changed = true;
            return changed;
        }
        catch (Exception e)
        {
            WarnOnce(ref _syncWarned, "SyncOwnerWeightCache", e);
            return false;
        }
        finally
        {
            _inSync = false;
        }
    }

    private static int CalcOwnerWeightReadOnly(ItemManager im, long ownerId)
    {
        if (im?.OwnerCache == null || !im.OwnerCache.TryGetValue(ownerId, out var dict) || dict == null)
            return 0;

        long total = 0;
        foreach (var kv in dict)
        {
            var item = kv.Value;
            if (item == null || item.OwnerId != ownerId || item.ItemCount <= 0) continue;
            int w = im.GetItemActualWeight(item);
            if (w > 0) total += w;
        }
        return total > int.MaxValue ? int.MaxValue : (int)total;
    }

    private static bool SyncBagComponent(BagComponent bagComp, int exactWeight)
    {
        int cur = bagComp.GetBagWeight();
        if (cur == exactWeight) return false;

        long diff = (long)exactWeight - cur;
        if (diff > 0 && diff <= int.MaxValue) bagComp.AddBagWeight((int)diff);
        else if (diff < 0 && -diff <= int.MaxValue) bagComp.RemoveBagWeight((int)(-diff));
        else bagComp.BagWeight = exactWeight;

        try { bagComp.CheckOverweightBuff(); } catch { }
        return true;
    }

    private static bool SyncBagStateComponent(BagStateComponent stateComp, int exactWeight)
    {
        int cur = stateComp.CurrentWeight;
        if (cur == exactWeight) return false;

        long diff = (long)exactWeight - cur;
        if (diff >= int.MinValue && diff <= int.MaxValue) stateComp.UpdateBagWeight((int)diff);
        else stateComp.CurrentWeight = exactWeight;
        return true;
    }

    private static void RefreshOwners(ItemManager im, string reason)
    {
        if (im == null) return;
        try
        {
            var ownerCache = im.OwnerCache;
            var ownerIds = new List<long>();
            if (ownerCache != null)
            {
                foreach (var entry in ownerCache)
                    ownerIds.Add(entry.Key);
            }

            int adjusted = 0;
            for (int i = 0; i < ownerIds.Count; i++)
            {
                if (SyncOwnerWeightCacheCore(im, ownerIds[i]))
                    adjusted++;
            }

            try
            {
                if (BaseSingleton<ReduxUISystem>.IsInstanceCreated)
                    Ac_Item_RefreshAllBagViews.SendAction();
            }
            catch { }

            var s = ItemStackConfig.Snapshot();
            ItemStackTrace.Write(
                $"[负重同步/{reason}] 容器={ownerIds.Count} 校正={adjusted} Enabled={s.Enabled} WeightRatio={s.WeightRatio:0.##}");
        }
        catch (Exception e) { WarnOnce(ref _syncWarned, "RefreshOwners", e); }
    }

    private static BattleLogicWorld World()
    {
        try { return BaseSingleton<BattleLogicWorld>.IsInstanceCreated ? BaseSingleton<BattleLogicWorld>.Instance : null; }
        catch { return null; }
    }

    private static bool HasPrefix(MethodBase m, string id) => Harmony.GetPatchInfo(m)?.Prefixes.Any(p => p.owner == id) == true;
    private static bool HasPostfix(MethodBase m, string id) => Harmony.GetPatchInfo(m)?.Postfixes.Any(p => p.owner == id) == true;
    private static bool HasFinalizer(MethodBase m, string id) => Harmony.GetPatchInfo(m)?.Finalizers.Any(p => p.owner == id) == true;

    private static void Fail(string why)
    {
        var msg = "负重钩子未生效——本会话按官方负重：" + why;
        try { ItemStackPlugin.Log?.LogError("[ItemStack] " + msg); } catch { }
        ItemStackTrace.Write("[错误] " + msg);
    }

    private static void WarnOnce(ref bool warned, string stage, Exception e)
    {
        if (warned) return;
        warned = true;
        try { ItemStackPlugin.Log?.LogWarning($"[ItemStack] 负重钩子 {stage} 异常（后续静默）：{e.Message}"); } catch { }
        ItemStackTrace.Write($"[警告] 负重钩子 {stage} 异常：{e.Message}");
    }
}
