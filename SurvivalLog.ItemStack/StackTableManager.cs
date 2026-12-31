using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;

namespace SurvivalLog.ItemStack;

internal static class StackTableManager
{
    internal const int FullPassMinIntervalMs = 5000;

    private static readonly Dictionary<int, int> _origStackLimits = new();
    private static bool _warned;

    internal static long LastFullPassMs = long.MinValue / 2;

    internal static ConfigManager Cm()
    {
        try
        {
            if (!BaseSingleton<ConfigManager>.IsInstanceCreated)
                return null;
            return BaseSingleton<ConfigManager>.Instance;
        }
        catch
        {
            return null;
        }
    }

    internal static bool TryGetOrigStackLimit(int itemId, out int orig)
    {
        return _origStackLimits.TryGetValue(itemId, out orig);
    }

    internal static ItemSpec ToSpec(Config_Item row)
    {
        if (row == null) return default;
        int id = row.ID;
        if (!_origStackLimits.TryGetValue(id, out int origLimit))
        {
            origLimit = row.StackLimit;
            if (id > 0 && origLimit > 0)
                _origStackLimits.TryAdd(id, origLimit);
        }
        return new ItemSpec(
            id,
            origLimit,
            row.Category,
            row.weight,
            row.Life,
            row.UseTimes,
            row.CutProductId);
    }

    internal static (int scanned, int changed, double ms) ApplyAll()
    {
        var s = ItemStackConfig.Snapshot();
        if (!s.Enabled)
        {
            var restoreClock = Stopwatch.StartNew();
            int restored = RestoreAll();
            restoreClock.Stop();
            return (0, restored, restoreClock.Elapsed.TotalMilliseconds);
        }

        var cm = Cm();
        if (cm == null) return (0, 0, 0);
        var dict = cm._Config_Item_Dict;
        if (dict == null) return (0, 0, 0);

        var clock = Stopwatch.StartNew();
        int scanned = 0;
        int changed = 0;
        try
        {
            foreach (var pair in dict)
            {
                var row = pair.Value;
                if (row == null) continue;
                scanned++;
                if (ApplyRow(row, in s)) changed++;
            }
        }
        finally
        {
            LastFullPassMs = Environment.TickCount64;
        }
        clock.Stop();
        return (scanned, changed, clock.Elapsed.TotalMilliseconds);
    }

    internal static int RestoreAll()
    {
        if (_origStackLimits.Count == 0) return 0;
        var cm = Cm();
        if (cm == null) return 0;
        var dict = cm._Config_Item_Dict;
        if (dict == null) return 0;

        int restored = 0;
        foreach (var kv in _origStackLimits)
        {
            if (kv.Value <= 0) continue;
            if (!dict.TryGetValue(kv.Key, out var row) || row == null) continue;
            if (row.StackLimit != kv.Value)
            {
                row.StackLimit = kv.Value;
                restored++;
            }
        }
        return restored;
    }

    internal static void Install(Harmony harmony)
    {
        try
        {
            if (harmony == null)
            {
                Fail("Harmony 实例为空");
                return;
            }

            var startBattle = AccessTools.Method(typeof(ItemManager), "StartBattle", new[] { typeof(GameSaveData) });
            var addItem = AccessTools.GetDeclaredMethods(typeof(ItemManager))
                .Where(m => m.Name == "AddItem")
                .OrderByDescending(m => m.GetParameters().Length)
                .FirstOrDefault();

            if (startBattle == null || addItem == null)
            {
                Fail("找不到 ItemManager.StartBattle(GameSaveData) 或 ItemManager.AddItem");
                return;
            }

            var hasItemId = addItem.GetParameters().Any(p => p.Name == "itemConfigId");
            if (!hasItemId)
            {
                Fail($"ItemManager.AddItem({addItem.GetParameters().Length}参) 缺少 itemConfigId 参数");
                return;
            }

            harmony.Patch(startBattle, prefix: new HarmonyMethod(typeof(StackTableManager), nameof(StartBattlePrefix)));
            harmony.Patch(addItem, prefix: new HarmonyMethod(typeof(StackTableManager), nameof(AddItemPrefix)));

            if (!HasPrefix(startBattle, harmony.Id) || !HasPrefix(addItem, harmony.Id))
            {
                Fail("补丁校验失败：StartBattle 或 AddItem Prefix 未挂上");
                return;
            }

            var msg = $"钩子已挂上：ItemManager.StartBattle(1参) prefix、ItemManager.AddItem({addItem.GetParameters().Length}参) prefix";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + msg);
            ItemStackTrace.Write(msg);
        }
        catch (Exception e)
        {
            Fail(e.Message);
        }
    }

    private static bool ApplyRow(Config_Item row, in StackSettings s)
    {
        int want = ComputeDesiredLimit(row, in s);
        if (want <= 0 || row.StackLimit == want) return false;
        row.StackLimit = want;
        return true;
    }

    private static int ComputeDesiredLimit(Config_Item row, in StackSettings s)
    {
        var spec = ToSpec(row);
        return StackEligibility.Classify(in spec, in s) == StackMode.CountStack
            ? StackEligibility.ComputeCountStackLimit(in spec, in s)
            : spec.OrigStackLimit;
    }

    private static Config_Item FindRow(ConfigManager cm, int itemId)
    {
        try { return cm.Get_Config_Item(itemId); }
        catch { return null; }
    }

    private static bool HasPrefix(MethodBase method, string ownerId)
    {
        var info = Harmony.GetPatchInfo(method);
        return info != null && info.Prefixes.Any(p => p.owner == ownerId);
    }

    private static void Fail(string why)
    {
        var msg = "配置表钩子未生效——本会话按官方堆叠：" + why;
        try { ItemStackPlugin.Log?.LogError("[ItemStack] " + msg); } catch { }
        ItemStackTrace.Write("[错误] " + msg);
    }

    private static void StartBattlePrefix()
    {
        try
        {
            var s = ItemStackConfig.Snapshot();
            var (scanned, changed, ms) = ApplyAll();
            var line = s.Enabled
                ? $"进档全表：扫描 {scanned} 行，改写 {changed} 行，耗时 {ms:F1} ms" +
                  $"（Enabled=True MaxStack={s.MaxStackCount} RemoveWeightCap={s.RemoveWeightCap} " +
                  $"MultiUse={s.AllowMultiUseMerge} Perishable={s.AllowPerishableStack}）"
                : $"进档还原：开关关闭，还原 {changed} 行，耗时 {ms:F1} ms（Enabled=False）";
            ItemStackPlugin.Log?.LogInfo("[ItemStack] " + line);
            ItemStackTrace.Write(line);
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void AddItemPrefix(int itemConfigId)
    {
        try
        {
            var s = ItemStackConfig.Snapshot();
            if (!s.Enabled) return;
            var cm = Cm();
            if (cm == null) return;
            var row = FindRow(cm, itemConfigId);
            if (row == null) return;

            int want = ComputeDesiredLimit(row, in s);
            if (want <= 0 || row.StackLimit == want) return;

            int before = row.StackLimit;
            row.StackLimit = want;
            ItemStackTrace.Write($"[兜底] 物品 {itemConfigId} StackLimit {before} -> {want}");

            if (Environment.TickCount64 - LastFullPassMs > FullPassMinIntervalMs)
            {
                var (scanned, changed, ms) = ApplyAll();
                ItemStackTrace.Write(
                    $"[自愈] 创建物品 {itemConfigId} 时触发全表刷新：扫描 {scanned} 行，改写 {changed} 行，耗时 {ms:F1} ms");
            }
        }
        catch (Exception e)
        {
            WarnOnce(e);
        }
    }

    private static void WarnOnce(Exception e)
    {
        if (_warned) return;
        _warned = true;
        try { ItemStackPlugin.Log?.LogWarning("[ItemStack] 配置表钩子异常（后续静默）：" + e.Message); } catch { }
        ItemStackTrace.Write("[警告] 配置表钩子异常：" + e.Message);
    }
}
