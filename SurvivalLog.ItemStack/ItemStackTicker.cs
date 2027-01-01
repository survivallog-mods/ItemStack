using System;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SurvivalLog.ItemStack;

internal sealed class ItemStackTicker : MonoBehaviour
{
    internal static event Action OnConfigApplied;
    internal static event Action OnMainThreadTick;

    private static ItemStackTicker _instance;
    private static bool _configWarned;
    private static bool _tickWarned;

    public ItemStackTicker(IntPtr ptr) : base(ptr) { }
    public ItemStackTicker() { }

    internal static void Install()
    {
        try
        {
            if (_instance != null) return;
            if (!ClassInjector.IsTypeRegisteredInIl2Cpp<ItemStackTicker>())
                ClassInjector.RegisterTypeInIl2Cpp<ItemStackTicker>();

            var go = new GameObject("SurvivalLog.ItemStack.Ticker");
            go.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(go);
            _instance = go.AddComponent<ItemStackTicker>();

            ItemStackPlugin.Log?.LogInfo("[ItemStack] ticker ready");
            ItemStackTrace.Write("ticker ready");
        }
        catch (Exception e)
        {
            try { ItemStackPlugin.Log?.LogError("[ItemStack] ticker 安装失败：" + e.Message); } catch { }
            ItemStackTrace.Write("[错误] ticker 安装失败：" + e.Message);
        }
    }

    private void Update()
    {
        if (ItemStackPlugin.ConfigDirty)
        {
            ItemStackPlugin.ConfigDirty = false;
            ApplyConfigDirty();
        }

        var tick = OnMainThreadTick;
        if (tick != null)
        {
            try
            {
                tick();
            }
            catch (Exception e)
            {
                WarnOnce(ref _tickWarned, "OnMainThreadTick", e);
            }
        }
    }

    private static void ApplyConfigDirty()
    {
        try
        {
            var s = ItemStackConfig.Snapshot();
            var (scanned, changed, ms) = StackTableManager.ApplyAll();
            var line =
                $"[热更] Enabled={s.Enabled} MaxStack={s.MaxStackCount} RemoveWeightCap={s.RemoveWeightCap} " +
                $"WeightRatio={s.WeightRatio:0.##} MultiUse={s.AllowMultiUseMerge} " +
                $"Perishable={s.AllowPerishableStack}/{s.PerishableLifeRule} " +
                $"Animal={s.AllowAnimalStateMerge}/{s.AnimalLifeRule} " +
                $"扫描={scanned} 改写={changed} 耗时={ms:F1}ms";
            ItemStackTrace.Write(line);
        }
        catch (Exception e)
        {
            WarnOnce(ref _configWarned, "ApplyAll", e);
        }

        var handlers = OnConfigApplied;
        if (handlers == null) return;
        foreach (var d in handlers.GetInvocationList())
        {
            try
            {
                ((Action)d)();
            }
            catch (Exception e)
            {
                WarnOnce(ref _configWarned, "OnConfigApplied", e);
            }
        }
    }

    private static void WarnOnce(ref bool warned, string stage, Exception e)
    {
        if (warned) return;
        warned = true;
        try { ItemStackPlugin.Log?.LogWarning($"[ItemStack] Ticker {stage} 异常（后续静默）：{e.Message}"); } catch { }
        ItemStackTrace.Write($"[警告] Ticker {stage} 异常：{e.Message}");
    }
}
