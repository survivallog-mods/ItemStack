using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;
using CompInputList = Il2CppSystem.Collections.Generic.List<GameCore.HotUpdate.CompressItemInput>;
using KvList = Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.KeyValuePair<int, int>>;

namespace SurvivalLog.ItemStack;

internal static class CompressorAndTrapHooks
{
    private sealed class CompressFrame
    {
        internal bool ForStart;
        internal Dictionary<IntPtr, int> Extras;
    }

    [ThreadStatic] private static Stack<CompressFrame> _compressFrames;
    private static bool _compWarned, _trapWarned, _petWarned;

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null) { StackMergeOps.Fail("压制机与陷阱/宠物消费钩子", "Harmony 实例为空"); return; }

            static MethodInfo M(Type t, string n, params Type[] p) => AccessTools.Method(t, n, p);
            Type furn = typeof(Furniture), trap = typeof(TrapManager);
            var id = harmony.Id;

            if (!Patch(harmony, id, M(furn, "BuildCompressInputs"), pre: nameof(BuildCompressInputsPrefix), post: nameof(BuildCompressInputsPostfix), fin: nameof(PopCompressFrameFinalizer))
                || !Patch(harmony, id, M(furn, "BuildCompressInput", typeof(ItemData), typeof(int)), post: nameof(BuildCompressInputPostfix))
                || !Patch(harmony, id, M(furn, "OnCompressorStart"), pre: nameof(OnCompressorStartPrefix), fin: nameof(PopCompressFrameFinalizer))
                || !Patch(harmony, id, M(typeof(CompressFormula), "Calc", typeof(CompInputList), typeof(int), typeof(int), typeof(float)), pre: nameof(CompressFormulaCalcPrefix))
                || !Patch(harmony, id, M(trap, "ConsumeOneBaitPortion", typeof(ItemData), typeof(KvList)), pre: nameof(ConsumeOneBaitPortionPrefix), post: nameof(ConsumeOneBaitPortionPostfix))
                || !Patch(harmony, id, M(furn, "ConsumePetFoodPortion", typeof(ItemManager), typeof(ItemData)), pre: nameof(ConsumePetFoodPortionPrefix), post: nameof(ConsumePetFoodPortionPostfix)))
                return;

            const string msg = "压制机与陷阱/宠物消费钩子已挂上：压制机整堆展开计算、陷阱堆叠诱饵防变无限、陷阱与宠物食盆多次品合堆空瓶返还";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e) { StackMergeOps.Fail("压制机与陷阱/宠物消费钩子", e.Message); }
    }

    private static bool Patch(Harmony h, string id, MethodBase m, string pre = null, string post = null, string fin = null)
    {
        if (m == null) { StackMergeOps.Fail("压制机与陷阱/宠物消费钩子", $"找不到目标方法（{pre ?? post ?? fin}）"); return false; }
        HarmonyMethod Hm(string n) => n != null ? new HarmonyMethod(typeof(CompressorAndTrapHooks), n) : null;
        h.Patch(m, Hm(pre), Hm(post), finalizer: Hm(fin));
        var info = Harmony.GetPatchInfo(m);
        if ((pre != null && info?.Prefixes.Any(p => p.owner == id) != true)
            || (post != null && info?.Postfixes.Any(p => p.owner == id) != true)
            || (fin != null && info?.Finalizers.Any(p => p.owner == id) != true))
        {
            StackMergeOps.Fail("压制机与陷阱/宠物消费钩子", $"补丁校验失败：{m.DeclaringType?.Name}.{m.Name}");
            return false;
        }
        return true;
    }

    private static void BuildCompressInputsPrefix(out bool __state)
    {
        __state = false;
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled) return;
            (_compressFrames ??= new()).Push(new CompressFrame { ForStart = false });
            __state = true;
        }
        catch (Exception e) { WarnOnce(ref _compWarned, "BuildCompressInputsPrefix", e); }
    }

    private static void BuildCompressInputsPostfix(CompInputList __result, bool __state)
    {
        if (!__state) return;
        try
        {
            if (_compressFrames != null && _compressFrames.Count > 0 && !_compressFrames.Peek().ForStart)
                ExpandCompressInputs(__result, _compressFrames.Peek().Extras);
        }
        catch (Exception e) { WarnOnce(ref _compWarned, "BuildCompressInputsPostfix", e); }
    }

    private static void OnCompressorStartPrefix(out bool __state)
    {
        __state = false;
        try
        {
            if (!ItemStackConfig.Snapshot().Enabled) return;
            (_compressFrames ??= new()).Push(new CompressFrame { ForStart = true });
            __state = true;
        }
        catch (Exception e) { WarnOnce(ref _compWarned, "OnCompressorStartPrefix", e); }
    }

    private static Exception PopCompressFrameFinalizer(bool __state, Exception __exception)
    {
        try
        {
            if (__state && _compressFrames != null && _compressFrames.Count > 0)
                _compressFrames.Pop();
        }
        catch (Exception e) { WarnOnce(ref _compWarned, "PopCompressFrameFinalizer", e); }
        return __exception;
    }

    private static void BuildCompressInputPostfix(ItemData __0, CompressItemInput __result)
    {
        try
        {
            if (_compressFrames == null || _compressFrames.Count == 0 || __0 == null || __result == null) return;
            int extra = ConsumerMath.ComputeExtraCopies(__0.ItemCount);
            if (extra <= 0) return;
            var frame = _compressFrames.Peek();
            (frame.Extras ??= new Dictionary<IntPtr, int>())[__result.Pointer] = extra;
        }
        catch (Exception e) { WarnOnce(ref _compWarned, "BuildCompressInputPostfix", e); }
    }

    private static void CompressFormulaCalcPrefix(CompInputList __0)
    {
        try
        {
            if (_compressFrames == null || _compressFrames.Count == 0) return;
            var frame = _compressFrames.Peek();
            if (!frame.ForStart || frame.Extras == null) return;
            var extras = frame.Extras;
            frame.Extras = null;
            ExpandCompressInputs(__0, extras);
        }
        catch (Exception e) { WarnOnce(ref _compWarned, "CompressFormulaCalcPrefix", e); }
    }

    private static void ExpandCompressInputs(CompInputList list, Dictionary<IntPtr, int> extras)
    {
        if (list == null || extras == null || extras.Count == 0) return;
        int origCount = list.Count;
        for (int i = 0; i < origCount; i++)
        {
            var inp = list[i];
            if (inp == null || !extras.TryGetValue(inp.Pointer, out int extra) || extra <= 0) continue;
            for (int k = 0; k < extra; k++)
                list.Add(inp);
        }
    }

    private static bool ConsumeOneBaitPortionPrefix(ItemData __0, KvList __1, ref bool __result, out (int ConfigId, int Extra) __state)
    {
        __state = default;
        try
        {
            if (__0 == null || __0.ItemCount <= 0 || __0.IsInfiniteUse || !ItemStackConfig.Snapshot().Enabled) return true;
            var im = StackMergeHelper.World()?._ItemManager;
            if (im == null) return true;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(__0.ItemConfigId);
            int cfgUses = cfg != null ? cfg.UseTimes : 1;

            if (ConsumerMath.ShouldUseCountConsumeForTrapBait(__0.ItemCount, __0.UseTimes, cfgUses, __0.IsInfiniteUse))
            {
                int cfgId = __0.ItemConfigId;
                long ownerId = __0.OwnerId;
                long instId = __0.InstanceId;
                bool noPkg = __0.NoPackage;

                if (__0.UseTimes == 0)
                    im.SetUseTimes(__0, 1);

                if (!noPkg && __1 != null)
                    ConsumerSafetyHooks.AppendKvList(__1, im.ResolveConsumeReturnItems(cfgId, ConsumerSafetyHooks.GetLeadingRoleId(), false));

                im.CostItem(ownerId, instId, 1, false);
                __result = true;
                return false;
            }

            if (__1 != null)
            {
                int extra = ConsumerMath.ComputeExtraReturnAfterSinglePortion(__0.UseTimes, cfgUses, __0.NoPackage, __0.IsInfiniteUse);
                if (extra > 0)
                    __state = (__0.ItemConfigId, extra);
            }
            return true;
        }
        catch (Exception e) { WarnOnce(ref _trapWarned, "ConsumeOneBaitPortionPrefix", e); return true; }
    }

    private static void ConsumeOneBaitPortionPostfix(KvList __1, bool __result, (int ConfigId, int Extra) __state)
    {
        if (!__result || __state.Extra <= 0 || __1 == null) return;
        try
        {
            var im = StackMergeHelper.World()?._ItemManager;
            if (im == null) return;
            long leadId = ConsumerSafetyHooks.GetLeadingRoleId();
            for (int i = 0; i < __state.Extra; i++)
                ConsumerSafetyHooks.AppendKvList(__1, im.ResolveConsumeReturnItems(__state.ConfigId, leadId, false));
        }
        catch (Exception e) { WarnOnce(ref _trapWarned, "ConsumeOneBaitPortionPostfix", e); }
    }

    private static void ConsumePetFoodPortionPrefix(ItemManager __0, ItemData __1, out (int ConfigId, int Extra, int BeforeUses) __state)
    {
        __state = default;
        try
        {
            if (__0 == null || __1 == null || __1.NoPackage || __1.IsInfiniteUse || !ItemStackConfig.Snapshot().Enabled) return;
            var cfg = StackTableManager.Cm()?.Get_Config_Item(__1.ItemConfigId);
            if (cfg == null || cfg.StackLimit > 1 || cfg.UseTimes <= 1) return;
            int extra = ConsumerMath.ComputeExtraReturnAfterSinglePortion(__1.UseTimes, cfg.UseTimes, __1.NoPackage, __1.IsInfiniteUse);
            if (extra > 0)
                __state = (__1.ItemConfigId, extra, __1.UseTimes);
        }
        catch (Exception e) { WarnOnce(ref _petWarned, "ConsumePetFoodPortionPrefix", e); }
    }

    private static void ConsumePetFoodPortionPostfix(ItemManager __0, ItemData __1, (int ConfigId, int Extra, int BeforeUses) __state)
    {
        if (__state.Extra <= 0 || __0 == null) return;
        try
        {
            if (__1 != null && __1.UseTimes >= __state.BeforeUses) return;
            long leadId = ConsumerSafetyHooks.GetLeadingRoleId();
            var returns = new KvList();
            for (int i = 0; i < __state.Extra; i++)
                ConsumerSafetyHooks.AppendKvList(returns, __0.ResolveConsumeReturnItems(__state.ConfigId, leadId, false));
            if (returns.Count > 0)
                ItemManager.NotifyConsumeReturnPop(returns);
        }
        catch (Exception e) { WarnOnce(ref _petWarned, "ConsumePetFoodPortionPostfix", e); }
    }

    private static void WarnOnce(ref bool warned, string stage, Exception e)
    {
        if (warned) return;
        warned = true;
        try { ItemStackPlugin.Log?.LogWarning($"[ItemStack] 压制机与陷阱/宠物消费钩子 {stage} 异常（后续静默）：{e.Message}"); } catch { }
        ItemStackTrace.Write($"[警告] 压制机与陷阱/宠物消费钩子 {stage} 异常：{e.Message}");
    }
}
