using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace SurvivalLog.ItemStack;

internal readonly struct MergeSourceProps
{
    internal readonly long InstanceId;
    internal readonly int ItemConfigId;
    internal readonly bool IsInfiniteUse;
    internal readonly int InstanceWeight;
    internal readonly bool Polluted;
    internal readonly bool Soaked;
    internal readonly int AnimalState;
    internal readonly bool NoPackage;
    internal readonly int InstanceBurnValue;
    internal readonly bool Locked;
    internal readonly bool IsMultiUse;
    internal readonly Il2CppStructArray<float> InstanceVD;
    internal readonly Il2CppStructArray<float> InstanceEffectEnd;
    internal readonly ShelfLifeSample ShelfLife;

    internal MergeSourceProps(
        long instanceId, int itemConfigId, bool isInfiniteUse, int instanceWeight,
        bool polluted, bool soaked, int animalState, bool noPackage, int instanceBurnValue,
        bool locked, Il2CppStructArray<float> instanceVD, Il2CppStructArray<float> instanceEffectEnd,
        in ShelfLifeSample shelfLife, bool isMultiUse = false)
    {
        InstanceId = instanceId; ItemConfigId = itemConfigId; IsInfiniteUse = isInfiniteUse;
        InstanceWeight = instanceWeight; Polluted = polluted; Soaked = soaked;
        AnimalState = animalState; NoPackage = noPackage; InstanceBurnValue = instanceBurnValue;
        Locked = locked; IsMultiUse = isMultiUse; InstanceVD = instanceVD; InstanceEffectEnd = instanceEffectEnd;
        ShelfLife = shelfLife;
    }

    internal static MergeSourceProps FromItem(ItemData item)
    {
        var sample = StackMergeHelper.SampleOf(item);
        bool isMultiUse = !item.IsInfiniteUse && (item.UseTimes > 1 || item.MaxUseTimes > 1);
        return new MergeSourceProps(
            item.InstanceId, item.ItemConfigId, item.IsInfiniteUse, item.InstanceWeight,
            item.Polluted, item.Soaked, item.AnimalState, item.NoPackage,
            item.InstanceBurnValue, item.Locked, item.InstanceVD, item.InstanceEffectEnd, in sample, isMultiUse);
    }
}

internal static class StackMergeHelper
{
    [ThreadStatic] private static bool _suppressAutoStackForSplit;

    internal static bool SuppressAutoStackForSplit
    {
        get => _suppressAutoStackForSplit;
        set => _suppressAutoStackForSplit = value;
    }

    private static readonly Il2CppSystem.Type TradeUiType = Il2CppType.From(typeof(WebUI_TradeUI));

    internal static BattleLogicWorld World()
    {
        try { return BaseSingleton<BattleLogicWorld>.IsInstanceCreated ? BaseSingleton<BattleLogicWorld>.Instance : null; }
        catch { return null; }
    }

    internal static float GetNowHours()
    {
        try
        {
            var gtm = World()?._GameTimeManager;
            return gtm != null ? gtm.GetTotalSeconds() / 3600f : 0f;
        }
        catch { return 0f; }
    }

    internal static State_Web_TradeUI TryGetActiveTradeState()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return null;
            var rus = BaseSingleton<ReduxUISystem>.Instance;
            if (rus == null || !rus.IsUIActive(TradeUiType)) return null;
            var st = rus.GetStateByUI(TradeUiType)?.TryCast<State_Web_TradeUI>();
            if (st != null && st.IsClearedByClearUI) return null;
            return st;
        }
        catch { return null; }
    }

    internal static bool IsTradeUiActive()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return false;
            var rus = BaseSingleton<ReduxUISystem>.Instance;
            if (rus == null || !rus.IsUIActive(TradeUiType)) return false;
            var st = rus.GetStateByUI(TradeUiType)?.TryCast<State_Web_TradeUI>();
            return st == null || !st.IsClearedByClearUI;
        }
        catch { return false; }
    }

    internal static bool IsTradeUiReadyForSplit()
    {
        try
        {
            var st = TryGetActiveTradeState();
            return st != null
                && st.OwnerId != 0
                && string.Equals(st.Phase?.Value, "trade", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    internal static bool IsProtectedOwner(ItemManager im, long ownerId)
    {
        if (ownerId <= 0 || im == null) return true;
        if (ItemManager.IsSyntheticBagOwner(ownerId)) return true;
        return ItemManager.IsNoMergeCookingBench(ownerId);
    }

    internal static bool IsProtectedContainer(ItemManager im, long ownerId)
    {
        return IsProtectedOwner(im, ownerId) || IsTradeUiActive();
    }

    internal static bool IsProtectedSource(ItemManager im, long ownerId)
    {
        if (ownerId <= 0 || im == null) return true;
        return ItemManager.IsSyntheticBagOwner(ownerId) || IsTradeUiActive();
    }

    internal static ShelfLifeSample SampleOf(ItemData item)
    {
        return new ShelfLifeSample(item.StartTime, item.TimeLeft, item.TimeLeftFrac, item.TimeScale, item.OriginalTimeLeft);
    }

    internal static bool AreAnimalStatesCompatible(
        int itemConfigId, int srcState, int dstState, bool allowAnimalStateMerge)
    {
        if (srcState == dstState) return true;
        if (!allowAnimalStateMerge) return false;
        try
        {
            var cm = StackTableManager.Cm();
            var babySp = cm?.FindHusbandryByBabyItem(itemConfigId);
            var eggSp = babySp == null ? cm?.FindHusbandryByEgg(itemConfigId) : null;
            var kind = babySp != null ? AnimalKind.Baby : (eggSp != null ? AnimalKind.Egg : AnimalKind.Adult);
            int defaultBabyLive = ResolveDefaultBabyLiveItem(babySp);
            var a = BuildAnimalKey(kind, babySp, defaultBabyLive, srcState);
            var b = BuildAnimalKey(kind, babySp, defaultBabyLive, dstState);
            return AnimalStateMatch.AreCompatible(in a, in b);
        }
        catch
        {
            return false;
        }
    }

    internal static void ApplyMergedAnimalLife(
        ItemData dst, int oldWeight, int srcAnimalState, int addedWeight, Config_Item cfg, AnimalLifeRule rule)
    {
        if (dst == null || cfg == null || addedWeight <= 0) return;
        int dstState = dst.AnimalState;
        if (dstState == srcAnimalState || (dstState == 0 && srcAnimalState == 0)) return;
        try
        {
            var cm = StackTableManager.Cm();
            if (cm != null && cm.FindHusbandryByEgg(cfg.ID) != null) return;

            float dstDays = HusbandryRules.HasState(dstState) ? HusbandryRules.UnpackLifeDays(dstState) : 0f;
            float srcDays = HusbandryRules.HasState(srcAnimalState) ? HusbandryRules.UnpackLifeDays(srcAnimalState) : 0f;
            float merged = AnimalStateMatch.MergeLifeDays(dstDays, oldWeight, srcDays, addedWeight, rule);
            if (merged <= 0f) return;

            if (dstState > 0 && (dstState & 1) != 0)
            {
                dst.AnimalState = AnimalStateMatch.ReplaceLegacyLifeDays(dstState, merged);
                return;
            }
            if (dstState < 0 && (dstState & 0x40000000) == 0)
            {
                var rec = HusbandryLedger.Find(HusbandryRules.UnpackRecordId(dstState));
                if (rec != null) rec.MaxLife = merged;
                return;
            }
            if (dstState == 0 && srcAnimalState > 0 && (srcAnimalState & 1) != 0)
            {
                dst.AnimalState = AnimalStateMatch.ReplaceLegacyLifeDays(srcAnimalState, merged);
                return;
            }
            if (dstState == 0 && srcAnimalState < 0 && (srcAnimalState & 0x40000000) == 0)
            {
                dst.AnimalState = srcAnimalState;
                var rec = HusbandryLedger.Find(HusbandryRules.UnpackRecordId(srcAnimalState));
                if (rec != null) rec.MaxLife = merged;
            }
        }
        catch { }
    }

    private static int ResolveDefaultBabyLiveItem(Config_Husbandry sp)
    {
        if (sp == null) return 0;
        if (sp.OffspringItemId > 0) return sp.OffspringItemId;
        var ids = sp.ItemIds;
        return ids != null && ids.Count > 0 ? ids[0] : 0;
    }

    private static AnimalMergeKey BuildAnimalKey(AnimalKind kind, Config_Husbandry babySp, int defaultBabyLive, int state)
    {
        int traits = HusbandryRules.UnpackTraits(state);
        int sick = kind == AnimalKind.Egg ? 0 : HusbandryRules.UnpackSick(state);
        bool hasState = HusbandryRules.HasState(state);
        float grow = kind == AnimalKind.Baby && hasState ? HusbandryRules.UnpackGrow(state) : 0f;
        int liveId = kind == AnimalKind.Baby && hasState && babySp != null ? HusbandryRules.UnpackLiveItem(state, babySp) : 0;
        int eggBreed = kind == AnimalKind.Egg ? HusbandryRules.UnpackEggBreed(state) : 0;
        return AnimalStateMatch.BuildKey(kind, traits, sick, grow, hasState, liveId, defaultBabyLive, eggBreed);
    }

    internal static bool CanMergeProps(
        in MergeSourceProps src, ItemData dst, Config_Item cfg, in StackSettings s, float nowHours, bool isManualDrag)
    {
        if (dst == null || cfg == null) return false;
        if (src.InstanceId != 0 && src.InstanceId == dst.InstanceId) return false;
        if (src.ItemConfigId != dst.ItemConfigId || dst.ItemConfigId != cfg.ID) return false;
        bool isMultiUse = cfg.UseTimes > 1 || src.IsMultiUse || dst.UseTimes > 1 || dst.MaxUseTimes > 1;
        if (src.IsInfiniteUse != dst.IsInfiniteUse || (isMultiUse && src.IsInfiniteUse)) return false;
        if (src.InstanceWeight != 0 || dst.InstanceWeight != 0) return false;
        if (src.Locked || (!isManualDrag && dst.Locked)) return false;
        if (src.Polluted != dst.Polluted || src.Soaked != dst.Soaked
            || !AreAnimalStatesCompatible(cfg.ID, src.AnimalState, dst.AnimalState, s.AllowAnimalStateMerge)
            || (!isMultiUse && src.NoPackage != dst.NoPackage) || src.InstanceBurnValue != dst.InstanceBurnValue)
            return false;
        if (!ItemValueDisplayHelper.AreVdEqual(src.InstanceVD, dst.InstanceVD)) return false;
        if (!ItemValueDisplayHelper.AreVdEqual(src.InstanceEffectEnd, dst.InstanceEffectEnd)) return false;

        if (cfg.Life > 0)
        {
            if (!s.AllowPerishableStack) return false;
            float remDst = ShelfLifeMath.BaseRemainingHours(dst.StartTime, dst.TimeLeft, dst.TimeLeftFrac, dst.TimeScale, nowHours);
            float remSrc = ShelfLifeMath.BaseRemainingHours(
                src.ShelfLife.StartTime, src.ShelfLife.TimeLeft, src.ShelfLife.TimeLeftFrac, src.ShelfLife.TimeScale, nowHours);
            if (!ShelfLifeMath.CanMergePerishable(remDst, remSrc, s.PerishableLifeRule)) return false;
        }
        return true;
    }

    internal static bool CanMergeInstances(
        ItemData src, ItemData dst, Config_Item cfg, in StackSettings s, float nowHours, bool isManualDrag)
    {
        if (src == null || dst == null) return false;
        var props = MergeSourceProps.FromItem(src);
        return CanMergeProps(in props, dst, cfg, in s, nowHours, isManualDrag);
    }

    internal static void ApplyMergedShelfLife(
        ItemData dst, int oldWeight, in ShelfLifeSample srcSample, int addedWeight,
        Config_Item cfg, float nowHours, PerishableLifeRule rule)
    {
        if (dst == null || cfg == null || cfg.Life <= 0 || addedWeight <= 0) return;
        var dstSample = SampleOf(dst);
        var res = ShelfLifeMath.Merge(in dstSample, oldWeight, in srcSample, addedWeight, nowHours, rule);
        dst.TimeLeft = res.TimeLeft;
        dst.TimeLeftFrac = res.TimeLeftFrac;
        dst.OriginalTimeLeft = res.OriginalTimeLeft;
    }

    internal static void NotifyItemUpdated(ItemData item)
    {
        if (item == null) return;
        EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.AddOrNotifyItem, ItemDataExtensions.ToDto(item));
    }

    internal static void NotifyItemDeleted(long itemId)
    {
        if (itemId <= 0) return;
        EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.DelItem, itemId);
    }

    internal static HashSet<long> CollectTradeGivenIds()
    {
        try
        {
            var st = TryGetActiveTradeState();
            if (st == null || string.IsNullOrEmpty(st.GiveJson)) return null;
            var give = Reducer_Web_TradeUI.ParseGive(st.GiveJson);
            if (give == null || give.Count == 0) return null;
            HashSet<long> ids = null;
            for (int i = 0; i < give.Count; i++)
            {
                var entry = give[i];
                if (entry != null && entry.id > 0)
                    (ids ??= new HashSet<long>()).Add(entry.id);
            }
            return ids;
        }
        catch { return null; }
    }

    internal static bool NormalizeLegacyMultiUseStack(ItemManager im, ItemData it, Config_Item cfg)
    {
        if (im == null || it == null || cfg == null) return false;
        if (it.Locked || cfg.CutProductId > 0 || StackEligibility.IsExcludedCategory(cfg.Category)) return false;
        if (!StackEligibility.TryPlanLegacyMultiUseNormalize(
                it.ItemCount, it.UseTimes, it.MaxUseTimes, it.IsInfiniteUse,
                out int nextUses, out int nextMaxUses))
            return false;

        int dropCount = it.ItemCount - 1;
        im.DecreaseItemCount(it, dropCount);
        it.MaxUseTimes = Math.Max(cfg.UseTimes, nextMaxUses);
        im.SetUseTimes(it, nextUses);
        NotifyItemUpdated(it);
        return true;
    }

    internal static int ConsolidateOwner(
        ItemManager im, long ownerId, bool includeVanillaMultiUse = false, bool allowInTrade = false)
    {
        var s = ItemStackConfig.Snapshot();
        if (!s.Enabled) return 0;
        if (allowInTrade)
        {
            if (IsProtectedOwner(im, ownerId)) return 0;
            if (IsTradeUiActive() && !IsTradeUiReadyForSplit()) return 0;
        }
        else if (IsProtectedContainer(im, ownerId))
        {
            return 0;
        }

        var items = StackMergeOps.SnapshotOwnerItems(im, ownerId);
        if (items.Count == 0) return 0;

        var cm = StackTableManager.Cm();
        if (cm == null) return 0;

        var excludedIds = allowInTrade && IsTradeUiActive() ? CollectTradeGivenIds() : null;
        int merges = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it == null || it.Locked || it.ItemCount <= 1 || it.UseTimes <= 1) continue;
            if (excludedIds != null && excludedIds.Contains(it.InstanceId)) continue;
            var cfgNorm = cm.Get_Config_Item(it.ItemConfigId);
            if (cfgNorm != null && NormalizeLegacyMultiUseStack(im, it, cfgNorm))
                merges++;
        }

        if (items.Count >= 2)
        {
            var groups = new Dictionary<int, List<ItemData>>();
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null || it.Locked || it.ItemCount <= 0) continue;
                if (excludedIds != null && excludedIds.Contains(it.InstanceId)) continue;
                if (!groups.TryGetValue(it.ItemConfigId, out var g)) groups[it.ItemConfigId] = g = new List<ItemData>();
                g.Add(it);
            }

            float nowHours = GetNowHours();
            foreach (var kv in groups)
            {
                var group = kv.Value;
                if (group.Count < 2) continue;
                var cfg = cm.Get_Config_Item(kv.Key);
                if (cfg == null) continue;

                var spec = StackTableManager.ToSpec(cfg);
                List<ItemData> countGroup = null;
                List<ItemData> usesGroup = null;
                bool anyUsesMod = false;
                int maxUnitUses = Math.Max(1, cfg.UseTimes);

                for (int i = 0; i < group.Count; i++)
                {
                    var it = group[i];
                    var mode = StackEligibility.ClassifyInstance(in spec, it.UseTimes, it.MaxUseTimes, it.IsInfiniteUse, in s);
                    bool vanillaMulti = mode == StackMode.Excluded && includeVanillaMultiUse
                        && cfg.UseTimes > 1 && cfg.CutProductId <= 0 && !StackEligibility.IsExcludedCategory(cfg.Category)
                        && (cfg.Life <= 0 || s.AllowPerishableStack);
                    if (mode == StackMode.CountStack)
                    {
                        (countGroup ??= new List<ItemData>()).Add(it);
                    }
                    else if (mode == StackMode.UseTimesMerge || vanillaMulti)
                    {
                        (usesGroup ??= new List<ItemData>()).Add(it);
                        if (mode == StackMode.UseTimesMerge) anyUsesMod = true;
                        int u = StackEligibility.EffectiveUnitUses(cfg.UseTimes, it.UseTimes, it.MaxUseTimes);
                        if (u > maxUnitUses) maxUnitUses = u;
                    }
                }

                if (countGroup != null && countGroup.Count >= 2)
                {
                    if (cfg.Life > 0 && s.PerishableLifeRule == PerishableLifeRule.Within1Day)
                        countGroup.Sort((a, b) => ShelfLifeMath.BaseRemainingHours(a.StartTime, a.TimeLeft, a.TimeLeftFrac, a.TimeScale, nowHours)
                            .CompareTo(ShelfLifeMath.BaseRemainingHours(b.StartTime, b.TimeLeft, b.TimeLeftFrac, b.TimeScale, nowHours)));
                    int countCap = StackEligibility.ComputeCountStackLimit(in spec, in s);
                    merges += ConsolidateGroup(im, countGroup, cfg, isCount: true, countCap, in s, nowHours);
                }

                if (usesGroup != null && usesGroup.Count >= 2)
                {
                    if (cfg.Life > 0 && s.PerishableLifeRule == PerishableLifeRule.Within1Day)
                        usesGroup.Sort((a, b) => ShelfLifeMath.BaseRemainingHours(a.StartTime, a.TimeLeft, a.TimeLeftFrac, a.TimeScale, nowHours)
                            .CompareTo(ShelfLifeMath.BaseRemainingHours(b.StartTime, b.TimeLeft, b.TimeLeftFrac, b.TimeScale, nowHours)));
                    int usesCap = anyUsesMod
                        ? StackEligibility.ComputeInstanceUseTimesMergeCap(in spec, maxUnitUses, in s)
                        : cfg.UseTimes;
                    merges += ConsolidateGroup(im, usesGroup, cfg, isCount: false, usesCap, in s, nowHours);
                }
            }
        }

        if (merges > 0)
        {
            WeightHooks.SyncOwnerWeightCache(im, ownerId);
            im.SyncSingleBag(ownerId);
        }
        return merges;
    }

    private static int ConsolidateGroup(
        ItemManager im, List<ItemData> group, Config_Item cfg, bool isCount, int cap, in StackSettings s, float nowHours)
    {
        int merges = 0;
        var targets = new List<ItemData>(group.Count);
        for (int i = 0; i < group.Count; i++)
        {
            var src = group[i];
            long srcId = src.InstanceId;
            if (!StackMergeOps.IsItemAlive(im, srcId)) continue;
            if (isCount ? src.ItemCount <= 0 : src.UseTimes <= 0) continue;

            bool gone = false;
            for (int j = 0; j < targets.Count; j++)
            {
                var dst = targets[j];
                int dstCur = isCount ? dst.ItemCount : dst.UseTimes;
                if (dstCur >= cap) continue;
                if (!CanMergeInstances(src, dst, cfg, in s, nowHours, isManualDrag: false)) continue;

                int srcCur = isCount ? src.ItemCount : src.UseTimes;
                int xfer = Math.Min(srcCur, cap - dstCur);
                if (xfer <= 0) continue;

                gone = isCount
                    ? StackMergeOps.TransferCountStack(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule, s.AnimalLifeRule)
                    : StackMergeOps.TransferUseTimes(im, src, dst, cfg, xfer, nowHours, s.PerishableLifeRule, s.AnimalLifeRule);
                merges++;
                if (gone) break;
            }
            if (!gone && StackMergeOps.IsItemAlive(im, srcId)) targets.Add(src);
        }
        return merges;
    }
}
