# SurvivalLog.ItemStack 设计文档

> 物品堆叠：放开常规单次无保质期物品堆叠上限（默认 99、默认取消 4800g 单堆限重），可选开启多次使用品累加次数合并与易腐品保质期策略合并，提供负重比例调节与双快捷键拆堆。
> 完整取证与设计裁定见 `docs/superpowers/specs/2026-12-30-itemstack-design.md` 及以下 4 份 ADR（唯一来源，冲突以 spec 为准）：
> - [ADR-0001：堆叠上限直写物品表并复用原生合并管线](../docs/adr/0001-table-write-stacklimit-and-native-pipeline.md)
> - [ADR-0002：多次使用品累加次数与易腐品保质期策略合并](../docs/adr/0002-usetimes-accumulation-and-perishable-life-merge.md)
> - [ADR-0003：负重比例与多次品线性重算单点收口于 GetActualWeight 并同步容器缓存](../docs/adr/0003-central-weight-ratio-with-owner-recalc.md)
> - [ADR-0004：拆分交互采用 WebView 内嵌弹窗与主线程原生构造拆堆](../docs/adr/0004-webview-split-modal-with-main-thread-drain.md)
> 本文档随源码存放；每次迭代改动必须同步更新。

## 1. 功能定位

解决官方创意工坊 `rules.stack` 仅开放 87 件白名单、硬限单堆 4800g、无法合并多次品与易腐品、背包无拆堆手段四大限制。本 mod 从零设计、以顶层独立仓接入 ModCenter（`mcSpec 3`），只管堆叠、负重比例、拆堆及下游消费安全；不改占格（归 `ItemOneCell`）、不改容器容量/负重上限（归柜子系 mod）。

## 2. 实现原理与钩子清单（gamekb `2026-12-30_27783103`）

### 2.1 四条核心机制

1. **配置表直写（ADR-0001）**：在 `ItemManager.StartBattle(1参)` Prefix 全表刷写符合 `StackEligibility` 的 `Config_Item.StackLimit`，`ItemManager.AddItem(22参)` Prefix 做单行 + 5 秒节流全表兜底；首次改写前缓存官方原值，停用时全量还原；绝不挂 `Config_Item.get_StackLimit`。
2. **双模式合并引擎（ADR-0002）**：单次常规品走 `CountStack`；多次品（`UseTimes > 1`）永不抬高 `StackLimit`，开启开关后走累加 `UseTimes` + 抬高 `MaxUseTimes`；易腐品（`Life > 0`）关闭时按原版，开启后按 4 种策略经 `TimeScale` 归一化重算 `TimeLeft` / `TimeLeftFrac` / `OriginalTimeLeft`。
3. **负重单点收口与零漂移同步（ADR-0003）**：单点接管 `ItemWeightRules.GetActualWeight(4参)`（修正多次品合并被封顶 1 份重及热关后存量超限堆塌缩为 1 件重，启用时统一乘 `WeightRatio`，停用时对存量堆/合并多次品保持 `1.0f` 真实原重），通过容器负重钩子实时重算同步角色 `BagComponent` 与储物家具 `BagStateComponent`，热调时派发 `Ac_Item_RefreshAllBagViews` 刷 UI。
4. **WebView 拆分弹窗与主线程拆堆（ADR-0004）**：向 `BackpackUI` 拼接注入内嵌脚本 `itemstack.split.js` + `itemstack.split.modal.js`（`window.__ITEMSTACK__`），前端负责悬停追踪、中键拦截与暗色弹窗，C# 主线程 `SplitUiBridge` 轮询键盘热键与 `poll()` 指令队列并托管 `WebUILayer.SetKeyboardEnabled` + `HotKey_SetTextInputActive` + `SetKeyboardMoveBlock` 焦点守卫，`SplitService` 统一走 `TryFindStackSplitPos` + 22 参 `AddItem`（`ownStack: true` + `_suppressAutoStackForSplit` 双保险防回吸）+ `DecreaseItemCount`/`SetUseTimes` 原生构造拆堆。

### 2.2 Harmony 钩子清单（37 个唯一靶点 / 39 处挂载）

| 模块 | 靶点（`类型.方法(参)`） | 时机 | 作用 |
|---|---|---|---|
| `StackTableManager` | `ItemManager.StartBattle(1)`、`ItemManager.AddItem(22)` | Prefix | 进档全表刷写/还原 `Config_Item.StackLimit`，创建物品兜底与 5 秒自愈 |
| `WeightHooks` | `ItemWeightRules.GetActualWeight(4)` | Prefix | 多次品线性算重 + 全量应用 `WeightRatio` |
| `WeightHooks` | `ItemManager.UpdateOwnerBagWeight(4)`、`RemoveItemFromOwnerCache(3)`、`DetachItemFromOwnerCaches(2)`、`StartBattle(1)` | Prefix/Postfix/Finalizer | 精确同步 `BagComponent` / `BagStateComponent` 负重缓存，消除增量路径漂移 |
| `StackMergeHooks` | `ItemManager.TryAddItemToBag(20)`、`FindStackableItem(7)`、`TryQuickMoveItem(5)`、`ExecuteMoveBag(6)` | Prefix/Finalizer | 接管拾取/入包/快捷转移/整包转移合堆，按 `CanMergeProps`（含动物/蛋性状与状态一致判定）与 `ShelfLifeMath` 合并并按 `GetActualWeight` 计转移预算 |
| `FurnitureQuickMove` | `ItemManager.OnQuickMoveItem(3)` | Prefix | 10 类功能家具右键放入/取出单次品移 1 个、多次品移 1 整份（零头整件移走，烹饪/压制调味保持原版移 1 次，普通储物箱/无人机站/垃圾桶仍整堆转移） |
| `TradeQuickMove` | `Reducer_Web_TradeUI.ClickItemCore(4)` / `RA_Reset(2)` / `BackToRoster(1)` / `RA_Close(2)` / `RA_ClearUI(2)` | Prefix/Postfix/Finalizer | 无人机交易界面右键单次移 1 个或 1 整份（连点自动叠在货舱同一格，取消/重置/关闭自动回收临时拆件） |
| `AidDepotQuickMove` | `AidPlatformManager.TryDepotList(2)` | Prefix/Finalizer | 求援站右键单次上架 1 个或 1 整份（上架失败无损合回源堆） |
| `StackDragSortHooks` | `ItemManager.FindMergeTarget(3)`、`TryMergeIntoOwner(2)`、`ExecuteSmartDrop(1)`、`ExecuteSwap(2)`、`MergeStacksForHub(1)` | Prefix/Finalizer | 拖拽合并 `CountStack` 与超额 `UseTimesMerge`、无人机中控台逻辑整理 |
| `StackDragSortHooks` | 9 处整理：`Reducer_Web_BackpackUI.Trigger_RA_Sort(1)`、`Cooking.Trigger_RA_SortBag(1)`、`ToolTable/Compressor/Shredder/DroneHub/GreenhouseBuild/HusbandryUpgrade/TradeUI.Trigger_RA_Sort(1)` | Prefix | 在 Redux 消费快照排格前于逻辑层完成合堆并 `SyncSingleBag`（交易页排除已放入无人机的 `GiveJson` 物品并刷新交易视图） |
| `ConsumerSafetyHooks` | `ItemManager.TryPreSplitForCooking(2)`、`WouldSplitForCooking(1)`、`UndoSplit(2)`、`ExecuteSmartDrop(1)`、`CookingQuickMoveCore(4)`、`Furniture.SettleCookingResult(2)`、`SettleHotPotResult(1)` | Prefix/Postfix/Finalizer | 堆叠食材上灶自动预拆 1 件与退回撤销，附旧档上灶堆叠结算兜底 |
| `ConsumerSafetyHooks` | `Furniture.CollectBartendStock(0)`、`CostBartendIngredients(1)`、`ItemManager.ConsumeUseTimesByConfigId(3)` | Prefix/Postfix | 单次堆叠调酒按总件数计库存并精确扣件、不留僵尸堆 |
| `ConsumerSafetyHooks` | `Furniture.OnCompressorStart(0)`、`ItemManager.ForceRemoveItem(1)` | Prefix/Finalizer | 压缩机遇 `ItemCount > 1` 逐件扣减，不毁整堆换 1 份产出 |
| `ConsumerSafetyHooks` | `Furniture.TryFinishBrew(0)`、`ItemManager.ResolveConsumeReturnItems(3)` | Prefix/Postfix/Finalizer | 酿酒按实际消耗份数/合并瓶数等倍返还空瓶 |
| `ConsumerSafetyHooks` / `TradeValueNativeHook` | `ItemManager.UseItem(3)`、`TradeValueUses.Effective(4)`（原生 `INativeDetour`） | Prefix/Finalizer/NativeDetour | 保护永久道具(`UseTimes=-1`)使用不误扣；以原生 Detour 精确透传 x64 按值参数 `Nullable<float>`（规避 Il2CppInterop Harmony 崩溃）并将合并多次品 `MaxUseTimes` 归一化回单件配置次数 |
| `HusbandrySafetyHooks` | `Furniture.PutHusbandryItem(5)`、`PutAquariumFish(2)`、`TryRatCageMouseAdd(1)`、`ItemManager.CostItem(4)`、`Furniture.IsHusbandryIntact(1)`、`IsIntactLiveMouse(1)`、`Reducer_Web_Husbandry.IsIntactLive(1)`、`Reducer_Web_RatCage.IsIntactLiveMouse(2)`、`IsIntactLiveMouseById(2)`、`ItemManager.TryExpireHusbandryAnimal(3)` | Prefix/Postfix/Finalizer | 多次合并活体入笼/鱼缸/鼠笼原地扣 1 整只次数、剩余满 1 只即允许放入、过期变尸体保留实际总次数 |

> 说明：`ItemManager.StartBattle(1)` 由 `StackTableManager` 与 `WeightHooks` 共挂；`ItemManager.ExecuteSmartDrop(1)` 由 `StackDragSortHooks` 与 `ConsumerSafetyHooks` 共挂；饲料机经基线反汇编确认原生等比结算安全，无需打补丁。

## 3. 代码结构

| 文件 | 职责 |
|---|---|
| `ItemStackPlugin.cs` | 入口：GUID、绑定配置、安装 5 组 Harmony 钩子、挂载 Ticker、启动 `WelcomeTip` |
| `ItemStackConfig.cs` | 11 个 BepInEx 配置项绑定、范围/下拉校验、双快捷键冲突退让与线程安全快照 |
| `StackSettings.cs` | 不可变配置快照值类型与 `PerishableLifeRule` 枚举（纯 C#，可离线单测） |
| `StackEligibility.cs` | 单源物品准入分类（`Excluded` / `CountStack` / `UseTimesMerge`）与 4800g 上限公式（纯 C#） |
| `ShelfLifeMath.cs` | 4 种易腐品保质期策略与 `TimeScale` 归一化重算数学核心（纯 C#） |
| `WeightMath.cs` | 多次品线性算重与 `WeightRatio` 放缩纯算法（纯 C#） |
| `SplitMath.cs` | 拆数量 / 拆次数合法性与双方 `MaxUseTimes` 规划纯算法（纯 C#） |
| `QuickMoveMath.cs` | 多次品单份次数解析与整份右键移动规划纯算法（纯 C#） |
| `HotkeyBinding.cs` | 组合键规范化、合法性校验（禁左/右键）与冲突判定纯算法（纯 C#） |
| `AnimalStateMatch.cs` | 动物/蛋按性状/生病/成长/品种归并键、整只满次与入笼扣减规划纯算法（纯 C#） |
| `StackTableManager.cs` | `Config_Item.StackLimit` 刷写、原值缓存、还原与 `StartBattle`/`AddItem` 钩子 |
| `WeightHooks.cs` | `GetActualWeight` 接管、`BagComponent`/`BagStateComponent` 负重同步与热更全容器刷新 |
| `StackMergeHelper.cs` | 保护容器判定、属性兼容校验 `CanMergeProps`、动物状态比对、保质期写回、逻辑层全容器整理 `ConsolidateOwner` |
| `StackMergeOps.cs` | 数量/次数转移原语、负重预算二分裁剪、跨容器门控与光标命中工具 |
| `StackMergeHooks.cs` | 入包 `TryAddItemToBag`、`FindStackableItem`、快捷转移 `TryQuickMoveItem`、整包转移 `ExecuteMoveBag` 补丁 |
| `FurnitureQuickMove.cs` | 10 类功能家具右键移 1 个/1 整份（自动同步容器 `TimeScale` 与包装） |
| `TradeQuickMove.cs` | 无人机交易界面右键按 1 个/1 整份移物、货舱同类自动合堆与取消回收 |
| `AidDepotQuickMove.cs` | 求援站右键按 1 个/1 整份上架与共用单份拆堆工具 |
| `StackDragSortHooks.cs` | 拖拽合并 `FindMergeTarget`/`TryMergeIntoOwner`/`ExecuteSmartDrop`/`ExecuteSwap`、中控台与 8 处整理补丁 |
| `ConsumerSafetyHooks.cs` | 烹饪/火锅、调酒、压缩机、酿酒返瓶、永久道具防误扣 5 处消费安全补丁并安装交易定价原生钩子 |
| `TradeValueNativeHook.cs` | 以 `INativeDetour` 原生挂钩 `TradeValueUses.Effective(4)`，规避 `Nullable<float>` 按值传参崩溃并修复合并多次品交易折价 |
| `HusbandrySafetyHooks.cs` | 多次合并活体入笼/鱼缸/鼠笼原地扣 1 整只、完整度放行与过期变尸体保次数补丁 |
| `SplitService.cs` | 主线程拆分执行器：`TryFindStackSplitPos` + 22 参 `AddItem`（`ownStack: true` + 防回吸）+ 源件扣减、家具页弹窗数据构建与全视图刷新 |
| `SplitUiBridge.cs` | WebView 脚本拼接注入、全带背包家具页检测、C# 快捷键轮询、焦点守卫看门狗与 `poll()` 主线程队列消费 |
| `ItemStackTicker.cs` | 挂载 `DontDestroyOnLoad` MonoBehaviour，主线程消费配置热更脏标记与驱动 `SplitUiBridge.Tick` |
| `ItemStackTrace.cs` | UTF-8 无 BOM 自证追踪写入 `BepInEx\ItemStack_trace.txt` |
| `itemstack.split.js` | 内嵌前端核心脚本：背包 iframe 绑定、悬停识别、中键捕获与 `poll()` 协议 |
| `itemstack.split.modal.js` | 内嵌前端弹窗脚本：暗色拆分数量弹窗样式、DOM 渲染与键盘交互 |
| `modcenter.json` | 内嵌 ModCenter 清单（`mcSpec 3`，UTF-8 无 BOM） |
| `ModShared\WelcomeTip.cs` | 共享源码（编译进本 dll）：进档欢迎气泡 |
| `..\SurvivalLog.ItemStack.Tests\` | 纯 C# 离线单元测试工程（覆盖 `StackEligibility` / `ShelfLifeMath` / `WeightMath` / `SplitMath` / `StackSettings`，168 项用例） |

## 4. 配置项（`com.local.survivallog.itemstack.cfg`）

所有配置项均支持在游戏内「MOD 管理中心 → 物品堆叠」实时修改（`badge: "now"`），下一帧主线程生效：

| 节.键 | 默认 | 范围 / 可选值 | 说明 |
|---|---|---|---|
| `General.Enabled` | `true` | `true` / `false` | 总开关；关闭后立即还原已改写的 `StackLimit`、恢复原版负重并停用合并与拆分 |
| `Stack.MaxStackCount` | `99` | `1 ~ 999` | 单堆最大数量上限；多次品开启时等效次数上限按 `MaxStackCount × 单件默认次数` 封顶 |
| `Stack.RemoveWeightCap` | `true` | `true` / `false` | 取消 4800g 单堆限重；关闭后重物上限按 `floor(4800 / 单件重)` 收紧（不低于原版上限） |
| `Stack.WeightRatio` | `1.0` | `0.0 ~ 4.0` | 负重比例（`1.0` 原重、`0.5` 减半、`0.0` 零负重），改完即时重算所有已加载容器并刷 UI |
| `Advanced.AllowMultiUseMerge` | `false` | `true` / `false` | 允许合并多次使用物品（累加 `UseTimes` 并抬高 `MaxUseTimes`，不叠件数） |
| `Advanced.AllowPerishableStack` | `false` | `true` / `false` | 允许合并有保质期的易腐品（关闭时易腐品按官方规则） |
| `Advanced.PerishableLifeRule` | `加权平均` | `加权平均` / `取最短` / `取最长` / `相差1天内合并` | 易腐品合并后的保质期策略（仅在 `AllowPerishableStack = true` 时于面板显示） |
| `Advanced.AllowAnimalStateMerge` | `false` | `true` / `false` | 允许合并不同寿命/血统但性状与状态一致的养殖动物与蛋（仍受易腐品与多次使用物品开关制约） |
| `Advanced.AnimalLifeRule` | `加权平均` | `加权平均` / `取最短` / `取最长` | 养殖动物合并后的养殖寿命天数计算策略（仅在 `AllowAnimalStateMerge = true` 时于面板显示） |
| `Split.SplitOneKey` | `Mouse2` | 任意合法单键 / 组合键 / `Mouse2`–`Mouse4` / `None` | 点一次拆 1 个/次的快捷键（支持 ModCenter `hotkey` 录制控件；与弹窗键重复时自动退让为 `None`） |
| `Split.SplitPopupKey` | `K` | 任意合法单键 / 组合键 / `Mouse2`–`Mouse4` / `None` | 弹出拆分数量选择框的快捷键（支持 ModCenter `hotkey` 录制控件；冲突时弹窗优先；多次品弹窗标题显示折合份数） |

## 5. 硬边界与已知限制

- **永久排除不改表**：`Category <= 0`、`UseTimes < 0`（无限使用）、书籍(3)、电器(4)、工具(6)、宠物(7)、机器人模块(17)、剧情品(18)、任务品(22)、整块可切食材（`CutProductId > 0`）；实例级另排 `IsInfiniteUse`、`InstanceWeight > 0`、任务品与 `InstanceVD`/`InstanceEffectEnd`/`NoPackage`/`InstanceBurnValue` 不一致物品。
- **保护容器静音**：交易界面（`WebUI_TradeUI` 活跃）下禁用拖拽/转移合堆，保留 `phase == "trade"` 下的左栏/中栏拆堆与左栏一键整理合堆（严格排除已拖入无人机的 `GiveJson` 物品、拆/合后派发 `Ac_TradeUI_RefreshBag` 刷新，入包 `TryAddItemToBag`/`FindStackableItem` 仍对非保护容器执行 `CanMergeProps` + `ShelfLifeMath` 校验，并保留多次品交易防折价修复）；工作台虚拟抽屉（`IsSyntheticBagOwner`）与禁合灶台（`IsNoMergeCookingBench`）不执行本 mod 合并与拆分。
- **无损停用与卸载**：不写存档文件、不手工克隆 `ItemData`；热关总开关时存量超限堆不强拆，下次读档或删除 dll 后由官方 `BeginStackSplitOnLoad` 自动拆开落箱；多次品合并后的 `UseTimes`/`MaxUseTimes` 原生持久化，卸载后照常用完不丢次数。
- **不针对兄弟 mod 绕行**：不向 `CookQueue` / `CraftQueue` 做特判绕行。
- **异常降级**：全部 Harmony 钩子与 Ticker/WebView 逻辑均外包 `try/catch`，异常静默回退原版并按阶段仅告警一次。
- **自证文件 `BepInEx\ItemStack_trace.txt`**：记录启动参数摘要、5 组钩子挂载、WebView 脚本注入、每次进档全表刷写耗时、负重同步、配置热更、兜底/自愈与焦点守卫兜底事件。

## 6. 迭代维护清单

- 改挂钩点或 `Config_Item` 字段依赖 → 同步 `suite/tools/gamekb/moddeps.json` 的 `ItemStack` 条目与本文 §2、§3。
- 改配置项或面板结构 → 同步 `ItemStackConfig.cs`、`modcenter.json` 与本文 §4。
- 改纯规则公式 → 同步更新 `SurvivalLog.ItemStack.Tests` 并跑通全量离线单测。
- 游戏更新后执行 `node suite/tools/gamekb/modcompat_check.js gamekb/<版本>`，确认 `ItemStack` 段零红灯、零警告。
- 每次发版在本目录 `CHANGELOG.md` 补齐对应版本节。

## 7. 防盗署名气泡（套件统一）

- `Load()` 末尾调用 `SurvivalLog.ModShared.WelcomeTip.Install(Log)`（共享源 `ModShared/WelcomeTip.cs`，csproj 已链入）。
- 行为：进档后主角头顶显示欢迎文字（约 3 秒），每次进档一次，回主菜单再进再弹；靠 `GameObject.Find("SurvivalLog.WelcomeTip")` 全套件去重，无 cfg 开关。
- 文案单源 `WelcomeTip.Text`（作者 Night · 抖音号 166660371）；改文案后全部套件 mod 需重编。
