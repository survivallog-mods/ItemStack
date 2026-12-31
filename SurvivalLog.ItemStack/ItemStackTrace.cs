using System;
using System.IO;
using System.Text;
using BepInEx;

namespace SurvivalLog.ItemStack;

internal static class ItemStackTrace
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly object WriteLock = new();

    internal static void Write(string line)
    {
        try
        {
            var path = Path.Combine(Paths.BepInExRootPath, "ItemStack_trace.txt");
            var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}";
            lock (WriteLock)
            {
                File.AppendAllText(path, text, Utf8NoBom);
            }
        }
        catch
        {
            // 自证日志异常静默，绝不影响游戏主流程
        }
    }
}
