using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GameCore.HotUpdate;
using GameCore.HotUpdate.StrangerTrade;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.Startup;

namespace SurvivalLog.ItemStack;

internal static class TradeValueNativeHook
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate float EffectiveDelegate(
        IntPtr cfgPtr, int useTimes, int maxUseTimes, ulong unsetFallbackBits, IntPtr methodInfo);

    private static IDetour _detour;
    private static EffectiveDelegate _hook;
    private static EffectiveDelegate _orig;
    private static bool _warned;

    internal static bool Install()
    {
        try
        {
            if (_detour != null) return true;

            var provider = Il2CppInteropRuntime.Instance?.DetourProvider;
            if (provider == null)
            {
                StackMergeOps.Fail("消费安全钩子", "Il2CppInterop DetourProvider 未就绪");
                return false;
            }

            RuntimeHelpers.RunClassConstructor(typeof(TradeValueUses).TypeHandle);
            var ptrField = typeof(TradeValueUses)
                .GetFields(BindingFlags.Static | BindingFlags.NonPublic)
                .FirstOrDefault(f => f.Name.StartsWith("NativeMethodInfoPtr_Effective_", StringComparison.Ordinal));
            if (ptrField == null)
            {
                StackMergeOps.Fail("消费安全钩子", "找不到 TradeValueUses.Effective 原生方法指针字段");
                return false;
            }

            IntPtr methodInfoPtr = (IntPtr)(ptrField.GetValue(null) ?? IntPtr.Zero);
            if (methodInfoPtr == IntPtr.Zero)
            {
                StackMergeOps.Fail("消费安全钩子", "TradeValueUses.Effective 原生 MethodInfo 指针为空");
                return false;
            }

            IntPtr methodPtr = Marshal.ReadIntPtr(methodInfoPtr);
            if (methodPtr == IntPtr.Zero)
            {
                StackMergeOps.Fail("消费安全钩子", "TradeValueUses.Effective 原生函数入口为空");
                return false;
            }

            _hook = EffectiveDetour;
            var detour = provider.Create(methodPtr, _hook);
            _orig = detour.GenerateTrampoline<EffectiveDelegate>();
            if (_orig == null)
            {
                detour.Dispose();
                StackMergeOps.Fail("消费安全钩子", "TradeValueUses.Effective 原生 Trampoline 生成失败");
                return false;
            }

            detour.Apply();
            _detour = detour;
            return true;
        }
        catch (Exception e)
        {
            StackMergeOps.Fail("消费安全钩子", "TradeValueUses.Effective 原生挂钩异常：" + e.Message);
            return false;
        }
    }

    private static float EffectiveDetour(
        IntPtr cfgPtr, int useTimes, int maxUseTimes, ulong unsetFallbackBits, IntPtr methodInfo)
    {
        int normalizedMax = maxUseTimes;
        try
        {
            if (cfgPtr != IntPtr.Zero && useTimes > 0 && maxUseTimes > 1 && ItemStackConfig.Snapshot().Enabled)
            {
                var cfg = new Config_Item(cfgPtr);
                normalizedMax = ConsumerMath.NormalizeTradeMaxUseTimes(cfg.UseTimes, useTimes, maxUseTimes);
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }

        return _orig(cfgPtr, useTimes, normalizedMax, unsetFallbackBits, methodInfo);
    }

    private static void WarnOnce(Exception e)
    {
        if (_warned) return;
        _warned = true;
        try { ItemStackPlugin.Log?.LogWarning("[ItemStack] 交易定价原生钩子异常（后续静默）：" + e.Message); } catch { }
        ItemStackTrace.Write("[警告] 交易定价原生钩子异常：" + e.Message);
    }
}
