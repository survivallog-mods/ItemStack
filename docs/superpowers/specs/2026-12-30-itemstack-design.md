# 物品堆叠 ItemStack — 设计文档

> 版本：2026-12-30 v1（初稿）→ 2026-12-30 v1.1（并入独立 Builder-Check 7 项二进制复核修订：补入主入包口 `TryAddItemToBag` 与 `TryMergeIntoOwner` 真实靶点；`SplitService` 改走 `TryFindStackSplitPos` + 21 参 `AddItem` 规避原生 `SplitItem` 的 `skipBagPos/noPackage` 污染与 `TrySplitStackTo` 同容器误判超重；撤除饲料机误判补丁，烹饪/火锅改扩 `TryPreSplitForCooking` 上灶预拆 1 件，补齐调酒库存 `CollectBartendStock`、多次品交易防折价 `TradeValueUses.Effective` 与酿酒多次品返瓶；更正负重缓存组件为 `BagComponent` + `BagStateComponent` 并补 `ExecuteMoveBag` 负重累加修复；整理合并前移至 `Trigger_RA_Sort` 派发边界并覆盖全部 8 个非交易整理入口、改用真实事件 `3002/3005`；表级准入补排 `row.UseTimes < 0` 与 `Category <= 0`；移除不可达前端闭包 Hook）
> 取证基线：gamekb `2026-12-25_27649819`（`GameAssembly.dll` buildid `27649819`，`runtime_assets_version: 1.2.25264`）；官方 Mod 手册本地目录 `E:\SteamLibrary\steamapps\common\Survival Log\Mods\_Guide\`。RVA、字段偏移与调用点均来自该基线的 `dump.cs` / `script.json` / Capstone 反汇编与 E8/E9 调用点扫描；前端取证来自同基线 `webui/webui-bag.js` 与 `webui/UI/BackpackUI/BackpackUI.html`。
> 状态：**待作者批准**（已完成独立 Builder-Check 复核并修订完毕；获作者明确批准后进入 `superpowers:writing-plans`，批准前不写业务代码、不建工程脚手架）。
> 关联决策：
> - [ADR-0001：堆叠上限直写物品表并复用原生合并管线](../adr/0001-table-write-stacklimit-and-native-pipeline.md)
> - [ADR-0002：多次使用品累加次数与易腐品保质期策略合并](../adr/0002-usetimes-accumulation-and-perishable-life-merge.md)
> - [ADR-0003：负重比例与多次品线性重算单点收口于 GetActualWeight 并同步容器缓存](../adr/0003-central-weight-ratio-with-owner-recalc.md)
> - [ADR-0004：拆分交互采用 WebView 内嵌弹窗与主线程原生构造拆堆](../adr/0004-webview-split-modal-with-main-thread-drain.md)
> 标注口径：**【作者要求】** = 作者原话或直接拍板；**【实现裁定】** = 助手在合理范围内补齐的方案，作者可在批准前调整。

---

## 1. 意图

官方创意工坊接口（`rules.stack`）仅开放 87 件可改白名单物品、硬限制单堆总重 ≤ 4800g、无法合并多次使用物品与易腐品、且背包内没有手动拆堆手段。历史遗留的 `suite/SurvivalLog.StackLimit999` 长期失修、遗留问题多，已按作者要求删除。

本 mod（`ItemStack`）从零全新设计并作为主套件顶层独立 mod 接入 ModCenter，解决四件事：

1. 放开常规单次无保质期物品的堆叠范围，默认上限 99、默认取消 4800g 单堆限重（均可配置）。
2. 为多次使用品与易腐品提供独立开关（默认关）：多次品走累加使用次数合并，易腐品按可配置保质期算法（默认加权平均）合并。
3. 提供精准、不漂移的负重体系：默认 `单件原重 × 等效数量`（同步修正原版多次品合并后被封顶为 1 份重的缺陷），并支持配置负重比例。
4. 提供两个与官方功能零冲突的背包拆分快捷键（一点拆 1 个 + 弹窗自选拆分数量），并补齐原版在放开堆叠与多次品合并后的下游消费/交易安全补丁。

---

## 2. 目标 / 非目标 / 反目标

**目标**

- **默认范围放开**【作者要求】：不局限官方 87 件白名单，默认放开全部单次、无保质期、非独特状态的常规物品（含其他 mod 新增的同类物品）；永久排除无效占位行（`Category <= 0`）、无限使用品（`UseTimes < 0`）、书籍、电器、工具、宠物、机器人模块、剧情/任务品、带独立实例重量品、整块可切割品。
- **数量上限与 4800g 开关**【作者要求】：数量上限默认 `99`（可配置）；取消 4800g 单堆限重开关默认 `开启`（关闭时恢复 `floor(4800 / 单件重)` 上限）。
- **负重比例与多次品负重准确**【作者要求】：默认 `原物品负重 × 等效数量`；支持配置负重比例（默认 `1.0`），全路径无漂移。
- **多次使用品合并开关**【作者要求】：默认 `关闭`；开启后通过累加 `UseTimes`（同步抬高 `MaxUseTimes`）合并，不叠加 `ItemCount`，天然兼容存档、卸载，且交易不折价、酿酒正常返还空瓶。
- **易腐品合并开关与保质期规则**【作者要求】：默认 `关闭`；开启后允许按可配置策略合并，默认 `加权平均`（另提供 `取最短`、`取最长`、`仅相差 1 天内加权平均`）。
- **双拆分快捷键**【作者要求】：两个不与官方快捷键冲突的拆分入口——一个点一次拆 1 个，一个弹窗选择拆分数量；均支持在 ModCenter 改键。
- **下游操作安全**：放开单次食材或开启易腐品/多次品开关后，烹饪、火锅、调酒、压缩机、酿酒与交易定价均不吞材料、不刷数值、不白亏价钱。
- **主套件独立规范**：顶层独立目录 `ItemStack/`，接入 ModCenter（`mcSpec 3`），带 `WelcomeTip` 与自证追踪日志。

**非目标**

- **不兼容/不绕过自研兄弟 mod 缺陷**【作者要求】：不针对 `CraftQueue` / `CookQueue` 做特殊绕行，若后续联调发现问题由对应兄弟 mod 自行适配。
- **不改物品占格尺寸或容器容量**：占格归 `ItemOneCell`，容器尺寸/负重上限归柜子系 mod。
- **不接管交易界面（TradeUI）与工作台虚拟抽屉的合并/拆分**：这两处保持官方操作行为（仅修复多次品合并后的交易计价基准 `TradeValueUses.Effective`）。
- **不提供逐物品 ID 黑白名单编辑器**：首版以分类 + 属性规则 + 开关控制，避免配置面膨胀【实现裁定】。

**反目标**

- **绝不直接改写存档文件或手工克隆 `ItemData` 字段**：一切新建实例必须经原版 `ItemManager.AddItem`（21 参长重载）构造，一切删减经官方 `DecreaseItemCount` / `RemoveItem` / `SetUseTimes` 完成，禁止留下 `ItemCount == 0` 僵尸条目。
- **绝不挂 `Config_Item.get_StackLimit` getter**：该 getter 在逻辑层被广泛内联，且启动期全表扫描会被污染导致异常。
- **绝不在 WebView 回调线程或 `WebUIVm.HandleCallback` 内直接修改游戏物品数据**：一切前端指令经队列回到 Unity 主线程串行消费。
- **绝不在背包拆分后导致总负重突增卡超重、同容器拆分误报超重或越用越飘**。

---

## 3. 游戏机制取证（基线 `2026-12-25_27649819`）

### 3.1 配置表与实例数据结构

| 事实 | 出处（`dump.cs` / 反汇编） |
|---|---|
| `Config_Item` 关键字段偏移：`ID` (`0x10`), `StackLimit` (`0x5C`), `Category` (`0x60`), `SubCategory` (`0x64`), `CanCook` (`0x68`), `weight` (`0x84`), `Life` (`0x88`), `UseTimes` (`0x98`), `CanBrew` (`0x138`), `CutProductId` (`0x13C`), `KeepWeightOnUse` (`0x144`) | `dump.cs` `Config_Item` (TypeDefIndex 407) |
| 24 个 `ItemCategory`（0–23）：`0 None, 1 Food, 2 Drug, 3 Books, 4 ElectricalAppliances, 5 DailyNecessities, 6 Tool, 7 Pet, 8 Pack, 9 Material, 10 Seed, 11 Fertilizer, 12 Trap, 13 Fuel, 14 BagFurniture, 15 Flower, 16 Throwable, 17 RobotModule, 18 StoryItem, 19 Collectible, 20 Record, 21 Renovation, 22 TaskItem, 23 Feed` | `dump.cs` `ItemCategory` (TypeDefIndex 659) |
| `ItemData.get_IsInfiniteUse` (`0x36BCBF0`) 判定 `UseTimes == -1`，对应配置表 `Config_Item.UseTimes < 0` | 反汇编；`dump.cs` `ItemData` |
| `ItemData` 关键字段偏移：`_ownerId` (`0x30`), `Locked` (`0x38`), `ItemConfigId` (`0x3C`), `ItemCount` (`0x40`), `StartTime` (`0x44`), `TimeLeft` (`0x48`), `UseTimes` (`0x5C`), `MaxUseTimes` (`0x60`), `TimeScale` (`0x64`), `OriginalTimeLeft` (`0x68`), `TimeLeftFrac` (`0x6C`), `InstanceVD` (`0x78`), `InstanceEffectEnd` (`0x80`), `InstanceBurnValue` (`0x88`), `InstanceWeight` (`0x8C`), `AnimalState` (`0x90`), `Polluted` (`0x94`), `Soaked` (`0x95`), `IsMapPreset` (`0x96`), `NoPackage` (`0x97`) | `dump.cs` `ItemData` (TypeDefIndex 9589) |
| **存档原生支持 `UseTimes` 与 `MaxUseTimes`**：`ItemSave` 同时持久化 `UseTimes` (`0x28`) 与 `MaxUseTimes` (`0x48`)；`ItemManager.AddItem` (`0x364FA40`, 尾部 `0x3650535..0x365055D`) 读档还原两者且**不做上限裁剪**；`ItemValueDisplayHelper.GetEffectiveMaxUseTimes` (`0x36BCF30`) 返回 `item.MaxUseTimes > 0 ? item.MaxUseTimes : cfg.UseTimes` | `dump.cs` `ItemSave`；反汇编 |
| **卸载后官方自动拆堆保护**：`ItemManager.BeginStackSplitOnLoad` (`0x3652C30`) 与 `ReplayStackSplitRemainders` (`0x3681700`) 在读档时发现 `ItemCount > cfg.StackLimit` 自动拆回原容器，放不下的落原容器旁纸箱，不丢物；`UseTimes` 合并件卸载后按实际 `UseTimes/MaxUseTimes` 照常用至耗尽，不坏档 | 官方手册 §12.3；反汇编 |
| **`TimeLeft` / `StartTime` 单位为游戏小时**：`TryMergeIntoOwner`（及被内联的 `ApplyMerge` `0x36515C8`）调 `GameTimeManager.GetTotalSeconds()` 后除以 `3600.0f`（`float=3600.0`），归一化剩余小时 `effRem = (StartTime + TimeLeft + TimeLeftFrac - nowHours) * TimeScale` | 反汇编 `0x365159C..0x36516B1` |

### 3.2 堆叠、合并与拆分管线（含 Builder-Check 复核修正）

| 事实 | 出处 |
|---|---|
| `ModLimits.StackLimitFor(int unitWeight)` (`0x3B61B40`) 仅被官方数据 mod 接口 `ModSetItemStackLimit` (`0x2D7F5A0`) 调用，公式 `Max(1, Min(99, 4800 / unitWeight))`；运行时逻辑统一直读 `Config_Item.StackLimit` (`[cfg+0x5C]`) | 反汇编 |
| 进档与兜底时点：`ItemManager.StartBattle(GameSaveData)` 先于 `LoadItemsFromSave`，地面物品与引导家具物品早于 `StartBattle` 经 `AddItem`（21 参）创建；兄弟 mod 新增物品行直接写 `_Config_Item_Dict` | `ItemOneCell` ADR-0001；调用点扫描 |
| **主入包入口 `ItemManager.TryAddItemToBag`** (`0x368D4A0`, 20 参)：拾取/奖励/买物/制造均经此入口。原版（`0x368DB50..0x368DBE2`）直接调 `FindStackableItem(..., extraPredicate: null)` → `IncreaseItemCount`，随后**直接覆写 `dst.StartTime = startTime; dst.TimeLeft = timeLeft`**，既不检 `InstanceVD`/`InstanceWeight`/`NoPackage`/`Within1Day`，也会直接冲掉原堆保质期。**必须接管** | Builder-Check 反汇编复核 |
| **`FindStackableItem`** (`0x36673D0`) 无 `src` 实例参数（仅 7 参：`ownerId, itemConfigId, extraPredicate, polluted, isMapPreset, animalState, soaked`），检查 `ItemConfigId`、`ItemCount < StackLimit`、`Polluted`、`Soaked`、`IsMapPreset`、`AnimalState`、`!Locked` 与 `extraPredicate` | 反汇编 `0x366756E..0x36675A8` |
| **转移与内联合并**：`TryQuickMoveItem` (`0x3693E00`) 与 `ExecuteMoveBag` (`0x36626A0`) 在原生循环内连续执行 `FindStackableItem` → `IncreaseItemCount` → 发 DTO (`AddOrNotifyItem=3002`) → `DecreaseItemCount` → 销毁回池 `src`；且 `ExecuteMoveBag` 在循环内自行累加 `xmm9 += xfer * cfg.weight`（绕过 `GetActualWeight`）。`ApplyMerge` (`0x3651540`) 全二进制 0 调用（逻辑已完全内联进 `TryMergeIntoOwner` `0x36912D0`） | Builder-Check 反汇编复核 |
| **拖拽落点合并**：`Reducer_Web_BackpackUI.RA_DragItem` (`0x3E85F40`) → `BagDropRouter.Execute` (`0x3E606E0`) → `ItemManager.ExecuteSmartDrop` (`0x3664190`) / `ExecuteSwap` (`0x3665180`)。原版这两处**只调 `TryMergeIntoOwner`（仅管 `UseTimes`）**，对 `ItemCount` 堆叠物执行互换而不合并 | 反汇编调用图 |
| **整理入口与 Redux 快照**：逻辑层同步 Redux 使用 `EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.AddOrNotifyItem=3002 / DelItem=3005)` 与 `ItemManager.SyncSingleBag`（不存在 `NotifyUpsert`/`NotifyRemoved`）。非交易整理入口共 8 个 Redux Reducer（`BackpackUI.RA_Sort`、`Cooking.RA_SortBag`、`ToolTable.RA_Sort`、`Compressor.RA_Sort`、`Shredder.RA_Sort`、`DroneHub.RA_Sort`、`GreenhouseBuild.RA_Sort`、`HusbandryUpgrade.RA_Sort`），均在 `Trigger_RA_Sort*` 派发后直接对入参快照 `ItemDataList` 排格，故整理合堆必须在 `Trigger_RA_Sort*`（进入 Reducer 快照消费之前）于逻辑层完成并刷新状态；此外无人机中控台逻辑整理走 `SortContainerForHub` → `MergeStacksForHub` | Builder-Check 复核；`dump.cs` |
| **原生拆分接口局限**：① `ItemManager.SplitItem` (`0x368A770`) 为灶台预拆设计，硬编码 `bagPos = src.BagPos`、`skipBagPos = true`（叠在源格不寻空位）、`noPackage = true`（丢空瓶且破坏合堆一致）、丢弃 `TimeLeftFrac`/`OriginalTimeLeft`；② `ItemManager.TrySplitStackTo` (`0x36953A0`) 的超重检查未排除 `fromOwnerId == toOwnerId` 且硬编码 `count * cfg.weight`，近满负重同容器拆堆必误报超重。相反，原生 `TryFindStackSplitPos` + 21 参 `AddItem` + `DecreaseItemCount`/`SetUseTimes` 无上述缺陷 | Builder-Check 反汇编复核 |
| **保护容器判断**：`ItemManager.IsSyntheticBagOwner` (`0x3671AB0`) 识别工作台等虚拟抽屉；`ItemManager.IsNoMergeCookingBench` (`0x36705E0`) 识别灶台备料槽；`State_Web_TradeUI` 活跃态识别交易界面 | `dump.cs`；反汇编 |

### 3.3 负重体系（含 Builder-Check 复核修正）

| 事实 | 出处 |
|---|---|
| `ItemWeightRules.GetActualWeight(Config_Item config, int itemCount, int useTimes, int instanceWeight)` (`0x3D88750`) 是全游戏唯一单件/单堆重量计算入口（26 处调用点共用）。对 `StackLimit <= 1 && CutProductId == 0` 的普通多次品，当 `useTimes >= cfg.UseTimes` 时原版直接返回 `1 * cfg.weight`（封顶 1 份重） | 反汇编 `0x3D88750`；调用点扫描 |
| **负重缓存真实组件**（修正 v1 错误）：`UpdateOwnerBagWeight` (`0x3696BC0`) 维护两类缓存——**主角背包负重与超重 Buff** 归 **`BagComponent`**（`BagWeight` `0x40`）；**家中储物容器负重与视觉状态** 归 **`BagStateComponent`**（`CurrentWeight` `0x48`）；**`ItemDetailsComponent`** 仅为主角分类统计字典（`ItemCategoryWeight`/`ItemSubCategoryWeight`），无容器总重字段；UI 负重条读 Redux `State_Extensions_Item.GetWeight`，热调比例需发 `Ac_Item_RefreshAllBagViews` 刷界面 | Builder-Check 复核；`dump.cs` |
| **增量改负重旁路**：`SetItemCount`、`IncreaseItemCount`、`DecreaseItemCount`、`TakeOneFromStack`、`RemoveItem`、`ForceRemoveItem`、`CostItem`、`TrySplitStackTo`、`ExecuteMoveBag` 均直接乘 `delta * cfg.weight`，绕过 `GetActualWeight`。但 `ItemManager.GetBagCurrentWeight` (`0x3668E40`) 与 `RecalcOwnerWeight` (`0x367DCA0`) 均实时遍历累加 `GetActualWeight` | 反汇编 |

### 3.4 下游消费者与交易审计（含 Builder-Check 复核修正）

| 消费者 | 关键方法 | 原版实证行为 | 本 mod 处置 |
|---|---|---|---|
| **烹饪 / 火锅** | `ItemManager.TryPreSplitForCooking` (`0x3693CA0`)、`SettleCookingResult`、`SettleHotPotResult` | `TryPreSplitForCooking` 原版只预拆 `UseTimes > 1`、不预拆 `ItemCount > 1`；若整堆上灶会导致预览/菜谱校验与只删 1 件结算错位，火锅会 N 倍刷饱腹 | **扩展 `TryPreSplitForCooking` 对 `ItemCount > 1` 同步上灶预拆 1 件**（留 `N-1` 在原容器），预览、校验与结算全链路对齐；并留防御兜底处理旧档已放上灶的堆叠物 |
| **调酒** | `Furniture.CollectBartendStock` (`0x32ED48A`)、`CostBartendIngredients`、`ConsumeUseTimesByConfigId` | `CollectBartendStock` 只累加 `item.UseTimes` 不乘 `ItemCount`（单次料堆 10 个只算 1 份，需求 ≥2 时置灰）；`ConsumeUseTimesByConfigId` 对单次堆叠扣 `UseTimes` 归 0 后只删 1 件留 `N-1` 僵尸 | **双处补丁**：`CollectBartendStock` 对单次堆叠按 `Max(1, useTimes) * ItemCount` 计库存；`ConsumeUseTimesByConfigId` 遇 `ItemCount > 1` 单次料直接 `DecreaseItemCount` |
| **压缩机** | `Furniture.BuildCompressInput` + `OnCompressorStart` | 产出不乘 `ItemCount`，启动却调 `ForceRemoveItem` 毁整堆换 1 份产出 | **补丁**：`OnCompressorStart` 对 `ItemCount > 1` 槽位改按每格消耗 1 件（`DecreaseItemCount`），余件留槽 |
| **酿酒** | `Furniture.TryFinishBrew` (`0x333A099`) | 产出与扣料均按堆叠数/次数结算，但 `ResolveConsumeReturnItems`（返还空瓶）无论 `ItemCount = N` 还是多次品合并 `UseTimes = N * cfg.UseTimes` 都只执行 1 次 | **补丁**：记录本次消耗的整瓶等效份数 `Max(ItemCount, Ceil(consumedUses / cfg.UseTimes))`，等倍返还空瓶/容器 |
| **多次品交易定价** | `TradeValueUses.Effective` (`0x2ECA400`) | 按 `useTimes / MaxUseTimes * cfg.UseTimes` 折算：5 瓶 `4/4` 合并成 `20/20` 去交易只算 1 瓶价，白亏 80% | **补丁**：当 `useTimes > cfg.UseTimes`（合并后的多次品）直接按实际 `useTimes` 折算，杜绝静默亏钱 |
| **饲料机** | `EvaluateFeedMill` + `OnFeedMillStart` + `TryFinishFeedMill` | **已复核原生安全**：`EvaluateFeedMill` 已按 `GetEffectiveRemainingUses * ItemCount` 算总饱腹，`TryFinishFeedMill` 按 `TotalSatiety / 5`（无上限）等比产出饲料，`ForceRemoveItem` 消耗整堆与产出严格对齐 | **无需补丁**（v1 误判已撤除，避免改扣 1 件反造无限刷饲料漏洞） |
| **染色 / 工作台 / 粉碎机 / 燃料 / 插瓶 / 播种 / 施肥 / 陷阱 / 拆包裹 / 袋装家具 / 炮塔弹药 / 求援订单** | 对应原生方法 | 均已按堆叠数等比结算或逐件/按需精确扣除 | **无需补丁** |

### 3.5 WebUI 与快捷键约束

| 事实 | 出处 |
|---|---|
| 官方 38 个 `HotKeyAction` 占用键位：`W A S D Q E R T F G H L Z X C V B N M Tab Space ` 0–9 F1–F3 , . Ctrl Shift Alt`；兄弟 mod 占用 `1–4 ~ F9 F11 Esc`。背包界面**完全空闲输入**：**鼠标中键 (`e.button === 1`)** 与字母 **`J / K / U / I / O / P / Y`** | `HotKeyBinding..cctor` (`0x3D38FB0`)；`BackpackUI.html:7783`；全仓库扫描 |
| Vuplex WebView 预制体默认 `KeyboardEnabled = 0`，iframe 无 DOM 焦点，前端 `keydown` 收不到常规按键且 `e.shiftKey/altKey/ctrlKey` 恒 `false`。原版 `Q`/`L` 由 C# 轮询按键通知前端读取悬停项；原版改名框通过 `WebUILayer.SetKeyboardEnabled(bool)` (`0x429D1C0`) + `EnumNotify_HotKey.HotKey_SetTextInputActive = 23008` (`HotKeyManager.OnSetTextInputActive`, `0x2DD0640`) 在输入时启用键盘并屏蔽热键 | `BackpackUI.html:5941-5946, 8251-8275`；`dump.cs` |
| 原版物品卡片已原生渲染 `x{count}`（`count > 1`）与 `{useTimes}/{useTimesMax}` 进度条（`useTimesMax > 1`）。常规 `allowSwap == true` 容器拖拽同类同尺寸物品时原生 `window.planBagDrop` 已显示绿色 `.valid` 框；`BackpackUI.html` 的 `planSmartDrop` 与 `webui-bag.js` 的 `canMergePreview` 均在未导出的局部闭包内，外部脚本不可直接 Hook | Builder-Check 复核；`BackpackUI.html:5179-5184, 7911-7946` |

---

## 4. 方案取舍（Approaches）

头脑风暴阶段对比三条路径，已由作者确认采用**方案 1**：

1. **方案 1（已选定）：原生配置表直写 + 精准补丁 + WebView 内嵌拆分弹窗**
   - `StartBattle` / `AddItem` 直写符合条件行的 `Config_Item.StackLimit`，复用原版角标/存档/卸载拆堆骨架；Harmony 精准接管入包/转移/拖拽/整理合并、多次品 `UseTimes` 累加、负重单点重算与 5 处下游/交易安全补丁；沿用 `CookQueue` / `CabinetEverywhere` 的 WebView JS 注入 + `drain()` 主线程消费实现悬停中键拆 1 与弹窗拆 N。
   - 详见 [ADR-0001](../adr/0001-table-write-stacklimit-and-native-pipeline.md) 至 [ADR-0004](../adr/0004-webview-split-modal-with-main-thread-drain.md)。
2. **备选 A（已否决）：不改 `Config_Item.StackLimit`，纯外挂接管合并与渲染**
   - 原版几十处逻辑与 UI 直接内联读取 `[cfg+0x5C]`，不改表连背包角标、拾取预判、工作台/求援按需扣除都要重写，脆弱且维护成本极高。
3. **备选 B（已否决）：核心与方案 1 相同，但拆分弹窗改用 Unity IMGUI/UGUI 绘制**
   - 背包渲染在 Vuplex WebView 内，C# 仍需注入 JS 才能获知悬停物品 ID；另叠 Unity 弹窗会导致画风割裂、高分屏缩放错位与键盘焦点竞争，徒增维护链路。

---

## 5. 详细设计

### 5.1 工程身份与配置表（`com.local.survivallog.itemstack.cfg`）

- 标识与目录【作者已确认】：顶层独立仓 `ItemStack/`，工程 `SurvivalLog.ItemStack\`，GUID `com.local.survivallog.itemstack`，插件名 `ItemStack`，ModCenter 显示名「物品堆叠」【实现裁定】。
- 配置项（全部通过 BepInEx `Config.Bind` 绑定并挂 `Config.SettingChanged` 置脏标记，在主线程下一帧平滑生效，不在后台线程碰 IL2CPP）：

| 节:键 | 类型 / 默认值 | 范围 / 可选值 | ModCenter `badge` | 作用与说明 |
|---|---|---|---|---|
| `General:Enabled` | `bool` / `true` | `true` / `false` | `now` | 总开关（ModCenter 启停位）。关闭时立即还原所有改写过的 `Config_Item.StackLimit`、停用合并/拆分/负重缩放并重算当前容器负重与刷新 UI；超限存量堆不强拆，下次读档由官方拆堆保护接管。 |
| `Stack:MaxStackCount` | `int` / `99` | `1 ~ 999`（步进 1）【实现裁定】 | `now` | 单堆最大数量上限（多次品开启时，合并后的等效次数上限亦按 `MaxStackCount × 单件默认次数` 封顶）。 |
| `Stack:RemoveWeightCap` | `bool` / `true` | `true` / `false` | `now` | 取消 4800g 单堆限重（默认开）。关闭时，单堆上限受 `Max(原上限, Min(MaxStackCount, floor(4800 / 单件原重)))` 约束；多次品等效上限同理受 4800g 约束。 |
| `Stack:WeightRatio` | `float` / `1.0` | `0.0 ~ 4.0`（步进 `0.1`）【实现裁定】 | `now` | 负重比例。默认 `1.0` = 原重 × 等效数量；`0.5` = 减半，`0.0` = 零负重；修改后立即重算全部已加载容器缓存负重并发 `Ac_Item_RefreshAllBagViews`。 |
| `Advanced:AllowMultiUseMerge` | `bool` / `false` | `true` / `false` | `now` | 允许合并多次使用物品（`cfg.UseTimes > 1`）。开启后合并改为累加 `UseTimes` 并同步抬高 `MaxUseTimes`，不叠加 `ItemCount`。 |
| `Advanced:AllowPerishableStack` | `bool` / `false` | `true` / `false` | `now` | 允许合并易腐品（`cfg.Life > 0`）。关闭时易腐品保持官方不堆叠/仅按原版规则处理。 |
| `Advanced:PerishableLifeRule` | `string` / `"WeightedAverage"` | `WeightedAverage`（加权平均）、`Shortest`（取最短）、`Longest`（取最长）、`Within1Day`（仅相差 ≤ 1 天才合，按加权平均）【实现裁定】 | `now` | 合并易腐品后的保质期计算规则；ModCenter 通过 `vis: {"key":"Advanced:AllowPerishableStack","value":true}` 条件显示。 |
| `Split:SplitOneKey` | `string` / `"Mouse2"` | `Mouse2`（鼠标中键）、`J`、`K`、`U`、`I`、`O`、`P`、`Y`、`None`【实现裁定】 | `now` | 点一次拆 1 个的快捷键。 |
| `Split:SplitPopupKey` | `string` / `"K"` | `K`、`Mouse2`、`J`、`U`、`I`、`O`、`P`、`Y`、`None`【实现裁定】 | `now` | 弹窗选择拆分数量的快捷键。若与 `SplitOneKey` 设为相同非 `None` 值，弹窗优先并记录一次性告警【实现裁定】。 |

### 5.2 物品准入与分类矩阵（单源判定 `StackEligibility`）

对任意 `Config_Item row`，按**严格优先级**判定其堆叠模式（结果枚举：`Excluded` / `CountStack` / `UseTimesMerge`）：

1. **永久安全排除（表级即返回 `Excluded`，永不改其 `StackLimit`）**：
   - `row == null` 或 `row.ID <= 0` 或 `row.StackLimit <= 0` 或 `row.Category <= 0`（过滤 `ItemCategory.None` 与非真实物品/结构占位行）；
   - `row.UseTimes < 0`（无限使用品，对应 `ItemData.IsInfiniteUse` 判定的 `-1`）；
   - `row.Category` 属于 `{ 3 Books, 4 ElectricalAppliances, 6 Tool, 7 Pet, 17 RobotModule, 18 StoryItem, 22 TaskItem }`；
   - `row.CutProductId > 0`（整块可切割食材，涉及切割产物与比例重量）；
   - 运行时实例级排除（合并前校验）：`item.IsInfiniteUse`、`item.InstanceWeight > 0`、`GiveAwayRules.IsTaskItem(item.ItemConfigId)`；以及双方 `InstanceBurnValue` / `NoPackage` / `InstanceVD` / `InstanceEffectEnd` 不一致时禁止混叠（带独立属性值的成品菜不会与不同品质/属性的菜混叠）。
2. **多次使用分支（`row.UseTimes > 1`）**：
   - 永不抬高 `row.StackLimit`（保持官方原值，通常为 `1`）；
   - 若 `row.Life > 0` 且 `!AllowPerishableStack` → 返回 `Excluded`（保持原版半瓶并一瓶，不突破 `cfg.UseTimes`）；
   - 若 `AllowMultiUseMerge == true`（且无保质期或 `AllowPerishableStack == true`）→ 返回 `UseTimesMerge`（走累加 `UseTimes` 管线）。
3. **单次易腐品门控（`row.UseTimes <= 1 && row.Life > 0`）**：
   - 若 `AllowPerishableStack == false` → 返回 `Excluded`（保持官方 `origStackLimit`）；
   - 若 `AllowPerishableStack == true` → 返回 `CountStack`。
4. **单次非易腐品（`row.UseTimes <= 1 && row.Life <= 0`）**：
   - 默认返回 `CountStack`（涵盖材料、单次食品/饮品、药品、日用品、包裹 `Pack`、种子、肥料、燃料、陷阱、袋装家具 `BagFurniture`、花卉、投掷物、收藏品、唱片、装修品、饲料等全部剩余常规品类）。

**上限计算公式**：
- 记 `orig = OrigStackLimit[row.ID]`，`w = row.weight`：
- 若 `RemoveWeightCap == true`：`cap = Max(orig, MaxStackCount)`；
- 若 `RemoveWeightCap == false`：`weightCap = (w > 0) ? Math.Max(1, 4800 / w) : MaxStackCount`，`cap = Max(orig, Min(MaxStackCount, weightCap))`。
- 对 `CountStack` 写入 `row.StackLimit = cap`；对 `UseTimesMerge` 保持 `row.StackLimit = orig`，运行时次数合并上限为：
  - `countCap = cap * row.UseTimes`；
  - 若 `RemoveWeightCap == false && w > 0`，再与 `Max(row.UseTimes, (int)Math.Floor(4800.0 / w * row.UseTimes))` 取较小值。

### 5.3 配置表改写与热更新生命周期（`StackTableManager`）

- 进程内保存 `Dictionary<int, int> _origStackLimits`（首次看到某 ID 时记录官方原值，幂等不覆盖）。
- **主入口**：`ItemManager.StartBattle(GameSaveData)` Harmony Prefix — 重读配置，若 `Enabled` 则全表应用 `StackEligibility`；若禁用且 `_origStackLimits` 非空则全表还原。
- **兜底入口**：`ItemManager.AddItem`（21 参长重载）Harmony Prefix — 处理进档前地面/引导物品及进档后兄弟 mod 晚写入的物品行；先刷新当前 `itemConfigId` 这一行，若距上次全表扫描超过 5 秒且发现未对齐则补一次全表扫描。
- **ModCenter 实时生效**：任一配置变更时置 `volatile bool _configDirty = true`，主线程 `Update` 首帧消费：重新刷写全表（含开关切关时还原不符合条件的旧行），同步重算已加载容器缓存负重并发 `Ac_Item_RefreshAllBagViews` 刷界面。

### 5.4 合并引擎（5 条触发路径与兼容性守卫）

#### 通用同堆兼容检查（`CanStackMerge`）
对任意「待合并源属性（可来自 `ItemData src` 或 `TryAddItemToBag` 参数包）」与目标 `ItemData dst` 必须同时满足：
- 非同一实例，同配置（`itemConfigId == dst.ItemConfigId`）；
- 容器安全：来源与目标均非 `IsSyntheticBagOwner`，非 `IsNoMergeCookingBench`，且当前非 `TradeUI` 活跃态；
- 状态一致：`Polluted`、`Soaked`、`AnimalState`、`NoPackage`、`InstanceBurnValue` 相同；双方 `InstanceWeight == 0`；`!IsInfiniteUse`；`ItemValueDisplayHelper.AreVdEqual` 对 `InstanceVD` 与 `InstanceEffectEnd` 均为真；
- **跨搜刮/自制允许合并**【实现裁定】：忽略 `IsMapPreset` 差异（合并后目标保持自身 `IsMapPreset` 状态）；
- **上锁保护**：自动合并（入包、快捷转移、整包转移、整理）一律跳过 `Locked == true` 的物品；玩家**手动拖拽**未锁源堆到已锁目标堆时允许并入目标堆，反之若源堆已锁则不吸收消失【实现裁定】；
- **保质期门控**（仅当 `cfg.Life > 0`）：需 `AllowPerishableStack == true`；若规则为 `Within1Day`，还要求 `|effRemSrc - effRemDst| <= 24.0f` 游戏小时（换算到同一 `TimeScale = 1` 基准后比较）。

#### 保质期重算公式（`ShelfLifeMath.MergeShelfLife`）
仅当 `cfg.Life > 0` 执行；按游戏原生 `TryMergeIntoOwner` 口径（`nowHours = GameTimeManager.GetTotalSeconds() / 3600f`）：
- 计算双方基准剩余小时（归一化到 `TimeScale = 1`）：
  - `remDst = ((dst.StartTime + dst.TimeLeft + dst.TimeLeftFrac) - nowHours) * dst.TimeScale`
  - `remSrc = ((src.StartTime + src.TimeLeft + src.TimeLeftFrac) - nowHours) * src.TimeScale`
- 权重：`CountStack` 模式用 `(wDst = oldDstCount, wSrc = transferredCount)`；`UseTimesMerge` 模式用 `(wDst = oldDstUses, wSrc = transferredUses)`。
- 按 `PerishableLifeRule` 算 `mergedBaseRem`：
  - `WeightedAverage` / `Within1Day`：`(wDst * remDst + wSrc * remSrc) / (wDst + wSrc)`
  - `Shortest`：`Math.Min(remDst, remSrc)`
  - `Longest`：`Math.Max(remDst, remSrc)`
- 写回 `dst`（保持 `dst` 所在容器的 `dst.TimeScale`）：
  - `targetRem = mergedBaseRem / Math.Max(0.0001f, dst.TimeScale)`
  - `absExpire = nowHours + targetRem`
  - `intExpire = (int)Math.Floor(absExpire)`
  - `dst.TimeLeft = intExpire - dst.StartTime`
  - `dst.TimeLeftFrac = absExpire - intExpire`
  - `dst.OriginalTimeLeft` 同步按同策略（加权平均 / 取短 / 取长）更新。

#### 5 条合并触发路径（全部闭环，不留保质期覆写或回池竞态）
1. **主入包入口（`ItemManager.TryAddItemToBag` Prefix 接管合并阶段）**：
   - 拾取、奖励、购买、制造均走此入口。Prefix 在原版执行前先校验 `StackEligibility` 与保护容器：
     - 对 `CountStack`（受本 mod 管辖且未处 `_suppressAutoStackForSplit`）：遍历 `ownerId` 现有项，按 `CanStackMerge` 寻找未满目标堆，循环转移 `xfer = Min(remaining, cap - dst.ItemCount)`，先算 `ShelfLifeMath.MergeShelfLife`（**彻底阻止原版直接覆写 `dst.StartTime/dst.TimeLeft` 与忽略 `InstanceVD`/`NoPackage` 的缺陷**），再调 `IncreaseItemCount(dst, xfer)` 并发 `AddOrNotifyItem(3002)`；剩余数量若为 0 直接返回 `true`，若 > 0 令剩余数量继续走原版开新格（通过短标记跳过原版二次 `FindStackableItem`）。
     - 对 `UseTimesMerge`（`AllowMultiUseMerge == true`）：在新建格前优先向同容器可累加且未满 `UseTimesMergeCap` 的已有件累加 `UseTimes` 并同步 `MaxUseTimes` 与保质期，发 `AddOrNotifyItem(3002)` 与容器负重同步；全部吸收后直接返回 `true`。
2. **底层直创入口（`ItemManager.AddItem` 21 参）**：
   - 仅作为 `StackTableManager` 兜底刷表时点与 `_suppressAutoStackForSplit` 保护边界；对绕过 `TryAddItemToBag` 直接调 `AddItem` 且非读档、非拆堆、非保护容器的调用，复用同一套 `CanStackMerge` / `ShelfLifeMath` 辅助逻辑（`FindStackableItem` 放宽 `IsMapPreset` 并通过线程局部上下文校验完整属性，不在 `FindStackableItem` 缺失 `src` 时裸放行）。
3. **快捷转移与整包转移（`ItemManager.TryQuickMoveItem` / `ExecuteMoveBag`）**：
   - 在 Prefix 阶段（原版原生循环回池 `src` 之前）主动对可合并的 `CountStack` 与 `UseTimesMerge` 项执行合堆：
     - `CountStack`：逐堆转移 `xfer`，先 `MergeShelfLife` 再 `IncreaseItemCount` + `DecreaseItemCount` / `RemoveItem` + `AddOrNotifyItem(3002)` / `DelItem(3005)`；
     - `UseTimesMerge`：优先向目标容器同类件累加至 `UseTimesMergeCap`，余量再由原版移入新格；
     - 同步解决 `ExecuteMoveBag` 内部硬编码 `xmm9 += xfer * cfg.weight` 绕过 `WeightRatio` 导致 `WeightRatio < 1.0` 时提前误报超重中止的问题（负重预算统一按 `GetActualWeight` 计）。
4. **拖拽到同类格（`ExecuteSmartDrop` / `ExecuteSwap`）**：
   - 对 `UseTimesMerge`：Hook **`ItemManager.FindMergeTarget` 与 `ItemManager.TryMergeIntoOwner`**（注：原版 `ApplyMerge` 已完全内联于此，不单独 Hook `ApplyMerge`），将合并上限从 `targetEffectiveMax` 放宽至 `UseTimesMergeCap(cfg)`，允许满瓶并满瓶，合并后 `dst.UseTimes += xfer`、`dst.MaxUseTimes = Math.Max(Math.Max(cfg.UseTimes, dst.MaxUseTimes), dst.UseTimes)`，易腐品按 `PerishableLifeRule` 覆写保质期（而非原版硬编码的加权平均）。
   - 对 `CountStack`：在 `ExecuteSmartDrop` / `ExecuteSwap` Prefix 检测指针目标与源项满足 `CanStackMerge` 且 `dst.ItemCount < cfg.StackLimit` → 直接执行 `MergeShelfLife` + `IncreaseItemCount(dst, xfer)` + `DecreaseItemCount(src, xfer)` / 归零时 `RemoveItem` + `SyncBothBags`，返回并跳过原版互换。
5. **点击整理（全部 8 个非交易整理入口 + 无人机中控台）**【实现裁定】：
   - 覆盖 8 个非交易整理派发入口的 `Trigger_RA_Sort*` Prefix（`BackpackUI`、`Cooking`、`ToolTable`、`Compressor`、`Shredder`、`DroneHub`、`GreenhouseBuild`、`HusbandryUpgrade`；严格排除 `TradeUI`）：在 Redux Reducer 读取快照排格**之前**，先于逻辑层 `ItemManager` 对目标容器执行一次全量合堆（`CountStack` 合并到上限、`UseTimesMerge` 在开关开启时合并到等效次数上限，严格跳过 `Locked` 物品、虚拟抽屉与禁合灶台，遵循 `Within1Day` 时按基准剩余小时排序后贪心相邻合并），调用 `SyncSingleBag(ownerId)` 将最新实例同步回 Redux `State_Data_Item` 与对应界面列表，随后放行原版 Reducer 按最新无僵尸快照紧凑排格。
   - `MergeStacksForHub`（无人机中控台逻辑整理）同步遵循相同规则。

### 5.5 负重计算与防漂移同步（`WeightEngine`）

#### `ItemWeightRules.GetActualWeight` 规则（纯逻辑 `WeightMath`）
当 `Enabled == true` 时接管计算（返回 `int` 克；仅当 `baseWeight > 0 && WeightRatio > 0` 时最低保底 `1g`，当用户明确设 `WeightRatio == 0` 时返回 `0`【实现裁定】）：

1. 先算**等效原重 `baseWeight`**（比例 = 1.0 时的真实克重）：
   - `instanceWeight > 0` → `baseWeight = instanceWeight`；
   - 否则若 `cfg.StackLimit > 1` → `baseWeight = Math.Max(1, itemCount) * cfg.weight`；
   - 否则若 `cfg.CutProductId > 0 && cfg.UseTimes > 0` → 沿用原版 `Round(useTimes / (double)cfg.UseTimes * cfg.weight)`；
   - 否则若 `cfg.UseTimes > 1 && useTimes > cfg.UseTimes`（**修正原版多次品合并封顶 1 份重**）→ `baseWeight = (int)Math.Round((double)useTimes / cfg.UseTimes * cfg.weight, MidpointRounding.AwayFromZero)`；
   - 否则若 `!cfg.KeepWeightOnUse && cfg.UseTimes > 1 && useTimes > 0 && useTimes < cfg.UseTimes` → 沿用原版 100g 阶梯衰减（最低 100g）；
   - 否则 → `baseWeight = cfg.weight`。
2. 再乘**负重比例 `WeightRatio`**【作者要求 + 已确认提案】：
   - 作用于本 mod 管理的全量物品（含单件 1 个），保证拆堆/合堆前后总负重严格守恒；
   - `WeightRatio == 1.0f` 时直接返回 `baseWeight`；
   - `WeightRatio <= 0.0001f` 时返回 `0`；
   - 其余：`finalWeight = (int)Math.Round(baseWeight * (double)WeightRatio, MidpointRounding.AwayFromZero)`（若 `baseWeight > 0` 则至少 `1`）。

#### 零漂移缓存同步（修正至真实游戏组件）
- 在 `ItemManager.UpdateOwnerBagWeight(long ownerId, int weightDelta, int itemConfigId, int itemCount)` 挂 Postfix（带重入保护）：
  - 当 `WeightRatio != 1.0f` 或该次操作涉及 `UseTimesMerge` 物品时，调用 `ItemManager.GetBagCurrentWeight(ownerId)` 得出真实总重 `exactWeight`（整数克）：
    - 若 `ownerId` 对应角色（拥有 **`BagComponent`**）：通过 `BagComponent.BagWeight`（`0x40`）将角色背包缓存重对齐为 `exactWeight`（同步触发超重状态一致性）；
    - 若 `ownerId` 对应家具储物容器（拥有 **`BagStateComponent`**）：通过 `BagStateComponent.CurrentWeight`（`0x48`）对齐为 `exactWeight` 并维护箱体视觉档位；
    - **`ItemDetailsComponent`** 仅为主角分类统计字典，保持原版逻辑不误改。
- 配置热修改 `WeightRatio` 或切换 `Enabled` 时，主线程遍历当前已加载全部 `OwnerCache` 同步校正 `BagComponent` / `BagStateComponent`，并派发 `Ac_Item_RefreshAllBagViews.SendAction()` 立即刷新 UI 负重条。

### 5.6 下游消费者与交易安全补丁（5 处精准防护）

设计原则：所有补丁仅在目标属于「堆叠物（`ItemCount > 1`）」或「超额合并多次品（`UseTimes > cfg.UseTimes`）」时介入；普通单件物品走 100% 原版逻辑。

| # | 消费者 | 补丁靶点 | 精准修复逻辑 |
|---|---|---|---|
| 1 | **烹饪 / 火锅** | `ItemManager.TryPreSplitForCooking` (`0x3693CA0`) + 防御兜底 `SettleCookingResult` / `SettleHotPotResult` | **主修复【实现裁定】**：扩展 `TryPreSplitForCooking`，当把 `ItemCount > 1` 的堆叠食材拖入/快捷放入灶台或火锅槽位时，自动从原堆拆出 1 件放上灶、余下 `N-1` 件留在原容器（与原版对多次品上灶自动预拆 1 次体验完全一致，从源头杜绝灶台预览、菜谱校验 `ValidateClientRecipeIds` 与结算错位及火锅 N 倍刷饱腹）。**兜底**：若旧档或脚本已在灶台留下 `ItemCount > 1` 槽位，结算前按每槽 1 件折算并精确扣 1 件留余料。 |
| 2 | **调酒** | `Furniture.CollectBartendStock` (`0x32ED48A`) + `ItemManager.ConsumeUseTimesByConfigId` | `CollectBartendStock` 统计可用份数时，对 `ItemCount > 1` 的单次原料按 `Math.Max(1, item.UseTimes) * item.ItemCount` 累加，避免堆叠 10 个只算 1 份导致按钮置灰；`ConsumeUseTimesByConfigId` 消耗到单次堆叠物时直接按需调 `DecreaseItemCount`（不把剩余件 `UseTimes` 扣成 0），杜绝僵尸堆。 |
| 3 | **压缩机** | `Furniture.OnCompressorStart` | 对槽位中 `ItemCount > 1` 的物品改用 `DecreaseItemCount(item, 1)` 取代 `ForceRemoveItem`，每次压缩仅消费 1 件、余件留槽，绝不毁整堆换 1 份产出。 |
| 4 | **酿酒** | `Furniture.TryFinishBrew` (`0x333A099`) | 记录本次酿酒实际消耗的整份等效数量 `bottles = Math.Max(item.ItemCount, cfg.UseTimes > 1 ? (int)Math.Ceiling((double)consumedUses / cfg.UseTimes) : 1)`，将 `ResolveConsumeReturnItems`（返还空瓶/容器）按 `bottles` 倍执行，同时覆盖 `CountStack` 与 `UseTimesMerge` 两种合并。 |
| 5 | **多次品交易定价** | `TradeValueUses.Effective` (`0x2ECA400`) | 当 `useTimes > cfg.UseTimes`（经本 mod 合并后的多次使用品）直接返回 `(float)useTimes`，覆盖原版 `useTimes / maxUseTimes * cfg.UseTimes` 被缩回 1 瓶价的折损，保证 5 瓶合 `20/20` 交易仍值 5 瓶钱。 |

> 注：饲料机经 Builder-Check 反汇编复核，`EvaluateFeedMill` 与 `TryFinishFeedMill` 原生已按 `ItemCount` 等比计算饱腹并无上限产出对应份数饲料，`OnFeedMillStart` 销毁整堆与产出严格一致，故无需也不应打补丁。

### 5.7 双快捷键拆分交互与 WebView 弹窗（`SplitUiBridge` + `SplitService`）

#### 悬停识别与触发流程
- **注入方式**：沿用 `CookQueueUi.cs` / `RailUi.cs` 成熟的 WebView Bootstrap 注入模式，向 `BackpackUI` iframe 注入单份内嵌资源 `itemstack.split.js`（幂等挂载 `window.__ITEMSTACK__`），WebView 重建自动重注。
- **悬停物品识别**：捕获阶段追踪 `.item` 指针悬停并与 `BackpackUI` Vue 实例的 `tooltipState.item` 对齐获取当前 `itemId`、`ownerId`、`count`、`useTimes`、`useTimesMax`、`name` 及屏幕坐标（拖拽中、喷雾/擦拭模式、交易界面、工作台虚拟抽屉自动静音）。
- **拖拽预览说明**：常规允许互换的容器原生 `window.planBagDrop` 已对同类同尺寸物品亮绿色 `.valid` 框；不尝试 Hook 不可达的局部闭包 `planSmartDrop` / `canMergePreview`。
- **拆 1 快捷键（默认鼠标中键 `Mouse2`）**：
  - 绑定 `Mouse2` 时：前端捕获阶段监听 `mousedown (e.button === 1)`，命中可拆分物品（`count > 1` 或 `AllowMultiUseMerge && useTimes > 1`）时 `e.preventDefault(); e.stopPropagation();` 直接入队 `{ op: "split", itemId, qty: 1 }`；拆后源格仍在原位、保留悬停态，支持连续快速点击。
  - 若用户改为键盘键（如 `J`）：C# 轻量 Update 轮询 `Input.GetKeyDown`（仅 `BackpackUI` 活跃且无文本输入时检测），通知前端读取当前悬停项入队。
- **弹窗拆 N 快捷键（默认 `K`）**：
  - C# 检测 `SplitPopupKey` 按下（若绑 `Mouse2` 则由前端监听）→ 通知前端 `window.__ITEMSTACK__.openModal()` → 前端在悬停格旁弹出暗色卡片风格拆分数量弹窗，同时入队 `{ op: "focus", active: true }`。
  - C# 收到 `focus: true` 时调用 `WebUILayer.SetKeyboardEnabled(true)` 与 `EventDispatcherTools.NotifyGlobal(EnumNotify_HotKey.HotKey_SetTextInputActive, true)`，启用键盘数字输入 + Enter/Esc 并屏蔽全部游戏原版热键；弹窗关闭、确认或检测到 `BackpackUI` 不可见时双保险复位为 `false`，杜绝键盘锁死。

#### 拆分弹窗文字草图（风格对齐 `BackpackUI` 暗色卡片）
```text
┌──────────────────────────────────┐
│ 拆分：矿泉水 (当前 12 次)    [×] │   ← 按 ItemCount 显示「当前 12 个」，按 UseTimes 显示「当前 12 次」
│                                  │
│   [-]  [  6  ]  [+]              │   ← 默认值 = floor(总量 / 2)，范围 [1 .. 总量-1]
│   ───────●──────────             │   ← 滑动条实时联动数字框
│   [ 1 ]  [ 1/4 ]  [ 一半 ]       │   ← 快捷预设按钮（多次品额外提供「1 整瓶 (=cfg.UseTimes)」）
│                                  │
│        [ 取消 ]    [ 确认拆分 ]   │   ← Enter 确认 / Esc 或点外部取消
└──────────────────────────────────┘
```

#### 主线程安全执行（`SplitService`，规避 `SplitItem` 与 `TrySplitStackTo` 原生缺陷）
- `drain()` 经 `ConcurrentQueue<string>` 交付 Unity 主线程 `Update` 串行消费（每帧上限 8 条命令，绝不在回调线程改数据）。
- 执行前二次校验：物品仍存在、非 `TradeUI`、非虚拟抽屉、数量 `1 <= qty < total`。
- **统一采用原生安全构造管线（零手工克隆、零 `noPackage` 污染、零同容器误报超重）**：
  1. 调用官方 `ItemManager.TryFindStackSplitPos(ownerId, cfg, out Vector2Int emptyPos)` 在同容器寻合法空位；无空位直接发官方 `Text_ItemManager_BagNoSpace` 提示并中止（不扣源堆、不丢物）。
  2. 设置线程局部标志 `_suppressAutoStackForSplit = true`（`try/finally` 包裹，同时屏蔽 `CountStack` 与 `UseTimesMerge` 自动合堆，防止拆出的新件被立即吸回源堆或同容器另一堆）。
  3. 调用官方 **21 参 `ItemManager.AddItem(...)`** 在 `emptyPos` 创建独立新实例，完整传递原件属性：`startTime`、`timeLeft`、`timeScale`、`originalTimeLeft`、`instanceVD`、`instanceEffectEnd`、`instanceBurnValue`、`polluted`、`isMapPreset`、`noPackage = src.NoPackage`、`instanceWeight`、`animalState`、`soaked`：
     - 拆 `ItemCount`：`itemCount = qty`、`useTimes = src.UseTimes`、`maxUseTimes = src.MaxUseTimes`；建完后复制 `newItem.TimeLeftFrac = src.TimeLeftFrac`，并对源件调官方 `DecreaseItemCount(src, qty)`；
     - 拆 `UseTimes`：`itemCount = 1`、`useTimes = qty`、`maxUseTimes = Math.Max(cfg.UseTimes, qty)`；建完后复制 `newItem.TimeLeftFrac = src.TimeLeftFrac`，并对源件调官方 `SetUseTimes(src, remaining)` 且更新 `src.MaxUseTimes = Math.Max(cfg.UseTimes, remaining)`。
  4. 同步校验容器缓存负重（同容器拆堆净重变化恒为 0）并经官方 `EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.AddOrNotifyItem=3002, ...)` / `SyncSingleBag(ownerId)` 刷新界面。

### 5.8 工程结构与 ModCenter 清单（`mcSpec 3`）

```text
ItemStack/                              顶层独立仓
  .gitignore  LICENSE  README.md  ReleaseREADME.md  release.ps1
  ModShared/                            共享源码镜像（WelcomeTip.cs）
  SurvivalLog.ItemStack/
    SurvivalLog.ItemStack.csproj        参照 ItemOneCell / CookQueue（含 0Harmony + EmbeddedResource）
    ItemStackPlugin.cs                  插件入口、Config.Bind、SettingChanged 置脏、WelcomeTip.Install
    ItemStackConfig.cs                  配置项定义、AcceptableValueRange/List、按键冲突保护
    StackEligibility.cs                 纯规则：表级排除 / 多次品 / 易腐品 / 上限公式（可离线单测）
    ShelfLifeMath.cs                    纯规则：4 种保质期重算算法与 1 天阈值判定（可离线单测）
    WeightMath.cs                       纯规则：多次品线性重算 + 负重比例公式（可离线单测）
    StackTableManager.cs                Config_Item.StackLimit 刷写、原值缓存、还原与兜底
    StackMergeHooks.cs                  5 条合并路径补丁（TryAddItemToBag/AddItem/QuickMove/MoveBag/SmartDrop/TryMergeIntoOwner/8个Trigger_RA_Sort）
    WeightHooks.cs                      GetActualWeight + UpdateOwnerBagWeight(BagComponent/BagStateComponent) 同步补丁
    ConsumerSafetyHooks.cs              5 处下游与交易防坑补丁（PreSplit烹饪/调酒/压缩机/酿酒返瓶/多次品交易定价）
    SplitService.cs                     主线程拆堆/拆次数执行器（TryFindStackSplitPos + 21参AddItem + 防回吸守卫）
    SplitUiBridge.cs                    WebView JS 注入、C# 快捷键轮询、KeyboardEnabled 焦点托管与 drain 消费
    itemstack.split.js                  内嵌前端脚本（悬停追踪、中键拦截、拆分数量弹窗）
    modcenter.json                      UTF-8 无 BOM 内嵌清单（mcSpec 3）
    DESIGN.md  CHANGELOG.md  VERIFY.md
  SurvivalLog.ItemStack.Tests/          纯 C# 单元测试（覆盖 StackEligibility / ShelfLifeMath / WeightMath）
  docs/
    superpowers/specs/2026-12-30-itemstack-design.md
    adr/
      0001-table-write-stacklimit-and-native-pipeline.md
      0002-usetimes-accumulation-and-perishable-life-merge.md
      0003-central-weight-ratio-with-owner-recalc.md
      0004-webview-split-modal-with-main-thread-drain.md
```

**ModCenter 清单（`mcSpec 3`，UTF-8 无 BOM）分组规划**：
- `基础堆叠`：`Stack:MaxStackCount`（滑条 `1~999`）、`Stack:RemoveWeightCap`（开关）、`Stack:WeightRatio`（滑条 `0~4`，步进 `0.1`）
- `进阶合并`：`Advanced:AllowMultiUseMerge`（开关，附注按使用次数累加）、`Advanced:AllowPerishableStack`（开关）、`Advanced:PerishableLifeRule`（下拉，`vis` 仅在易腐开关打开时显示）
- `背包拆分`：`Split:SplitOneKey`（下拉，默认中键）、`Split:SplitPopupKey`（下拉，默认 `K`）
- `usage` 说明写清：默认放开常规单次品堆至 99；多次品与易腐品默认关可按需开启；交易界面与工作台抽屉不触发合并/拆分；卸载 mod 后超限堆由官方读档拆堆保护自动落箱，多次品次数保留，不丢物、不坏档。

### 5.9 日志、自证与套件登记

- 日志前缀 `[ItemStack]`；自证追踪文件 `BepInEx\ItemStack_trace.txt`（记录启动挂钩状态、进档扫描/改写行数与耗时、配置热更、首次拆堆与下游补丁触发汇总，不逐帧刷屏）。
- 套件登记（实机验证通过后执行，仅 `moddeps.json` 在挂钩实现时同步补齐）：
  - `suite/tools/gamekb/moddeps.json` 登记本 mod 全部 Harmony 靶点与 `Config_Item` / `ItemData` / `BagComponent` / `BagStateComponent` 字段依赖；
  - `suite/tools/get_mod_versions.ps1`、`installer/installer.iss` 及发版清单按套件标准流程补齐；正式版本号由作者在 `.csproj` 决定。

---

## 6. 留给实施者的边界（What's Left to the Builder）

以下实现细节授权实施者自行敲定，无需再向作者请示：

1. 烹饪/火锅旧档残留堆叠兜底策略（在扩展 `TryPreSplitForCooking` 基础上，如何用最小状态快照保护已处于灶台的旧档堆叠件）。
2. `itemstack.split.js` 的具体 CSS 像素尺寸、圆角阴影、屏幕边缘防裁剪偏移算法及是否额外在 `BackpackUI.html` 包装 `window.planBagDrop` 以支持极少数 `allowSwap == false` 容器的绿框预览。
3. `SplitUiBridge` 的探活周期、WebView 实例切换检测与 `Update` 挂载 MonoBehaviour 实现细节（参照 `CookQueueUi.cs` / `RailUi.cs`，确保单个 `.cs` ≤ 500 行、工具模块 ≤ 300 行）。
4. `PerishableLifeRule` 与快捷键下拉项在 `AcceptableValueList<string>` 中的中文/英文展示映射（保证 ModCenter 面板直观易懂且 cfg 键稳定）。
5. 单元测试框架选型与具体测试用例编写（覆盖 `StackEligibility`、`ShelfLifeMath`、`WeightMath` 全部边界条件）。

---

## 7. 约束与验收矩阵

**硬约束**
- 单 `.cs` ≤ 500 行（工具类 ≤ 300 行）；`.ps1` 纯 ASCII；`modcenter.json` UTF-8 无 BOM；不写存档文件、不手工克隆 `ItemData`；所有 Harmony 钩子外包 `try/catch` 异常静默降级并仅告警一次；游戏运行时禁止部署 dll 或杀进程。

**验收清单（构建 + 离线单测 + 实机）**
1. **构建与离线单测**：`dotnet build -c Release` 退出码 0；纯规则单测全部通过；`modcompat_check.js` 零红灯。
2. **默认范围与 4800g 开关**：单次无保质期常规物品默认可堆至 99；`Category <= 0` / `UseTimes < 0` / 书籍 / 工具 / 电器 / 宠物 / 任务品 / 整块可切食材不可堆；关闭「取消 4800g 限重」后重物按 `floor(4800 / 单重)` 自动收紧上限。
3. **多次品合并、拆次数与交易保值**：默认关闭时不跨瓶合并；开启后 `4/4 + 4/4 → 8/8`，喝 1 口变 `7/8`，保存重读与卸载 mod 后仍完整可用；中键拆 1 变 `1/4` + `6/6`（且保留 `NoPackage` 与 `TimeLeftFrac`，可再合回）；弹窗拆 4 变 `4/4` + `3/4`；合并 5 瓶成 `20/20` 去交易仍按 5 瓶估值。
4. **易腐品合并（含 `TryAddItemToBag` 拾取路径）**：默认关闭时不合；开启后验证拾取入包、快捷转移、拖拽与整理均走加权平均 / 取最短 / 取最长 / 仅 1 天内合并四种策略，含冰箱内（`TimeScale != 1`）与常温跨容器合堆误差 < 0.1 小时，且不同 `InstanceVD` 菜品绝不混叠。
5. **负重精度**：默认 `1.0` 下多次品 `8/8` 重量 = 2 倍单瓶重；调整 `WeightRatio = 0.5` / `0.0` / `2.0` 后 `BagComponent` 超重判定、`BagStateComponent` 柜重与 UI 负重条即时一致；`WeightRatio = 0.5` 时整包转移 `ExecuteMoveBag` 不会按 1.0 原重提前误报超重；连续操作零漂移。
6. **双快捷键与弹窗**：悬停中键连续拆 1 顺滑且不被回吸；近满负重同容器拆堆不误报超重；悬停按 `K` 弹出数量框，滑条/预设/键盘输数字 + Enter 正常生效，输入数字不触发游戏快捷栏 `1–9`，Esc/关背包正常恢复键盘；满格时给官方空间不足提示、不丢物；TradeUI 与工作台虚拟抽屉内无误触；全部 8 个非交易整理按钮均可正常合堆并无幽灵格。
7. **下游防吞/防刷实机验证**：堆叠食材上灶自动预拆 1 件（烹饪与火锅预览与结算 100% 对齐）、单次堆叠调酒库存与扣减精准、压缩机逐件消费不毁整堆、酿酒按份数/合并瓶数足额返还空瓶、饲料机保持原版等比转化无刷物。
8. **总开关热关闭与卸载**：ModCenter 关闭总开关后配置表还原、负重恢复；删 dll 读档时超限堆由官方拆开落箱，无报错、无坏档。
