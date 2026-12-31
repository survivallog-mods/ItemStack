# ItemStack 物品堆叠 实现计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在顶层独立目录 `ItemStack/` 新建 BepInEx 6 IL2CPP mod `SurvivalLog.ItemStack`，放开常规单次物品堆叠（默认上限 99、默认取消 4800g 限重）、支持可选多次品累加 `UseTimes` 合并与易腐品保质期策略合并、提供单点零漂移负重比例、补齐 5 处下游消费/交易安全补丁，并通过 WebView 内嵌弹窗提供无冲突双快捷键拆堆。

**Architecture:** `Config_Item.StackLimit` 在 `StartBattle` / `AddItem`（21 参）前按单源准入模块 `StackEligibility` 直写并缓存原值；5 条合并路径统一经 `StackMergeHelper` + `ShelfLifeMath` 执行；负重在 `ItemWeightRules.GetActualWeight` 单点计算并在 `UpdateOwnerBagWeight` Postfix 同步 `BagComponent` / `BagStateComponent` 防漂移；拆堆通过 WebView 注入脚本 `itemstack.split.js` + `drain()` 队列交付 Unity 主线程，用官方 `TryFindStackSplitPos` + 21 参 `AddItem` + `DecreaseItemCount`/`SetUseTimes` 原生构造。

**Tech Stack:** BepInEx 6 IL2CPP（`net6.0`）+ Il2CppInterop + `HotUpdate.dll` + `0Harmony` + `Vuplex.WebView` + ModCenter `mcSpec 3` + 离线零依赖 `net6.0` 控制台单元测试项目。

**Spec:** [2026-12-30-itemstack-design.md](../specs/2026-12-30-itemstack-design.md)（v1.1，已批准）；关联决策：[ADR-0001](../adr/0001-table-write-stacklimit-and-native-pipeline.md)、[ADR-0002](../adr/0002-usetimes-accumulation-and-perishable-life-merge.md)、[ADR-0003](../adr/0003-central-weight-ratio-with-owner-recalc.md)、[ADR-0004](../adr/0004-webview-split-modal-with-main-thread-drain.md)。

## Global Constraints

- 路径：独立仓 `E:\Game\Mod\survivallog-mods\ItemStack\`，主工程 `SurvivalLog.ItemStack\`，单测工程 `SurvivalLog.ItemStack.Tests\`；游戏目录 `E:\SteamLibrary\steamapps\common\Survival Log\`；套件中枢 `E:\Game\Mod\survivallog-mods\suite\`。
- 身份：GUID `com.local.survivallog.itemstack`、Name `ItemStack`、AssemblyName/RootNamespace `SurvivalLog.ItemStack`、ModCenter 显示名「物品堆叠」（`mcSpec 3`，`modcenter.json` 必须 UTF-8 无 BOM）、占位 `<Version>0.1.0</Version>`（正式版本号由作者定）。
- 工程约束：单个业务 `.cs` ≤ 500 行，工具/纯规则 `.cs` ≤ 300 行；`.ps1` 纯 ASCII；不写存档文件、不手工克隆 `ItemData`、不挂 `Config_Item.get_StackLimit`、不在 WebView 回调线程修改游戏数据、不留下 `ItemCount == 0` 僵尸条目。
- 所有 Harmony 钩子外包 `try/catch`，异常只告警一次后静默降级、不往外抛；主线程状态刷新与命令消费走轻量 `MonoBehaviour`（`ItemStackTicker`）。
- 构建命令（必须检查 `$LASTEXITCODE`，不得用管道吞退出码）：
  `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" build "E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\SurvivalLog.ItemStack.csproj" -c Release > "E:\Game\Mod\survivallog-mods\ItemStack\build.log" 2>&1; $LASTEXITCODE`
- 离线单测命令：
  `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" run --project "E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack.Tests\SurvivalLog.ItemStack.Tests.csproj" -c Release`
- 游戏运行期间（`tasklist` 含 `SurvivalLog.exe`）禁止部署 dll 或杀进程；只在用户明确要求时执行 `git commit`（格式 `<type>：<描述>`）。
- 日志前缀 `[ItemStack]`；自证追踪文件 `BepInEx\ItemStack_trace.txt`。

## Review Focus

1. **单件重超过 4800g 且关闭「取消 4800g 限重」** → `4800 / weight` 整数除法得 `0` 时必须保底 `Max(orig, 1)`，绝不能写入 `StackLimit = 0` 或除零。→ Task 2 Step 1（`TestWeightCapOver4800`）
2. **极小负重比例与 `0.0` 边界** → `WeightRatio == 0` 严格返回 `0`；`WeightRatio > 0` 且 `baseWeight > 0` 保底 `1g`；原重为 `0` 恒返回 `0`；多次品合并后 `useTimes > cfg.UseTimes` 线性按比例算重。→ Task 2 Step 1（`TestWeightRatioEdges`）
3. **跨冰箱（`TimeScale != 1`）与常温合并易腐品及临界 24h / 已过期（`rem <= 0`）** → `Within1Day` 必须在 `TimeScale = 1` 基准下比较 `<= 24.0f` 小时，防 `TimeScale <= 0` 除零，写回后 `TimeLeftFrac ∈ [0, 1)` 且有效剩余小时守恒。→ Task 2 Step 1（`TestShelfLifeCrossTimeScale`）
4. **连续狂点中键拆 1 导致主线程队列消费时源堆已剩 1 或数量不足** → 拆堆前纯逻辑与主线程二次校验 `1 <= qty < total` 必须拒绝越界拆分，绝不产生 `ItemCount == 0` / `UseTimes == 0` 僵尸物品。→ Task 7 Step 1（`TestSplitPlanClampAndReject`）与 Step 3（`SplitService`）
5. **拆分弹窗打开期间 `BackpackUI` 被强制关闭或切场景** → `SplitUiBridge` 帧守卫检测到背包不可见而 `_modalFocusHeld == true` 时必须立即强制复位 `WebUILayer.SetKeyboardEnabled(false)` 与 `HotKey_SetTextInputActive(false)`，杜绝键盘快捷键永久卡死。→ Task 7 Step 5

---

### Task 1: 项目骨架、配置系统与 ModCenter 清单

**Files:**
- Create: `ItemStack/.gitignore`
- Create: `ItemStack/LICENSE`
- Create: `ItemStack/ModShared/WelcomeTip.cs`
- Create: `ItemStack/SurvivalLog.ItemStack/SurvivalLog.ItemStack.csproj`
- Create: `ItemStack/SurvivalLog.ItemStack/modcenter.json`
- Create: `ItemStack/SurvivalLog.ItemStack/StackSettings.cs`（纯 C# 零依赖：`PerishableLifeRule` 枚举 + `StackSettings` 只读结构体）
- Create: `ItemStack/SurvivalLog.ItemStack/ItemStackConfig.cs`
- Create: `ItemStack/SurvivalLog.ItemStack/ItemStackTrace.cs`
- Create: `ItemStack/SurvivalLog.ItemStack/ItemStackPlugin.cs`

**Interfaces:**
- Produces: `ItemStackPlugin`（`Guid`, `Name`, `Version`, `Log`, `ConfigDirty`）
- Produces: `ItemStackConfig`（`Bind(ConfigFile)`, `Enabled`, `MaxStackCount`, `RemoveWeightCap`, `WeightRatio`, `AllowMultiUseMerge`, `AllowPerishableStack`, `PerishableLifeRule`, `SplitOneKey`, `SplitPopupKey`, `Snapshot()` 返回不可变配置快照 `StackSettings`）
- Produces: `StackSettings`（纯 C# 值类型/只读结构体，供纯规则模块零 BepInEx 依赖读取）
- Produces: `ItemStackTrace.Write(string line)`

- [ ] **Step 1: 复制仓库标准骨架文件**
  - 创建 `ItemStack/.gitignore`（同 `ItemOneCell/.gitignore`：`bin/`、`obj/`、`release/`、`build.log`、`coscli_output/`）
  - 从 `ItemOneCell/LICENSE` 复制 `ItemStack/LICENSE`
  - 从 `suite/ModShared/WelcomeTip.cs` 复制 `ItemStack/ModShared/WelcomeTip.cs`

- [ ] **Step 2: 创建 `SurvivalLog.ItemStack/SurvivalLog.ItemStack.csproj`**
  - 参照 `ItemOneCell.csproj` + `CookQueue.csproj` + `AircraftCarrier.csproj`：`net6.0`、`AssemblyName`/`RootNamespace = SurvivalLog.ItemStack`、`Version = 0.1.0`、`Nullable = disable`、`DebugType = embedded`、`AppendTargetFrameworkToOutputPath = false`。
  - `<Compile Include="../ModShared/WelcomeTip.cs" />`
  - `<EmbeddedResource Include="modcenter.json" />`（Task 7 再追加 `itemstack.split.js`）
  - `<Reference>` 指向游戏目录 `BepInEx\core\`（`0Harmony`, `BepInEx.Core`, `BepInEx.Unity.IL2CPP`, `Il2CppInterop.Runtime`）和 `BepInEx\interop\`（`Il2Cppmscorlib`, `Il2CppSystem.Core`, `HotUpdate`, `R3`, `ObservableCollections`, `Vuplex.WebView`, `UnityEngine.CoreModule`, `UnityEngine.InputLegacyModule`），全部 `<Private>false</Private>`。

- [ ] **Step 3: 创建 `SurvivalLog.ItemStack/modcenter.json`（UTF-8 无 BOM，`mcSpec 3`）**
  - 严格按 spec §5.1 与 §5.8 编写 `display`（「物品堆叠」）、`summary`、`usage` 与 3 个分组：
    - `基础堆叠`：`Stack:MaxStackCount`（`badge:"now"`, `step:1`）、`Stack:RemoveWeightCap`（`badge:"now"`）、`Stack:WeightRatio`（`badge:"now"`, `step:0.1`）
    - `进阶合并`：`Advanced:AllowMultiUseMerge`（`badge:"now"`）、`Advanced:AllowPerishableStack`（`badge:"now"`）、`Advanced:PerishableLifeRule`（`badge:"now"`, `vis:{"key":"Advanced:AllowPerishableStack","value":true}`）
    - `背包拆分`：`Split:SplitOneKey`（`badge:"now"`）、`Split:SplitPopupKey`（`badge:"now"`）
  - 不写 `id`/`en`/`suite`/`enabled`/`order`/`def`/`opts`/普通 `type`。
  - 验证 BOM 与合法 JSON：
    Run: `python -c "import json,pathlib; b=pathlib.Path(r'E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\modcenter.json').read_bytes(); assert not b.startswith(b'\xef\xbb\xbf'), 'HAS BOM'; d=json.loads(b.decode('utf-8')); assert d['mcSpec']==3 and len(d['groups'])==3; print('modcenter ok')"`
    Expected: 输出 `modcenter ok`

- [ ] **Step 4: 实现 `StackSettings.cs`、`ItemStackConfig.cs`、`ItemStackTrace.cs`、`ItemStackPlugin.cs`**
  - `StackSettings.cs` 定义零依赖枚举 `PerishableLifeRule`（`WeightedAverage`, `Shortest`, `Longest`, `Within1Day`）与只读结构体 `StackSettings`（9 个配置值），供离线单元测试直接链入。
  - `ItemStackConfig.Bind(ConfigFile cfg)` 绑定 spec §5.1 全部 9 个键（`General:Enabled` 放最前），带 `AcceptableValueRange<int>(1, 999)`、`AcceptableValueRange<float>(0f, 4f)` 与 `AcceptableValueList<string>`（`PerishableLifeRule` 4 值；`SplitOneKey` / `SplitPopupKey` 9 值 `Mouse2/J/K/U/I/O/P/Y/None`）；当 `SplitOneKey == SplitPopupKey != "None"` 时 `EffectiveSplitOneKey` 退让为 `"None"` 并一次性打 `LogWarning`。
  - `ItemStackTrace.Write(string line)` 追加写 `Path.Combine(BepInEx.Paths.BepInExRootPath, "ItemStack_trace.txt")`（UTF-8 无 BOM，带时间戳，失败静默）。
  - `ItemStackPlugin.Load()` 绑定配置、订阅 `Config.SettingChanged` 置 `ConfigDirty = true`、调用 `WelcomeTip.Install(Log)`。

- [ ] **Step 5: 构建验证**
  - Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" build "E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\SurvivalLog.ItemStack.csproj" -c Release > "E:\Game\Mod\survivallog-mods\ItemStack\build.log" 2>&1; $LASTEXITCODE`
  - Expected: 退出码 `0`，生成 `SurvivalLog.ItemStack\bin\Release\SurvivalLog.ItemStack.dll`。

---

### Task 2: 纯规则核心层与离线单元测试（TDD）

**Files:**
- Create: `ItemStack/SurvivalLog.ItemStack/StackEligibility.cs`（≤ 300 行）
- Create: `ItemStack/SurvivalLog.ItemStack/ShelfLifeMath.cs`（≤ 300 行）
- Create: `ItemStack/SurvivalLog.ItemStack/WeightMath.cs`（≤ 300 行）
- Create: `ItemStack/SurvivalLog.ItemStack.Tests/SurvivalLog.ItemStack.Tests.csproj`
- Create: `ItemStack/SurvivalLog.ItemStack.Tests/Program.cs`

**Interfaces:**
- Consumes: `StackSettings`, `PerishableLifeRule`（`WeightedAverage`, `Shortest`, `Longest`, `Within1Day`）
- Produces: `StackMode` 枚举（`Excluded`, `CountStack`, `UseTimesMerge`）
- Produces: `StackEligibility`:
  - `StackMode Classify(ItemSpec spec, in StackSettings s)`（`ItemSpec`: `Id, OrigStackLimit, Category, Weight, Life, UseTimes, CutProductId`）
  - `int ComputeCountStackLimit(ItemSpec spec, in StackSettings s)`
  - `int ComputeUseTimesMergeCap(ItemSpec spec, in StackSettings s)`
  - `bool IsExcludedCategory(int category)`
- Produces: `ShelfLifeMath`:
  - `float BaseRemainingHours(int startTime, int timeLeft, float timeLeftFrac, float timeScale, float nowHours)`
  - `bool CanMergePerishable(float remDstBase, float remSrcBase, PerishableLifeRule rule)`（`Within1Day` 要求 `Math.Abs(remDstBase - remSrcBase) <= 24.0f`）
  - `ShelfLifeResult Merge(in ShelfLifeSample dst, int wDst, in ShelfLifeSample src, int wSrc, float nowHours, PerishableLifeRule rule)`（返回新 `TimeLeft`, `TimeLeftFrac`, `OriginalTimeLeft`）
- Produces: `WeightMath`:
  - `int ComputeActualWeight(in WeightItemSpec spec, int itemCount, int useTimes, int instanceWeight, float weightRatio)`（`WeightItemSpec`: `StackLimit, Weight, UseTimes, CutProductId, KeepWeightOnUse`）

- [ ] **Step 1: 创建测试工程 `SurvivalLog.ItemStack.Tests` 并先写失败测试（TDD Red）**
  - `SurvivalLog.ItemStack.Tests.csproj` 参照 `SaveMgr.Tests.csproj`（`<OutputType>Exe</OutputType>`, `net6.0`），直接 `<Compile Include="../SurvivalLog.ItemStack/StackSettings.cs" />`、`StackEligibility.cs`、`ShelfLifeMath.cs`、`WeightMath.cs`。
  - `Program.cs` 编写断言驱动与 4 组完整用例（覆盖全部 Review Focus #1–#3）：
    1. `TestEligibilityAndCaps` & `TestWeightCapOver4800`：验证 `Category <= 0`、`UseTimes < 0`（`-1`）、7 个排除品类 `{3,4,6,7,17,18,22}`、`CutProductId > 0` 全部返回 `Excluded`；单次非易腐返回 `CountStack`（默认上限 `99`）；`RemoveWeightCap=false` 时 1000g→4、6000g→`Max(orig,1)`（防 0）；易腐单次品随 `AllowPerishableStack` 切换；多次品 `UseTimes > 1` 永不进 `CountStack`，仅在 `AllowMultiUseMerge=true`（且易腐满足开关）时返回 `UseTimesMerge`，其次数上限正确受 `MaxStackCount * UseTimes` 与 4800g 双重约束。
    2. `TestShelfLifeCrossTimeScale`：验证 `WeightedAverage`（常温+冰箱 `TimeScale=2.0f` 权重 3:1 合并，换算回目标容器 `TimeScale` 后误差 `< 0.001h` 且 `TimeLeftFrac ∈ [0, 1)`）、`Shortest`、`Longest`、`Within1Day`（`23.9h` 允许、`24.1h` 拒绝）、`TimeScale <= 0` 与 `rem <= 0` 过期项安全不抛异常不除零。
    3. `TestWeightRatioEdges`：验证 `instanceWeight > 0` 优先且乘 `WeightRatio`；`StackLimit > 1` 按 `itemCount * weight`；多次品 `useTimes > cfg.UseTimes`（如 `8/8` 对默认 `4`）按 2 倍原重线性算重；`0 < useTimes < cfg.UseTimes && !KeepWeightOnUse` 保持原版 100g 阶梯最低 100g；`WeightRatio == 0` 严格返 `0`；`WeightRatio == 0.01` 且 `baseWeight > 0` 保底 `1g`；`baseWeight == 0` 恒返 `0`。

- [ ] **Step 2: 运行测试确认编译/执行失败（Red 验证）**
  - Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" run --project "E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack.Tests\SurvivalLog.ItemStack.Tests.csproj" -c Release`
  - Expected: FAIL（`StackEligibility`/`ShelfLifeMath`/`WeightMath` 尚未实现）

- [ ] **Step 3: 实现 `StackEligibility.cs`、`ShelfLifeMath.cs`、`WeightMath.cs`**
  - 严格按 spec §5.2、§5.4、§5.5 最小实现，零 Unity/IL2CPP/BepInEx 依赖，每文件 ≤ 200 行。

- [ ] **Step 4: 运行离线单测与主工程构建（Green 验证）**
  - Run: `& "E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe" run --project "E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack.Tests\SurvivalLog.ItemStack.Tests.csproj" -c Release`
  - Expected: 退出码 `0`，所有用例 PASS。
  - Run 主工程构建验证（同 Task 1 Step 5），Expected: 退出码 `0`。

---

### Task 3: 配置表改写、原值缓存与主线程热更新守卫

**Files:**
- Create: `ItemStack/SurvivalLog.ItemStack/StackTableManager.cs`（≤ 300 行）
- Create: `ItemStack/SurvivalLog.ItemStack/ItemStackTicker.cs`（≤ 200 行）
- Modify: `ItemStack/SurvivalLog.ItemStack/ItemStackPlugin.cs`（接入 `StackTableManager.Install()` 与 `ItemStackTicker.Install()`）

**Interfaces:**
- Consumes: `ItemStackPlugin`, `ItemStackConfig`, `StackEligibility`, `ItemStackTrace`
- Produces: `StackTableManager`:
  - `void Install(Harmony harmony)`（挂 `ItemManager.StartBattle` Prefix 与 `ItemManager.AddItem` 最长重载 Prefix）
  - `(int scanned, int changed, double ms) ApplyAll()`
  - `int RestoreAll()`
  - `bool TryGetOrigStackLimit(int itemId, out int orig)`
  - `ItemSpec ToSpec(Config_Item row)`（读取缓存的官方原 `StackLimit` 而非已被本 mod 改写后的值！）
- Produces: `ItemStackTicker`:
  - `void Install()`（`ClassInjector.RegisterTypeInIl2Cpp<ItemStackTicker>()` + `DontDestroyOnLoad` 单例）
  - `event Action OnMainThreadTick`（供 Task 4 负重刷新、Task 7 `SplitUiBridge` 挂接帧循环）

- [ ] **Step 1: 实现 `StackTableManager.cs`**
  - 维护 `Dictionary<int, int> _origStackLimits`（首次见到某 ID 记录官方原值，幂等不覆盖；`ToSpec` 必须传入原始 `StackLimit`）。
  - `ApplyAll()`：遍历 `ConfigManager._Config_Item_Dict`，若 `Enabled == false` 调用 `RestoreAll()`；否则按 `StackEligibility.Classify` 对 `CountStack` 写入 `ComputeCountStackLimit`，对非 `CountStack`（如开关切关后的易腐品或 `UseTimesMerge`）还原为原值。首次进档记一行 `ItemStackTrace.Write`。
  - `StartBattle` Prefix：无条件更新快照并执行 `ApplyAll()`；
  - `AddItem`（按参数最多动态选 21 参重载）Prefix：若 `Enabled` 且该行未对齐，先刷新当前 `itemConfigId` 单行，距上次全表 > 5000ms 再补全表自愈。
  - 所有钩子外包 `try/catch` + 一次性告警守卫。

- [ ] **Step 2: 实现 `ItemStackTicker.cs` 并接入 `ItemStackPlugin.Load()`**
  - `Update()` 首行检查 `ItemStackPlugin.ConfigDirty`：置 `false` 后调 `StackTableManager.ApplyAll()` 并触发配置变更事件（供 Task 4 重算容器负重 + 刷 UI）；随后 `Invoke` 主线程 tick 委托（包 `try/catch`）。
  - `ItemStackPlugin.Load()` 中按顺序调用 `ItemStackConfig.Bind`、`StackTableManager.Install(harmony)`、`ItemStackTicker.Install()`、`WelcomeTip.Install(Log)`。

- [ ] **Step 3: 构建验证**
  - Run 主工程 Release 构建；Expected: 退出码 `0`。

---

### Task 4: 负重单点接管与容器缓存零漂移同步

**Files:**
- Create: `ItemStack/SurvivalLog.ItemStack/WeightHooks.cs`（≤ 300 行）
- Modify: `ItemStack/SurvivalLog.ItemStack/ItemStackPlugin.cs`（安装 `WeightHooks` 并绑定配置变更后的 `RefreshAllLoadedOwners`）

**Interfaces:**
- Consumes: `ItemStackConfig.Snapshot()`, `StackTableManager.ToSpec`, `WeightMath.ComputeActualWeight`, `ItemStackTrace`
- Produces: `WeightHooks`:
  - `void Install(Harmony harmony)`
  - `void SyncOwnerWeightCache(ItemManager im, long ownerId)`（精确对齐 `BagComponent.BagWeight` 或 `BagStateComponent.CurrentWeight`）
  - `void RefreshAllLoadedOwners()`（遍历当前 `ItemManager.OwnerCache` 同步所有已加载容器，并派发 `Ac_Item_RefreshAllBagViews.SendAction()`）

- [ ] **Step 1: 实现 `GetActualWeight` Prefix**
  - 目标：`GameCore.HotUpdate.ItemWeightRules.GetActualWeight(Config_Item, int, int, int)`。
  - 若 `!Enabled` 或 `config == null`，返回 `true` 走原版；否则按当前 `config.StackLimit`、`config.weight`、`config.UseTimes`、`config.CutProductId`、`config.KeepWeightOnUse` 调 `WeightMath.ComputeActualWeight(..., s.WeightRatio)` 写入 `__result` 并返回 `false`。

- [ ] **Step 2: 实现 `UpdateOwnerBagWeight` Postfix 与 `SyncOwnerWeightCache`**
  - 目标：`ItemManager.UpdateOwnerBagWeight(long ownerId, int weightDelta, int itemConfigId, int itemCount)`。
  - 带 `[ThreadStatic] static bool _inSync` 防重入守卫；仅当 `Enabled && (Math.Abs(s.WeightRatio - 1f) > 0.0001f || s.AllowMultiUseMerge)` 且非 `IsSyntheticBagOwner(ownerId)` 时执行 `SyncOwnerWeightCache(__instance, ownerId)`。
  - `SyncOwnerWeightCache` 通过 `ItemManager.GetBagCurrentWeight(ownerId)` 算出 `exact = (int)Math.Round(...)`，查询 `AgentManager.GetAgent(ownerId)`：
    - 有 `BagComponent` → 仅当 `bagComp.BagWeight != exact` 时对齐 `bagComp.BagWeight = exact`（经反射/interop setter）；
    - 有 `BagStateComponent` → 仅当 `stateComp.CurrentWeight != exact` 时用差值 `exact - stateComp.CurrentWeight` 调 `stateComp.UpdateBagWeight(delta)` 以同步箱体视觉档位；
    - 绝不修改 `ItemDetailsComponent`。

- [ ] **Step 3: 绑定配置热更新回调并构建验证**
  - 在 `ItemStackTicker` 消费 `ConfigDirty` 时调用 `WeightHooks.RefreshAllLoadedOwners()`。
  - Run 主工程 Release 构建；Expected: 退出码 `0`。

---

### Task 5: 合并引擎全链路补丁（5 条入口）

**Files:**
- Create: `ItemStack/SurvivalLog.ItemStack/StackMergeHelper.cs`（≤ 300 行）
- Create: `ItemStack/SurvivalLog.ItemStack/StackMergeHooks.cs`（≤ 500 行）
- Modify: `ItemStack/SurvivalLog.ItemStack/ItemStackPlugin.cs`（安装 `StackMergeHooks`）

**Interfaces:**
- Consumes: `ItemStackConfig`, `StackTableManager`, `StackEligibility`, `ShelfLifeMath`, `WeightHooks`, `ItemStackTrace`
- Produces: `StackMergeHelper`:
  - `[ThreadStatic] internal static bool SuppressAutoStackForSplit;`（供 Task 7 `SplitService` 在 `try/finally` 内压制 `CountStack` 与 `UseTimesMerge` 自动回吸）
  - `bool IsProtectedContainer(long ownerId)`（`IsSyntheticBagOwner` / `IsNoMergeCookingBench` / `TradeUI` 活跃态）
  - `bool CanMergeInstances(ItemData src, ItemData dst, Config_Item cfg, in StackSettings s, float nowHours, bool isManualDrag)`
  - `void ApplyMergedShelfLife(ItemData dst, int oldWeight, in ShelfLifeSample srcSample, int addedWeight, Config_Item cfg, float nowHours, PerishableLifeRule rule)`
  - `void NotifyItemUpdated(ItemData item)`（派发 `EnumNotify_ItemBag.AddOrNotifyItem = 3002`）
  - `void NotifyItemDeleted(long itemId)`（派发 `EnumNotify_ItemBag.DelItem = 3005`）
  - `int ConsolidateOwner(ItemManager im, long ownerId)`（单容器全量合堆：`CountStack` + `UseTimesMerge`，跳上锁项，`Within1Day` 按基准剩余小时排序后贪心相邻合并，末尾调 `SyncSingleBag(ownerId)`）
- Produces: `StackMergeHooks.Install(Harmony harmony)`

- [ ] **Step 1: 实现 `StackMergeHelper.cs`**
  - 统一实现 `IsProtectedContainer`（查 `ItemManager.IsSyntheticBagOwner`、`ItemManager.IsNoMergeCookingBench` 及 `State_Web_TradeUI` 打开态）、`CanMergeInstances`（完整比对 `Polluted`、`Soaked`、`AnimalState`、`NoPackage`、`InstanceBurnValue`、`InstanceWeight == 0`、`!IsInfiniteUse`、`ItemValueDisplayHelper.AreVdEqual`、忽略 `IsMapPreset`、自动跳过 `Locked`、手动拖拽允许未锁源进已锁目标、易腐品调 `ShelfLifeMath.CanMergePerishable`）、`ApplyMergedShelfLife` 与 `ConsolidateOwner`。

- [ ] **Step 2: 在 `StackMergeHooks.cs` 实现入包与转移补丁（路径 1–3）**
  - **路径 1 `ItemManager.TryAddItemToBag` Prefix**：当 `Enabled && !SuppressAutoStackForSplit && !IsProtectedContainer(ownerId)` 时，按 `StackEligibility.Classify` 接管入包合堆：
    - `CountStack`：按 `CanMerge` 遍历目标容器同类未满堆，逐堆算 `ApplyMergedShelfLife` → 调 `IncreaseItemCount(dst, xfer)` → `NotifyItemUpdated(dst)`；余量为 `0` 直接置 `__result = true` 返回 `false`；有余量时更新入参 `itemCount = remaining` 并置短标志跳过原版会覆写保质期的内建 `FindStackableItem` 分支，交原版开新格。
    - `UseTimesMerge`：遍历可累加且未满 `ComputeUseTimesMergeCap` 的目标件，累加 `UseTimes`、抬高 `MaxUseTimes = Max(Max(cfg.UseTimes, dst.MaxUseTimes), dst.UseTimes)`、更新保质期、`NotifyItemUpdated` 与 `WeightHooks.SyncOwnerWeightCache`；全吸收返回 `true`。
  - **路径 2 `ItemManager.FindStackableItem` Prefix**：当 `SuppressAutoStackForSplit` 或 `TryAddItemToBag` 余量开新格短标志开启时直接 `__result = null; return false;`；常规直调 `AddItem` 路径下放宽 `isMapPreset` 并在有线程上下文时按 `CanMerge` 过滤。
  - **路径 3 `ItemManager.TryQuickMoveItem` 与 `ExecuteMoveBag` Prefix**：在原版原生循环回池 `src` 前主动完成跨容器合堆（`CountStack` 带 `ApplyMergedShelfLife`，`UseTimesMerge` 累加至 `UseTimesMergeCap`）；且在 `ExecuteMoveBag` 中按 `GetActualWeight` 计算负重预算，修复 `WeightRatio < 1.0` 提前误判目标超重中止的问题。

- [ ] **Step 3: 在 `StackMergeHooks.cs` 实现拖拽与全 8 处整理补丁（路径 4–5）**
  - **路径 4 拖拽合并**：
    - `ItemManager.FindMergeTarget` 与 `ItemManager.TryMergeIntoOwner`：对 `UseTimesMerge` 放宽合并上限至 `ComputeUseTimesMergeCap`，允许满瓶并满瓶，合并后同步 `MaxUseTimes` 并按 `PerishableLifeRule` 覆写保质期（不挂已内联 0 调用的 `ApplyMerge`）；
    - `ItemManager.ExecuteSmartDrop` 与 `ItemManager.ExecuteSwap` Prefix：检测源项与指针目标项满足 `CountStack` 合并条件（`isManualDrag: true`）且 `dst.ItemCount < cfg.StackLimit` → 直接算 `ApplyMergedShelfLife` + `IncreaseItemCount` + `DecreaseItemCount`/`RemoveItem` + `SyncBothBags`，返回 `false` 跳过互换。
  - **路径 5 整理合堆**：
    - 挂 8 个非交易整理派发边界 Prefix：`Reducer_Web_BackpackUI.Trigger_RA_Sort`、`Reducer_Web_Cooking.Trigger_RA_SortBag`、`Reducer_Web_ToolTable.Trigger_RA_Sort`、`Reducer_Web_Compressor.Trigger_RA_Sort`、`Reducer_Web_Shredder.Trigger_RA_Sort`、`Reducer_Web_DroneHub.Trigger_RA_Sort`、`Reducer_Web_GreenhouseBuild.Trigger_RA_Sort`、`Reducer_Web_HusbandryUpgrade.Trigger_RA_Sort`（绝不挂 `Reducer_Web_TradeUI.Trigger_RA_Sort`），从 `baseAction` 与对应界面 Redux `State` 读取本次整理的 `ownerId`，在 Redux 读取快照前先调 `StackMergeHelper.ConsolidateOwner`（含 `SyncSingleBag` 刷新 Redux 状态）；
    - 同步挂 `ItemManager.MergeStacksForHub` Prefix 对齐无人机中控台逻辑整理。

- [ ] **Step 4: 接入 `ItemStackPlugin.Load()` 并构建验证**
  - Run 主工程 Release 构建；Expected: 退出码 `0`。检查 `StackMergeHelper.cs` ≤ 300 行、`StackMergeHooks.cs` ≤ 500 行（若超限按「入包转移」与「拖拽整理」拆为两个文件）。

---

### Task 6: 下游消费者与交易安全补丁（5 处）

**Files:**
- Create: `ItemStack/SurvivalLog.ItemStack/ConsumerSafetyHooks.cs`（≤ 400 行）
- Modify: `ItemStack/SurvivalLog.ItemStack/ItemStackPlugin.cs`（安装 `ConsumerSafetyHooks`）

**Interfaces:**
- Consumes: `ItemStackConfig`, `StackMergeHelper`（`SuppressAutoStackForSplit`、`NotifyItemUpdated`）, `WeightHooks`, `ItemStackTrace`
- Produces: `ConsumerSafetyHooks.Install(Harmony harmony)`

- [ ] **Step 1: 实现烹饪/火锅上灶预拆与防御兜底（#1）**
  - 挂 `ItemManager.TryPreSplitForCooking(long itemId, long toOwnerId)` Prefix：当 `Enabled` 且目标 `item.ItemCount > 1` 时，拆出 1 件放上灶台（复用 `SuppressAutoStackForSplit` + 21 参 `AddItem` 建 1 件到原包/灶台供原版后续移入，并对源堆 `DecreaseItemCount(item, 1)`，返回新件实例 ID），保证灶台 UI 预览、`ValidateClientRecipeIds` 与结算全部看到单件。
  - 在 `Furniture.SettleCookingResult` 与 `Furniture.SettleHotPotResult` 补轻量 Prefix/Postfix 兜底：若旧档或脚本已在灶台留下 `ItemCount > 1` 槽位，结算前暂存并压成 `ItemCount = 1`，结算后恢复余下 `N - 1` 件，杜绝刷饱腹或吞整堆。

- [ ] **Step 2: 实现调酒、压缩机、酿酒返瓶与多次品交易定价补丁（#2–#5）**
  - **#2 调酒**：
    - `Furniture.CollectBartendStock` Postfix：补足槽位中单次堆叠原料（`cfg.UseTimes <= 1 && item.ItemCount > 1`）遗漏的 `(item.ItemCount - 1) * Math.Max(1, item.UseTimes)` 份数；
    - `ItemManager.ConsumeUseTimesByConfigId` Prefix：消耗到单次堆叠原料（`item.ItemCount > 1 && cfg.UseTimes <= 1`）时按需调 `DecreaseItemCount`，避免 `UseTimes` 扣 0 残留僵尸堆。
  - **#3 压缩机**：`Furniture.OnCompressorStart` Prefix/Postfix 拦截对 `ItemCount > 1` 槽位的 `ForceRemoveItem` 整堆销毁，改为每次压缩仅 `DecreaseItemCount(item, 1)`、保留余件在槽。
  - **#4 酿酒返瓶**：`Furniture.TryFinishBrew` Prefix 记录本批被消费原料的等效整瓶份数 `bottles = Math.Max(item.ItemCount, cfg.UseTimes > 1 ? (int)Math.Ceiling((double)consumedUses / cfg.UseTimes) : 1)`；Postfix 若 `bottles > 1`，补发额外 `bottles - 1` 份返还容器（复用官方 `ResolveConsumeReturnItems` 或 `TryAddItemToBag`）。
  - **#5 多次品交易保值**：`TradeValueUses.Effective(Config_Item cfg, int useTimes, int maxUseTimes, Nullable<float> unsetFallback)` Postfix：当 `Enabled && cfg != null && cfg.UseTimes > 1 && useTimes > cfg.UseTimes` 时，将 `__result` 修正为 `(float)useTimes`。
  - 严禁给饲料机（`EvaluateFeedMill`/`OnFeedMillStart`/`TryFinishFeedMill`）打补丁。

- [ ] **Step 3: 接入 `ItemStackPlugin.Load()` 并构建验证**
  - Run 主工程 Release 构建；Expected: 退出码 `0`。

---

### Task 7: 背包拆分执行器与 WebView 内嵌弹窗

**Files:**
- Create: `ItemStack/SurvivalLog.ItemStack/SplitMath.cs`（≤ 150 行，纯规则可单测）
- Create: `ItemStack/SurvivalLog.ItemStack/SplitService.cs`（≤ 300 行）
- Create: `ItemStack/SurvivalLog.ItemStack/itemstack.split.js`（内嵌前端脚本）
- Create: `ItemStack/SurvivalLog.ItemStack/SplitUiBridge.cs`（≤ 450 行）
- Modify: `ItemStack/SurvivalLog.ItemStack/SurvivalLog.ItemStack.csproj`（追加 `<EmbeddedResource Include="itemstack.split.js" />`）
- Modify: `ItemStack/SurvivalLog.ItemStack/ItemStackPlugin.cs`（挂载 `SplitUiBridge.Tick` 到 `ItemStackTicker.OnMainThreadTick`）
- Modify: `ItemStack/SurvivalLog.ItemStack.Tests/SurvivalLog.ItemStack.Tests.csproj` 与 `Program.cs`（追加 `SplitMath` 单测）

**Interfaces:**
- Consumes: `ItemStackConfig`, `StackMergeHelper.SuppressAutoStackForSplit`, `StackMergeHelper.IsProtectedContainer`, `WeightHooks.SyncOwnerWeightCache`, `ItemStackTicker.OnMainThreadTick`
- Produces: `SplitMath`:
  - `SplitPlan TryPlan(int itemCount, int useTimes, int cfgUseTimes, bool allowMultiUseMerge, int requestedQty)`（返回 `Valid`, `IsUseTimesSplit`, `SplitQty`, `Remaining`, `NewMaxUseTimes`, `SrcMaxUseTimes`）
- Produces: `SplitService.ExecuteSplit(long itemId, int requestedQty)`（主线程执行，返回是否成功）
- Produces: `SplitUiBridge.Tick()`（WebView 注入、探活、快捷键轮询、焦点守卫与 `drain()` 队列消费）

- [ ] **Step 1: 写 `SplitMath` 失败测试并实现 `SplitMath.cs`（TDD，覆盖 Review Focus #4）**
  - 在 `Tests/Program.cs` 新增 `TestSplitPlanClampAndReject`：
    - `CountStack`（`count=10, req=1`）→ `Valid=true, IsUseTimesSplit=false, SplitQty=1, Remaining=9`；
    - 狂点拆到 `count=1, req=1` → `Valid=false`（拒绝产生 0 僵尸）；
    - `req <= 0` 或 `req >= total` → `Valid=false`；
    - `UseTimesMerge` 开启（`count=1, useTimes=8, cfgUseTimes=4`）：拆 1 → `NewMax=4, SrcMax=7`；拆 4 → `NewMax=4, SrcMax=4`；拆 5 → `NewMax=5, SrcMax=4`；关闭 `allowMultiUseMerge` 时返回 `Valid=false`。
  - Run 离线单测（先红后绿）；Expected: 全部 PASS，退出码 `0`。

- [ ] **Step 2: 实现 `SplitService.cs`**
  - 入口 `ExecuteSplit(long itemId, int requestedQty)`（仅主线程调用）：
    1. 从 `ItemManager` 查实例、验证非空、非 `StackMergeHelper.IsProtectedContainer(src.OwnerId)`、调 `SplitMath.TryPlan` 验证合法；
    2. 调官方 `ItemManager.TryFindStackSplitPos(src.OwnerId, cfg, out Vector2Int emptyPos)`；失败则发官方 `Text_ItemManager_BagNoSpace` 提示并返回 `false`；
    3. 在 `try { StackMergeHelper.SuppressAutoStackForSplit = true; ... } finally { StackMergeHelper.SuppressAutoStackForSplit = false; }` 保护下调官方 21 参 `ItemManager.AddItem(...)` 在 `emptyPos` 创建完整新实例（原样传递 `StartTime`, `TimeLeft`, `TimeScale`, `OriginalTimeLeft`, `InstanceVD`, `InstanceEffectEnd`, `InstanceBurnValue`, `Polluted`, `IsMapPreset`, `NoPackage`, `InstanceWeight`, `AnimalState`, `Soaked`），创建后复制 `newItem.TimeLeftFrac = src.TimeLeftFrac`；
    4. 拆数量调 `DecreaseItemCount(src, plan.SplitQty)`；拆次数调 `SetUseTimes(src, plan.Remaining)` 且对齐双方 `MaxUseTimes`（`plan.NewMaxUseTimes` / `plan.SrcMaxUseTimes`）；
    5. 调 `WeightHooks.SyncOwnerWeightCache(im, src.OwnerId)` 与 `AddOrNotifyItem(3002)` / `SyncSingleBag(src.OwnerId)` 刷新界面。

- [ ] **Step 3: 编写内嵌前端脚本 `itemstack.split.js` 并加入 `.csproj` `EmbeddedResource`**
  - 幂等挂载 `window.__ITEMSTACK__`（IIFE 顶部 `if (window.__ITEMSTACK__) return;`），实现：
    - 捕获阶段追踪 `BackpackUI` 内 `.item` 指针悬停，并结合 Vue 实例 `tooltipState.item` 读取当前悬停 `itemId`、`cfgId`、`count`、`useTimes`、`useTimesMax`、`name`（拖拽中、喷雾/擦拭模式、交易界面自动静音）；
    - `setConfig(cfgJson)` 接收 C# 下发的 `enabled`, `allowMultiUse`, `splitOneIsMiddle`, `splitPopupIsMiddle` 以及 `multiUseDefaults`（`{ [cfgId]: cfg.UseTimes }` 映射，用于前端准确提供「1 整份」预设按钮，因为原版 `BackpackUI` item DTO 不带 `cfg.UseTimes`）；
    - 捕获阶段监听 `mousedown (e.button === 1)`：命中中键绑定动作时 `e.preventDefault(); e.stopPropagation();` 直接推 `{op:"split", itemId, qty:1}` 或打开弹窗；
    - `triggerSplitOne()` 与 `openModal()`：供 C# 键盘按键触发；弹窗样式对齐 `BackpackUI` 暗色卡片，按 `viewportZoom` 定位防出界，提供 `[-]`、数字输入框、`[+]`、滑条、`[1]`/`[1/4]`/`[一半]`（多次品追加 `[1整份]`）、`[取消]`/`[确认拆分]`，打开时入队 `{op:"focus", active:true}`，关闭/Enter/Esc/点外部遮罩入队 `{op:"focus", active:false}`；
    - `drain()` 弹出并清空待发命令数组 JSON。
  - 语法检查：
    Run: `node --check "E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\itemstack.split.js"`
    Expected: 退出码 `0`，零语法错误。

- [ ] **Step 4: 实现 `SplitUiBridge.cs` 并接入 `ItemStackTicker`（覆盖 Review Focus #5）**
  - 参照 `CookQueueUi.cs` / `RailUi.cs`：定位 `WebUI_BackpackUI` 所属 `IWebView`，探活 + 幂等注入 `itemstack.split.js`（WebView 重建自动复位并重注），仅在 `BackpackUI` 可见时推配置与拉取 `drain()` 入 `ConcurrentQueue<string>`。
  - 主线程 `Tick()` 首行消费队列（每帧最多 8 条）：
    - `split` → 调 `SplitService.ExecuteSplit`；
    - `focus` → 托管 `WebUILayer.SetKeyboardEnabled(active)` 与 `EventDispatcherTools.NotifyGlobal(EnumNotify_HotKey.HotKey_SetTextInputActive, active)`，记录 `_modalFocusHeld = active`。
  - **强制焦点守卫（Review Focus #5）**：一旦检测到 `!isBackpackVisible || !Enabled` 且 `_modalFocusHeld == true`，立即强制调用 `SetKeyboardEnabled(false)` + `HotKey_SetTextInputActive(false)` 并置 `_modalFocusHeld = false`。
  - C# 按键轮询：仅当 `Enabled && isBackpackVisible && !_modalFocusHeld && !HotKeyManagerIsTextInputActive` 时用 `Input.GetKeyDown` 检测配置的键盘键（`SplitPopupKey` / 键盘版 `SplitOneKey`），向前端派发 `openModal()` 或 `triggerSplitOne()`。

- [ ] **Step 5: 构建与离线单测验证**
  - Run 离线单测 + 主工程 Release 构建；Expected: 两者退出码均为 `0`。

---

### Task 8: `moddeps.json` 契约登记、兼容性静态核对与交付文档

**Files:**
- Modify: `E:\Game\Mod\survivallog-mods\suite\tools\gamekb\moddeps.json`（新增 `ItemStack` 条目）
- Create: `ItemStack/SurvivalLog.ItemStack/DESIGN.md`
- Create: `ItemStack/SurvivalLog.ItemStack/CHANGELOG.md`
- Create: `ItemStack/SurvivalLog.ItemStack/VERIFY.md`
- Create: `ItemStack/README.md`
- Create: `ItemStack/ReleaseREADME.md`
- Create: `ItemStack/release.ps1`（纯 ASCII，参照 `ItemOneCell/release.ps1`）

**Interfaces:**
- Consumes: Task 1–7 全部最终 Harmony 靶点与字段访问列表

- [ ] **Step 1: 在 `suite/tools/gamekb/moddeps.json` 登记 `ItemStack`**
  - 登记全部 Harmony 靶点（`ItemManager.StartBattle`, `AddItem(21参)`, `TryAddItemToBag`, `FindStackableItem`, `TryQuickMoveItem`, `ExecuteMoveBag`, `ExecuteSmartDrop`, `ExecuteSwap`, `FindMergeTarget`, `TryMergeIntoOwner`, `MergeStacksForHub`, `UpdateOwnerBagWeight`, `TryPreSplitForCooking`, `ConsumeUseTimesByConfigId`, 8 个 `Trigger_RA_Sort*`, `ItemWeightRules.GetActualWeight`, `Furniture.SettleCookingResult`, `SettleHotPotResult`, `CollectBartendStock`, `OnCompressorStart`, `TryFinishBrew`, `TradeValueUses.Effective`）与字段依赖（`Config_Item`: `ID, StackLimit, Category, weight, Life, UseTimes, CutProductId, KeepWeightOnUse`）。
  - 运行静态兼容性检查：
    Run: `node "E:\Game\Mod\survivallog-mods\suite\tools\gamekb\modcompat_check.js" "E:\Game\Mod\survivallog-mods\gamekb\2026-12-25_27649819"`
    Expected: 输出中 `ItemStack` 零红灯、全部符号命中。

- [ ] **Step 2: 编写随仓文档与发版脚本**
  - `SurvivalLog.ItemStack/DESIGN.md`（精炼引用 spec 与 4 份 ADR，记录模块职责与边界）
  - `SurvivalLog.ItemStack/CHANGELOG.md`（`0.1.0` 首发条目）
  - `SurvivalLog.ItemStack/VERIFY.md`（对应 spec §7 的 8 项实机验收步骤与自证文件断言，供作者逐项实机核对）
  - `ItemStack/README.md`、`ReleaseREADME.md`、`release.ps1`（确保 `release.ps1` 纯 ASCII、无非 ASCII 字符）。

- [ ] **Step 3: 最终全量校验**
  - Run 离线单测 + 主工程 Release 构建 + `modcenter.json` BOM 校验 + `itemstack.split.js` 语法检查 + `release.ps1` ASCII 检查 + 单文件行数检查（所有业务 `.cs` ≤ 500 行、工具/纯规则 `.cs` ≤ 300 行）。
  - Expected: 全部检查退出码 `0`。
  - 停下来向作者汇报可部署实机验收（不擅自创建 git commit、不在游戏运行时部署 dll）。
