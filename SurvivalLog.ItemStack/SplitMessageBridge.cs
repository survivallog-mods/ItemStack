using System;
using System.Collections.Generic;
using HarmonyLib;

namespace SurvivalLog.ItemStack;

internal static class SplitMessageBridge
{
    private const string PrefixTag = "__ITEMSTACK__:";
    private static bool _attempted;
    private static readonly HashSet<string> Warned = new();

    internal static bool Installed { get; private set; }

    internal static void Install()
    {
        if (_attempted) return;
        _attempted = true;
        try
        {
            var target = AccessTools.Method(
                typeof(Vuplex.WebView.Internal.BaseWebView),
                "HandleMessageEmitted",
                new[] { typeof(string) });
            if (target == null)
            {
                ItemStackPlugin.Log?.LogWarning("[ItemStack] HandleMessageEmitted 缺失，拆分桥降级回轮询通道");
                ItemStackTrace.Write("HandleMessageEmitted missing, fallback to poll");
                return;
            }

            var h = new Harmony(ItemStackPlugin.Guid + ".bridge");
            h.Patch(target, prefix: new HarmonyMethod(typeof(SplitMessageBridge), nameof(HandleMessagePrefix)));
            Installed = true;
            ItemStackPlugin.Log?.LogInfo("[ItemStack] 主动通知桥已挂（HandleMessageEmitted）：拆分命令与状态改走 vuplex.postMessage，轮询清零");
            ItemStackTrace.Write("message bridge installed");
        }
        catch (Exception e)
        {
            ItemStackPlugin.Log?.LogWarning("[ItemStack] 主动通知桥安装异常（降级回轮询通道）: " + e.Message);
            ItemStackTrace.Write("message bridge install failed: " + e.Message);
        }
    }

    private static bool HandleMessagePrefix(string __0)
    {
        if (string.IsNullOrEmpty(__0)) return true;
        bool own = __0.StartsWith(PrefixTag, StringComparison.Ordinal);
        try
        {
            if (!own)
            {
                if (__0.Length >= 2 && __0[0] == '1' && __0[1] == '\x1E')
                    SplitUiBridge.EnqueueBridgeMessage("reload");
                return true;
            }

            SplitUiBridge.EnqueueBridgeMessage(__0.Substring(PrefixTag.Length));
            return false;
        }
        catch (Exception e)
        {
            if (Warned.Add("prefix"))
                ItemStackPlugin.Log?.LogWarning("[ItemStack] 主动通知桥处理异常: " + e.Message);
            return !own;
        }
    }
}
