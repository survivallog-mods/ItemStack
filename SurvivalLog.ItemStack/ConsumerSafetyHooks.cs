using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.StrangerTrade;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using KvList = Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.KeyValuePair<int, int>>;

namespace SurvivalLog.ItemStack;

internal static class ConsumerSafetyHooks
{
    private readonly record struct ItemSnap(
        long InstanceId, long OwnerId, int ConfigId, int Count, int StartTime, int TimeLeft, float TimeLeftFrac,
        float TimeScale, int OrigLife, int UseTimes, int MaxUseTimes, Vector2Int BagPos, Il2CppStructArray<float> Vd,
        Il2CppStructArray<float> EffectEnd, int Burn, bool Polluted, bool NoPackage, int Weight, int AnimalState, bool Soaked)
    {
        internal static ItemSnap Of(ItemData it, int count) => new(
            it.InstanceId, it.OwnerId, it.ItemConfigId, count, it.StartTime, it.TimeLeft, it.TimeLeftFrac, it.TimeScale,
            it.OriginalTimeLeft, it.UseTimes, it.MaxUseTimes, it.BagPos, it.InstanceVD, it.InstanceEffectEnd,
            it.InstanceBurnValue, it.Polluted, it.NoPackage, it.InstanceWeight, it.AnimalState, it.Soaked);
    }

    private static readonly Dictionary<long, long> _countSplitToSrc = new();
    [ThreadStatic] private static Stack<(IntPtr ReqPtr, long OrigId, long SplitId, long FromOwnerId, bool OrigDenySwap)> _smartDropFrames;
    [ThreadStatic] private static Stack<(long ItemId, bool PrevSuppress)> _quickCookFrames;
    [ThreadStatic] private static Stack<(IntPtr Ptr, (List<ItemSnap> Items, bool IsHotPot) Val)> _cookSettleFrames;
    [ThreadStatic] private static Stack<(IntPtr Ptr, Queue<(int ConfigId, int Extra)> Val)> _brewFrames;
    [ThreadStatic] private static int _ratCageFoodDepth;
    [ThreadStatic] private static (int ConfigId, int Extra) _ratCagePendingReturn;
    [ThreadStatic] private static Stack<(long ItemId, Config_Item Cfg, int PrevLimit)> _useItemFrames;
    [ThreadStatic] private static bool _inExtraReturn;
    private static bool _cookWarned, _bartendWarned, _brewWarned, _ratWarned, _tradeWarned, _useItemWarned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("消费安全钩子", "Harmony 实例为空"); return; }
            static MethodInfo M(Type t, string n, params Type[] p) => AccessTools.Method(t, n, p);
            Type im = typeof(ItemManager), furn = typeof(Furniture);
            var id = harmony.Id;
            if (!Patch(harmony, id, M(im, "TryPreSplitForCooking", typeof(long), typeof(long)), pre: nameof(TryPreSplitForCookingPrefix))
                || !Patch(harmony, id, M(im, "WouldSplitForCooking", typeof(ItemData)), post: nameof(WouldSplitForCookingPostfix))
                || !Patch(harmony, id, M(im, "UndoSplit", typeof(long), typeof(long)), pre: nameof(UndoSplitPrefix))
                || !Patch(harmony, id, M(im, "ExecuteSmartDrop", typeof(SmartDropRequest)), pre: nameof(ExecuteSmartDropPrefix), fin: nameof(ExecuteSmartDropFinalizer))
                || !Patch(harmony, id, M(im, "CookingQuickMoveCore", typeof(long), typeof(long), typeof(long), typeof(bool)), pre: nameof(CookingQuickMoveCorePrefix), fin: nameof(CookingQuickMoveCoreFinalizer))
                || !Patch(harmony, id, M(furn, "SettleCookingResult", typeof(int), typeof(Config_FurnitureCook)), pre: nameof(SettleCookingPrefix), fin: nameof(SettleCookFinalizer))
                || !Patch(harmony, id, M(furn, "SettleHotPotResult", typeof(CookingComponent)), pre: nameof(SettleHotPotPrefix), fin: nameof(SettleCookFinalizer))
                || !Patch(harmony, id, M(furn, "CollectBartendStock"), post: nameof(CollectBartendStockPostfix))
                || !Patch(harmony, id, M(furn, "CostBartendIngredients", typeof(Il2CppSystem.Collections.Generic.List<int>)), pre: nameof(CostBartendIngredientsPrefix))
                || !Patch(harmony, id, M(im, "ConsumeUseTimesByConfigId", typeof(long), typeof(int), typeof(int)), pre: nameof(ConsumeUseTimesByConfigIdPrefix))
                || !Patch(harmony, id, M(furn, "TryFinishBrew"), pre: nameof(TryFinishBrewPrefix), fin: nameof(TryFinishBrewFinalizer))
                || !Patch(harmony, id, M(furn, "ConsumeRatCageFood", typeof(RatCageComponent), typeof(float)), pre: nameof(ConsumeRatCageFoodPrefix), fin: nameof(ConsumeRatCageFoodFinalizer))
                || !Patch(harmony, id, M(furn, "AcquireRatCageFoodHead"), post: nameof(AcquireRatCageFoodHeadPostfix))
                || !Patch(harmony, id, M(im, "ResolveConsumeReturnItems", typeof(int), typeof(long), typeof(bool)), post: nameof(ResolveConsumeReturnItemsPostfix))
                || !Patch(harmony, id, M(im, "UseItem", typeof(long), typeof(long), typeof(bool)), pre: nameof(UseItemPrefix), fin: nameof(UseItemFinalizer))
                || !Patch(harmony, id, AccessTools.GetDeclaredMethods(typeof(TradeValueUses)).FirstOrDefault(m => m.Name == "Effective" && m.GetParameters().Length == 4), post: nameof(TradeValueEffectivePostfix)))
                return;

            const string msg = "消费安全钩子已挂上：烹饪/火锅预拆与兜底、调酒库存/扣减、酿酒与鼠笼返还空瓶、永久道具防误扣、多次品交易定价";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("消费安全钩子", e.Message); }
    }

    private static bool Patch(Harmony h, string id, MethodBase m, string pre = null, string post = null, string fin = null)
    {
        if (m == null) { StackMergeOps.Fail("消费安全钩子", $"找不到目标方法（{pre ?? post ?? fin}）"); return false; }
        HarmonyMethod Hm(string n) => n != null ? new HarmonyMethod(typeof(ConsumerSafetyHooks), n) : null;
        h.Patch(m, Hm(pre), Hm(post), finalizer: Hm(fin));
        if ((pre != null && !StackMergeOps.HasPrefix(m, id)) || (post != null && !HasPostfix(m, id)) || (fin != null && !StackMergeOps.HasFinalizer(m, id)))
        { StackMergeOps.Fail("消费安全钩子", $"补丁校验失败：{m.DeclaringType?.Name}.{m.Name}"); return false; }
        return true;
    }

    private static bool HasPostfix(MethodBase m, string id) => Harmony.GetPatchInfo(m)?.Postfixes.Any(p => p.owner == id) == true;
    private static int CeilDiv(int num, int den) => ConsumerMath.CeilDiv(num, den);
    internal static long GetLeadingRoleId() { try { return StackMergeHelper.World()?._AgentManager?.GetLeadingRoleId() ?? 0L; } catch { return 0L; } }
    internal static void AppendKvList(KvList dst, KvList src) { if (dst != null && src != null) for (int i = 0; i < src.Count; i++) dst.Add(src[i]); }
    private static void SyncOwner(ItemManager im, long ownerId) { WeightHooks.SyncOwnerWeightCache(im, ownerId); im.SyncSingleBag(ownerId); }
    private static bool TryPopFurn<T>(Stack<(IntPtr Ptr, T Val)> stk, Furniture f, out T val)
    { if (stk != null && stk.Count > 0 && f != null && stk.Peek().Ptr == f.Pointer) { val = stk.Pop().Val; return true; } val = default; return false; }

    private static ItemData AddFromSnap(ItemManager im, in ItemSnap s, bool skipBagPos)
    {
        bool prev = StackMergeHelper.SuppressAutoStackForSplit;
        StackMergeHelper.SuppressAutoStackForSplit = true;
        ItemData added;
        try { added = im.AddItem(s.OwnerId, s.ConfigId, s.Count, s.StartTime, s.TimeLeft, s.BagPos, s.UseTimes, skipBagPos,
            s.TimeScale, s.Vd, s.EffectEnd, s.MaxUseTimes, s.Burn, s.Polluted, false, s.NoPackage, s.Weight, s.AnimalState, s.Soaked, s.OrigLife, new Il2CppSystem.Nullable<Vector2Int>(), ownStack: true); }
        finally { StackMergeHelper.SuppressAutoStackForSplit = prev; }
        if (added != null) { added.TimeLeftFrac = s.TimeLeftFrac; added.OriginalTimeLeft = s.OrigLife; }
        return added;
    }

    private static ItemData CreateSingleCountSplit(ItemManager im, ItemData src)
    {
        if (im == null || src == null || src.ItemCount <= 1) return null;
        var snap = ItemSnap.Of(src, 1);
        var split = AddFromSnap(im, in snap, skipBagPos: true);
        if (split == null) return null;
        im.DecreaseItemCount(src, 1);
        StackMergeHelper.NotifyItemUpdated(src);
        WeightHooks.SyncOwnerWeightCache(im, src.OwnerId);
        if (_countSplitToSrc.Count >= 64 && im.Cache != null)
            foreach (var k in _countSplitToSrc.Where(kv => !im.Cache.TryGetValue(kv.Key, out var sp) || sp == null || !im.Cache.TryGetValue(kv.Value, out var sr) || sr == null || sp.OwnerId != sr.OwnerId).Select(kv => kv.Key).ToList())
                _countSplitToSrc.Remove(k);
        _countSplitToSrc[split.InstanceId] = src.InstanceId;
        return split;
    }

    private static void UndoCountSplit(ItemManager im, long splitId, long srcId)
    {
        if (im?.Cache == null || !im.Cache.TryGetValue(splitId, out var split) || split == null || split.ItemCount <= 0) return;
        if (!im.Cache.TryGetValue(srcId, out var src) || src == null || src.ItemCount <= 0) return;
        int restore = split.ItemCount;
        im.IncreaseItemCount(src, restore);
        im.RemoveItem(split.OwnerId, splitId, restore);
        StackMergeHelper.NotifyItemUpdated(src);
        WeightHooks.SyncOwnerWeightCache(im, src.OwnerId);
    }

    private static bool TryPreSplitForCookingPrefix(ItemManager __instance, long __0, long __1, ref long __result)
    {
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled || !ItemManager.IsCookingFurniture(__1)) return true;
            if (__instance.Cache == null || !__instance.Cache.TryGetValue(__0, out var src) || src == null || src.ItemCount <= 1 || src.OwnerId == __1) return true;
            __result = CreateSingleCountSplit(__instance, src)?.InstanceId ?? __0;
            return false;
        }
        catch (Exception e) { WarnOnce(ref _cookWarned, "TryPreSplitForCooking", e); return true; }
    }

    private static void WouldSplitForCookingPostfix(ItemData __0, ref bool __result)
    {
        try { if (!__result && __0 != null && __0.ItemCount > 1 && ItemStackConfig.Snapshot().Enabled) __result = true; }
        catch (Exception e) { WarnOnce(ref _cookWarned, "WouldSplitForCooking", e); }
    }

    private static bool UndoSplitPrefix(ItemManager __instance, long __0, long __1)
    {
        try
        {
            if (!_countSplitToSrc.Remove(__0, out long trackedSrcId)) return true;
            UndoCountSplit(__instance, __0, __1 > 0 ? __1 : trackedSrcId);
            return false;
        }
        catch (Exception e) { WarnOnce(ref _cookWarned, "UndoSplit", e); return true; }
    }

    private static void ExecuteSmartDropPrefix(ItemManager __instance, SmartDropRequest __0)
    {
        try
        {
            if (__0 == null || !SmartDropFeature.Enabled || !ItemStackConfig.Snapshot().Enabled) return;
            if (__instance.Cache == null || !__instance.Cache.TryGetValue(__0.ItemId, out var src) || src == null) return;
            if (src.ItemCount <= 1 || src.OwnerId == __0.ToOwnerId || !ItemManager.IsCookingFurniture(__0.ToOwnerId)) return;
            var split = CreateSingleCountSplit(__instance, src);
            if (split == null) return;
            (_smartDropFrames ??= new()).Push((__0.Pointer, src.InstanceId, split.InstanceId, src.OwnerId, __0.DenySwap));
            __0.ItemId = split.InstanceId;
            __0.DenySwap = true;
        }
        catch (Exception e) { WarnOnce(ref _cookWarned, "ExecuteSmartDrop", e); }
    }

    private static Exception ExecuteSmartDropFinalizer(ItemManager __instance, SmartDropRequest __0, SmartDropResult __result, Exception __exception)
    {
        try
        {
            if (_smartDropFrames == null || _smartDropFrames.Count == 0 || __0 == null || _smartDropFrames.Peek().ReqPtr != __0.Pointer) return __exception;
            var f = _smartDropFrames.Pop();
            __0.ItemId = f.OrigId; __0.DenySwap = f.OrigDenySwap;
            _countSplitToSrc.Remove(f.SplitId);
            if (__instance?.Cache != null && __instance.Cache.TryGetValue(f.SplitId, out var split) && split != null && split.OwnerId == f.FromOwnerId)
            {
                UndoCountSplit(__instance, f.SplitId, f.OrigId);
                __instance.SyncSingleBag(f.FromOwnerId);
                if (__result != null) __result.ActualItemId = f.OrigId;
            }
        }
        catch (Exception e) { WarnOnce(ref _cookWarned, "ExecuteSmartDropFinalizer", e); }
        return __exception;
    }

    private static void CookingQuickMoveCorePrefix(long __0, long __1, long __2)
    {
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled || __1 == __2 || !ItemManager.IsCookingFurniture(__2)) return;
            (_quickCookFrames ??= new()).Push((__0, StackMergeHelper.SuppressAutoStackForSplit));
            StackMergeHelper.SuppressAutoStackForSplit = true;
        }
        catch (Exception e) { WarnOnce(ref _cookWarned, "CookingQuickMoveCore", e); }
    }

    private static Exception CookingQuickMoveCoreFinalizer(long __0, Exception __exception)
    {
        try { if (_quickCookFrames != null && _quickCookFrames.Count > 0 && _quickCookFrames.Peek().ItemId == __0) StackMergeHelper.SuppressAutoStackForSplit = _quickCookFrames.Pop().PrevSuppress; }
        catch (Exception e) { WarnOnce(ref _cookWarned, "CookingQuickMoveCoreFinalizer", e); }
        return __exception;
    }

    private static void SettleCookingPrefix(Furniture __instance) => BeginCookSettle(__instance, false);
    private static void SettleHotPotPrefix(Furniture __instance) => BeginCookSettle(__instance, true);

    private static void BeginCookSettle(Furniture furn, bool isHotPot)
    {
        try
        {
            var im = furn != null && ItemStackConfig.Snapshot().Enabled ? StackMergeHelper.World()?._ItemManager : null;
            if (im == null) return;
            List<ItemSnap> saved = null;
            foreach (var it in StackMergeOps.SnapshotOwnerItems(im, furn.InstanceId))
            {
                if (it == null || it.ItemCount <= 1) continue;
                int extra = it.ItemCount - 1;
                (saved ??= new()).Add(ItemSnap.Of(it, extra));
                im.DecreaseItemCount(it, extra);
                StackMergeHelper.NotifyItemUpdated(it);
            }
            if (saved == null) return;
            WeightHooks.SyncOwnerWeightCache(im, furn.InstanceId);
            (_cookSettleFrames ??= new()).Push((furn.Pointer, (saved, isHotPot)));
        }
        catch (Exception e) { WarnOnce(ref _cookWarned, "BeginCookSettle", e); }
    }

    private static Exception SettleCookFinalizer(Furniture __instance, Exception __exception)
    {
        try
        {
            if (!TryPopFurn(_cookSettleFrames, __instance, out var frame) || frame.Items == null) return __exception;
            var im = StackMergeHelper.World()?._ItemManager;
            if (im == null) return __exception;
            long leadId = frame.IsHotPot ? 0L : GetLeadingRoleId();
            foreach (var sv in frame.Items)
            {
                if (im.Cache != null && im.Cache.TryGetValue(sv.InstanceId, out var alive) && alive != null && alive.ItemCount > 0)
                { im.IncreaseItemCount(alive, sv.Count); StackMergeHelper.NotifyItemUpdated(alive); SyncOwner(im, alive.OwnerId); }
                else if (!frame.IsHotPot && leadId > 0 && im.TryAddItemToBag(leadId, sv.ConfigId, sv.Count, sv.StartTime, sv.TimeLeft, sv.UseTimes, sv.TimeScale,
                    null, sv.MaxUseTimes, sv.Vd, sv.EffectEnd, sv.OrigLife, sv.Burn, sv.Polluted, false, sv.NoPackage, false, sv.Weight, sv.AnimalState, sv.Soaked)) { }
                else if (AddFromSnap(im, in sv, skipBagPos: false) != null) SyncOwner(im, sv.OwnerId);
            }
        }
        catch (Exception e) { WarnOnce(ref _cookWarned, "SettleCookFinalizer", e); }
        return __exception;
    }

    private static void CollectBartendStockPostfix(Furniture __instance, Il2CppSystem.Collections.Generic.Dictionary<int, int> __result)
    {
        try
        {
            if (__instance == null || __result == null || !ItemStackConfig.Snapshot().Enabled) return;
            var cm = StackTableManager.Cm();
            var byItem = cm?.GetBartendIngredientByItem();
            var items = StackMergeHelper.World()?._ItemManager?.GetItemDataList(__instance.InstanceId);
            if (byItem == null || items == null) return;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null || it.IsInfiniteUse || it.ItemCount <= 1 || it.UseTimes <= 0) continue;
                var cfg = cm.Get_Config_Item(it.ItemConfigId);
                if ((cfg != null && cfg.UseTimes > 1) || !byItem.TryGetValue(it.ItemConfigId, out int ingId)) continue;
                __result[ingId] = (__result.TryGetValue(ingId, out int cur) ? cur : 0) + (it.ItemCount - 1) * it.UseTimes;
            }
        }
        catch (Exception e) { WarnOnce(ref _bartendWarned, "CollectBartendStock", e); }
    }

    private static bool CostBartendIngredientsPrefix(Furniture __instance, Il2CppSystem.Collections.Generic.List<int> __0)
    {
        try
        {
            if (__instance == null || __0 == null || __0.Count == 0 || !ItemStackConfig.Snapshot().Enabled) return true;
            var im = StackMergeHelper.World()?._ItemManager;
            var cm = StackTableManager.Cm();
            var byItem = cm?.GetBartendIngredientByItem();
            var items = im?.GetItemDataList(__instance.InstanceId);
            var need = Furniture.CountBartendParts(__0);
            if (byItem == null || items == null || need == null || need.Count == 0) return true;

            bool needsCustom = false;
            HashSet<int> infIngs = null;
            var cands = new List<(int IngId, int ConfigId, int Avail, bool NoPkg, bool IsCount, int CfgUses)>();
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null || !byItem.TryGetValue(it.ItemConfigId, out int ingId) || !need.ContainsKey(ingId)) continue;
                if (it.IsInfiniteUse) { (infIngs ??= new()).Add(ingId); continue; }
                if (it.UseTimes <= 0 || it.ItemCount <= 0) continue;
                var cfg = cm.Get_Config_Item(it.ItemConfigId);
                int cfgUses = cfg != null && cfg.UseTimes > 1 ? cfg.UseTimes : 1;
                bool isCount = it.ItemCount > 1 && cfgUses <= 1;
                if (isCount || (cfgUses > 1 && it.UseTimes > cfgUses)) needsCustom = true;
                cands.Add((ingId, it.ItemConfigId, isCount ? it.ItemCount * it.UseTimes : it.UseTimes, it.NoPackage, isCount, cfgUses));
            }
            if (!needsCustom) return true;
            if (infIngs != null) foreach (int ing in infIngs) need.Remove(ing);
            cands.Sort((a, b) => a.Avail.CompareTo(b.Avail));

            long leadId = GetLeadingRoleId();
            var allReturns = new KvList();
            foreach (var c in cands)
            {
                if (!need.TryGetValue(c.IngId, out int rem) || rem <= 0) continue;
                int take = Math.Min(rem, c.Avail);
                if (!c.NoPkg && take > 0)
                {
                    int returns = c.IsCount ? take : (c.CfgUses > 1 ? CeilDiv(c.Avail, c.CfgUses) - CeilDiv(c.Avail - take, c.CfgUses) : (take >= c.Avail ? 1 : 0));
                    for (int r = 0; r < returns; r++) AppendKvList(allReturns, im.ResolveConsumeReturnItems(c.ConfigId, leadId, false));
                }
                if (take <= 0) continue;
                int consumed = im.ConsumeUseTimesByConfigId(__instance.InstanceId, c.ConfigId, take);
                need[c.IngId] = rem - (consumed > 0 ? consumed : take);
            }
            ItemManager.NotifyConsumeReturnPop(allReturns);
            return false;
        }
        catch (Exception e) { WarnOnce(ref _bartendWarned, "CostBartendIngredients", e); return true; }
    }

    private static bool ConsumeUseTimesByConfigIdPrefix(ItemManager __instance, long __0, int __1, int __2, ref int __result)
    {
        try
        {
            if (__2 <= 0 || !ItemStackConfig.Snapshot().Enabled) return true;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(__1);
            var items = cfg != null && cfg.UseTimes > 1 ? null : __instance.GetItemDataList(__0);
            if (items == null || items.Count == 0) return true;
            var matches = new List<ItemData>();
            bool hasStacked = false;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null || it.ItemConfigId != __1 || it.IsInfiniteUse || it.UseTimes <= 0 || it.ItemCount <= 0) continue;
                matches.Add(it);
                if (it.ItemCount > 1) hasStacked = true;
            }
            if (!hasStacked) return true;
            matches.Sort((a, b) => (a.ItemCount * a.UseTimes).CompareTo(b.ItemCount * b.UseTimes));
            int remaining = __2, consumed = 0;
            foreach (var it in matches)
            {
                if (remaining <= 0) break;
                int take = Math.Min(remaining, it.ItemCount > 1 ? it.ItemCount : it.UseTimes);
                if (it.ItemCount > 1 && take < it.ItemCount) { __instance.DecreaseItemCount(it, take); StackMergeHelper.NotifyItemUpdated(it); }
                else if (it.ItemCount > 1) __instance.RemoveItem(__0, it.InstanceId, take);
                else if (it.UseTimes - take <= 0) __instance.RemoveItem(it.InstanceId);
                else { __instance.SetUseTimes(it, it.UseTimes - take); StackMergeHelper.NotifyItemUpdated(it); }
                remaining -= take; consumed += take;
            }
            if (consumed > 0) WeightHooks.SyncOwnerWeightCache(__instance, __0);
            __result = consumed;
            return false;
        }
        catch (Exception e) { WarnOnce(ref _bartendWarned, "ConsumeUseTimesByConfigId", e); return true; }
    }

    private static void TryFinishBrewPrefix(Furniture __instance)
    {
        try
        {
            if (__instance == null || !ItemStackConfig.Snapshot().Enabled) return;
            var brew = AgentTools.GetAgentComponent<BrewComponent>(__instance);
            var cm = brew != null && brew.IsBrewing() ? StackTableManager.Cm() : null;
            var items = cm != null ? StackMergeHelper.World()?._ItemManager?.GetItemDataList(__instance.InstanceId) : null;
            if (items == null || items.Count == 0) return;
            Queue<(int ConfigId, int Extra)> queue = null;
            bool hasExtra = false;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var cfg = it != null ? cm.Get_Config_Item(it.ItemConfigId) : null;
                if (cfg == null || !cfg.CanBrew || it.NoPackage) continue;
                int extra = ConsumerMath.ComputeWholeSlotExtraReturns(it.ItemCount, it.UseTimes, cfg.UseTimes);
                if (extra > 0) hasExtra = true;
                (queue ??= new()).Enqueue((it.ItemConfigId, extra));
            }
            if (hasExtra) (_brewFrames ??= new()).Push((__instance.Pointer, queue));
        }
        catch (Exception e) { WarnOnce(ref _brewWarned, "TryFinishBrew", e); }
    }

    private static Exception TryFinishBrewFinalizer(Furniture __instance, Exception __exception)
    { try { _ = TryPopFurn(_brewFrames, __instance, out _); } catch (Exception e) { WarnOnce(ref _brewWarned, "TryFinishBrewFinalizer", e); } return __exception; }

    private static void ConsumeRatCageFoodPrefix()
    {
        _ratCageFoodDepth++;
        _ratCagePendingReturn = default;
    }

    private static Exception ConsumeRatCageFoodFinalizer(Exception __exception)
    {
        if (_ratCageFoodDepth > 0) _ratCageFoodDepth--;
        if (_ratCageFoodDepth == 0) _ratCagePendingReturn = default;
        return __exception;
    }

    private static void AcquireRatCageFoodHeadPostfix(ItemData __result)
    {
        if (_ratCageFoodDepth <= 0) return;
        _ratCagePendingReturn = default;
        try
        {
            if (__result == null || __result.NoPackage || !ItemStackConfig.Snapshot().Enabled) return;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(__result.ItemConfigId);
            if (cfg == null) return;
            int extra = ConsumerMath.ComputeRatCageExtraReturns(__result.ItemCount, __result.UseTimes, cfg.UseTimes);
            if (extra > 0) _ratCagePendingReturn = (__result.ItemConfigId, extra);
        }
        catch (Exception e) { WarnOnce(ref _ratWarned, "AcquireRatCageFoodHead", e); }
    }

    private static void ResolveConsumeReturnItemsPostfix(ItemManager __instance, int __0, long __1, bool __2, KvList __result)
    {
        if (_inExtraReturn || __result == null) return;
        try
        {
            int extra = 0;
            if (_brewFrames != null && _brewFrames.Count > 0)
            {
                var q = _brewFrames.Peek().Val;
                if (q != null && q.Count > 0 && q.Peek().ConfigId == __0)
                    extra = q.Dequeue().Extra;
            }
            else if (_ratCageFoodDepth > 0 && _ratCagePendingReturn.Extra > 0 && _ratCagePendingReturn.ConfigId == __0)
            {
                extra = _ratCagePendingReturn.Extra;
                _ratCagePendingReturn = default;
            }
            if (extra <= 0) return;
            _inExtraReturn = true;
            try { for (int i = 0; i < extra; i++) AppendKvList(__result, __instance.ResolveConsumeReturnItems(__0, __1, __2)); }
            finally { _inExtraReturn = false; }
        }
        catch (Exception e) { WarnOnce(ref _brewWarned, "ResolveConsumeReturnItems", e); }
    }

    private static void UseItemPrefix(ItemManager __instance, long __1)
    {
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled || __instance?.Cache == null) return;
            if (!__instance.Cache.TryGetValue(__1, out var it) || it == null || !it.IsInfiniteUse) return;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(it.ItemConfigId);
            if (cfg == null || cfg.StackLimit <= 1) return;
            (_useItemFrames ??= new()).Push((__1, cfg, cfg.StackLimit));
            cfg.StackLimit = 1;
        }
        catch (Exception e) { WarnOnce(ref _useItemWarned, "UseItemPrefix", e); }
    }

    private static Exception UseItemFinalizer(long __1, Exception __exception)
    {
        try
        {
            if (_useItemFrames != null && _useItemFrames.Count > 0 && _useItemFrames.Peek().ItemId == __1)
            {
                var f = _useItemFrames.Pop();
                if (f.Cfg != null) f.Cfg.StackLimit = f.PrevLimit;
            }
        }
        catch (Exception e) { WarnOnce(ref _useItemWarned, "UseItemFinalizer", e); }
        return __exception;
    }

    private static void TradeValueEffectivePostfix(Config_Item __0, int __1, int __2, ref float __result)
    {
        try
        {
            if (__0 != null && __0.UseTimes > 1 && __1 > 0 && (__1 > __0.UseTimes || __2 > __0.UseTimes) && ItemStackConfig.Snapshot().Enabled)
                __result = TradeValueUses.IsWholeItemValue(__0) ? (float)__1 / __0.UseTimes : __1;
        }
        catch (Exception e) { WarnOnce(ref _tradeWarned, "TradeValueUses.Effective", e); }
    }

    private static void WarnOnce(ref bool warned, string stage, Exception e)
    {
        if (warned) return;
        warned = true;
        try { ItemStackPlugin.Log?.LogWarning($"[ItemStack] 消费安全钩子 {stage} 异常（后续静默）：{e.Message}"); } catch { }
        ItemStackTrace.Write($"[警告] 消费安全钩子 {stage} 异常：{e.Message}");
    }
}
