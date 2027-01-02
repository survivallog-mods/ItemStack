using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using SurvivalLog.ModShared;

namespace SurvivalLog.ItemStack;

[BepInPlugin(Guid, Name, Version)]
public sealed class ItemStackPlugin : BasePlugin
{
    public const string Guid = "com.local.survivallog.itemstack";
    public const string Name = "ItemStack";
    public const string Version = "1.0.4";

    internal static new ManualLogSource Log;
    internal static Harmony HarmonyInstance;
    internal static volatile bool ConfigDirty;

    public override void Load()
    {
        Log = base.Log;
        ItemStackConfig.Bind(Config);
        Config.SettingChanged += OnSettingChanged;
        HarmonyInstance = new Harmony(Guid);
        StackTableManager.Install(HarmonyInstance);
        WeightHooks.Install(HarmonyInstance);
        StackMergeHooks.Install(HarmonyInstance);
        FurnitureQuickMove.Install(HarmonyInstance);
        TradeQuickMove.Install(HarmonyInstance);
        AidDepotQuickMove.Install(HarmonyInstance);
        StackDragSortHooks.Install(HarmonyInstance);
        ConsumerSafetyHooks.Install(HarmonyInstance);
        CompressorAndTrapHooks.Install(HarmonyInstance);
        HusbandrySafetyHooks.Install(HarmonyInstance);
        SplitMessageBridge.Install();
        ItemStackTicker.OnConfigApplied += WeightHooks.RefreshAllLoadedOwners;
        ItemStackTicker.OnConfigApplied += SplitUiBridge.MarkConfigDirty;
        ItemStackTicker.OnMainThreadTick += SplitUiBridge.Tick;
        ItemStackTicker.Install();

        var s = ItemStackConfig.Snapshot();
        var summary =
            $"v{Version} Enabled={s.Enabled} MaxStack={s.MaxStackCount} RemoveWeightCap={s.RemoveWeightCap} " +
            $"WeightRatio={s.WeightRatio:0.##} MultiUse={s.AllowMultiUseMerge} " +
            $"Perishable={s.AllowPerishableStack}/{s.PerishableLifeRule} " +
            $"Animal={s.AllowAnimalStateMerge}/{s.AnimalLifeRule} Split={s.SplitOneKey}/{s.SplitPopupKey}";
        Log.LogInfo($"[ItemStack] loaded {summary}");
        ItemStackTrace.Write($"loaded {summary}");

        WelcomeTip.Install(Log);
    }

    private static void OnSettingChanged(object sender, SettingChangedEventArgs e)
    {
        ConfigDirty = true;
    }
}
