using System;
using System.Threading;
using BepInEx.Configuration;
using LifeRule = SurvivalLog.ItemStack.PerishableLifeRule;

namespace SurvivalLog.ItemStack;

internal static class ItemStackConfig
{
    internal static ConfigEntry<bool> Enabled { get; private set; }
    internal static ConfigEntry<int> MaxStackCount { get; private set; }
    internal static ConfigEntry<bool> RemoveWeightCap { get; private set; }
    internal static ConfigEntry<float> WeightRatio { get; private set; }
    internal static ConfigEntry<bool> AllowMultiUseMerge { get; private set; }
    internal static ConfigEntry<bool> AllowPerishableStack { get; private set; }
    internal static ConfigEntry<string> PerishableLifeRule { get; private set; }
    internal static ConfigEntry<bool> AllowAnimalStateMerge { get; private set; }
    internal static ConfigEntry<string> AnimalLifeRule { get; private set; }
    internal static ConfigEntry<string> SplitOneKey { get; private set; }
    internal static ConfigEntry<string> SplitPopupKey { get; private set; }

    private const string LifeRuleWeightedAverage = "加权平均";
    private const string LifeRuleShortest = "取最短";
    private const string LifeRuleLongest = "取最长";
    private const string LifeRuleWithin1Day = "相差1天内合并";

    private static string _warnedConflictKey;
    private static string _warnedInvalidKey;

    internal static void Bind(ConfigFile config)
    {
        Enabled = config.Bind(
            "General",
            "Enabled",
            true,
            "物品堆叠总开关（关闭后立即还原配置表堆叠上限、恢复原版负重并停用合并与拆分）。");

        MaxStackCount = config.Bind(
            "Stack",
            "MaxStackCount",
            99,
            new ConfigDescription(
                "单堆最大数量上限（多次品开启时，合并后的等效次数上限按 MaxStackCount × 单件默认次数封顶）。",
                new AcceptableValueRange<int>(1, 999)));

        RemoveWeightCap = config.Bind(
            "Stack",
            "RemoveWeightCap",
            true,
            "取消单堆 4800g 限重（关闭后重物上限受 floor(4800 / 单件原重) 约束，不低于原版上限）。");

        WeightRatio = config.Bind(
            "Stack",
            "WeightRatio",
            1.0f,
            new ConfigDescription(
                "负重比例（1.0 = 原重，0.5 = 减半，0.0 = 零负重）。",
                new AcceptableValueRange<float>(0f, 4f)));

        AllowMultiUseMerge = config.Bind(
            "Advanced",
            "AllowMultiUseMerge",
            false,
            "允许合并多次使用物品（按使用次数累加并抬高 MaxUseTimes，不叠加件数）。");

        AllowPerishableStack = config.Bind(
            "Advanced",
            "AllowPerishableStack",
            false,
            "允许合并有保质期的易腐品（关闭时易腐品保持官方原版规则）。");

        PerishableLifeRule = config.Bind(
            "Advanced",
            "PerishableLifeRule",
            LifeRuleWeightedAverage,
            new ConfigDescription(
                "易腐品合并后的保质期计算策略。",
                new AcceptableValueList<string>(
                    LifeRuleWeightedAverage,
                    LifeRuleShortest,
                    LifeRuleLongest,
                    LifeRuleWithin1Day)));

        AllowAnimalStateMerge = config.Bind(
            "Advanced",
            "AllowAnimalStateMerge",
            false,
            "允许合并不同寿命/血统但性状与状态一致的养殖动物与蛋（仍受易腐品与多次使用物品开关制约）。");

        AnimalLifeRule = config.Bind(
            "Advanced",
            "AnimalLifeRule",
            LifeRuleWeightedAverage,
            new ConfigDescription(
                "养殖动物合并后的养殖寿命天数计算策略。",
                new AcceptableValueList<string>(
                    LifeRuleWeightedAverage,
                    LifeRuleShortest,
                    LifeRuleLongest)));

        SplitOneKey = config.Bind(
            "Split",
            "SplitOneKey",
            "Mouse2",
            "点一次拆 1 个/次的快捷键（支持键盘单键、Ctrl/Alt/Shift 组合键及鼠标中键/侧键 Mouse2/Mouse3/Mouse4；与弹窗键相同时自动退让为 None）。");

        SplitPopupKey = config.Bind(
            "Split",
            "SplitPopupKey",
            "K",
            "弹出拆分数量选择框的快捷键（支持键盘单键、Ctrl/Alt/Shift 组合键及鼠标中键/侧键 Mouse2/Mouse3/Mouse4；与拆 1 键冲突时弹窗优先）。");
    }

    internal static StackSettings Snapshot()
    {
        if (Enabled == null)
            return new StackSettings();

        var rawOne = SplitOneKey.Value;
        var rawPopup = SplitPopupKey.Value;
        WarnIfInvalidHotkey(rawOne, "SplitOneKey");
        WarnIfInvalidHotkey(rawPopup, "SplitPopupKey");
        if (StackSettings.IsKeyConflict(rawOne, rawPopup))
        {
            var normPopup = HotkeyBinding.NormalizeOrNone(rawPopup);
            var prev = Interlocked.Exchange(ref _warnedConflictKey, normPopup);
            if (!string.Equals(prev, normPopup, StringComparison.OrdinalIgnoreCase))
            {
                ItemStackPlugin.Log?.LogWarning(
                    $"[ItemStack] 快捷键冲突：SplitOneKey 与 SplitPopupKey 均为 {normPopup}，弹窗优先，SplitOneKey 已退让为 None");
            }
        }
        else
        {
            Interlocked.Exchange(ref _warnedConflictKey, null);
        }

        return new StackSettings(
            enabled: Enabled.Value,
            maxStackCount: MaxStackCount.Value,
            removeWeightCap: RemoveWeightCap.Value,
            weightRatio: WeightRatio.Value,
            allowMultiUseMerge: AllowMultiUseMerge.Value,
            allowPerishableStack: AllowPerishableStack.Value,
            perishableLifeRule: ParseLifeRule(PerishableLifeRule.Value),
            allowAnimalStateMerge: AllowAnimalStateMerge.Value,
            animalLifeRule: ParseAnimalLifeRule(AnimalLifeRule.Value),
            splitOneKey: rawOne,
            splitPopupKey: rawPopup);
    }

    private static LifeRule ParseLifeRule(string raw)
    {
        return raw?.Trim() switch
        {
            LifeRuleWeightedAverage => LifeRule.WeightedAverage,
            LifeRuleShortest => LifeRule.Shortest,
            LifeRuleLongest => LifeRule.Longest,
            LifeRuleWithin1Day => LifeRule.Within1Day,
            _ => Enum.TryParse<LifeRule>(raw, ignoreCase: true, out var parsed)
                ? parsed
                : LifeRule.WeightedAverage
        };
    }

    private static AnimalLifeRule ParseAnimalLifeRule(string raw)
    {
        return raw?.Trim() switch
        {
            LifeRuleWeightedAverage => SurvivalLog.ItemStack.AnimalLifeRule.WeightedAverage,
            LifeRuleShortest => SurvivalLog.ItemStack.AnimalLifeRule.Shortest,
            LifeRuleLongest => SurvivalLog.ItemStack.AnimalLifeRule.Longest,
            _ => Enum.TryParse<AnimalLifeRule>(raw, ignoreCase: true, out var parsed)
                ? parsed
                : SurvivalLog.ItemStack.AnimalLifeRule.WeightedAverage
        };
    }

    private static void WarnIfInvalidHotkey(string raw, string name)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var parsed = HotkeyBinding.Parse(raw);
        if (parsed.Valid) return;
        string sig = name + ":" + raw;
        if (!string.Equals(Interlocked.Exchange(ref _warnedInvalidKey, sig), sig, StringComparison.Ordinal))
        {
            ItemStackPlugin.Log?.LogWarning($"[ItemStack] {name} 配置 '{raw}' 不受支持（不支持左/右键或非法键名），已回退为 None");
        }
    }
}
