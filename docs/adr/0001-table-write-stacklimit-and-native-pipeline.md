# ADR 0001 — 堆叠上限直写物品表并复用原生合并管线

- **状态：** Proposed
- **日期：** 2026-12
- **决策人：** 作者 / ItemStack 设计评审

## 背景

*Survival Log* 运行时存在数十处读取物品堆叠上限的代码（入包 `TryAddItemToBag`/`AddItem`、快捷转移 `TryQuickMoveItem`、整包转移 `ExecuteMoveBag`、背包角标渲染、工作台/粉碎机/求援按需扣除、卸载读档拆堆保护 `BeginStackSplitOnLoad` 等）。反汇编基线 `2026-12-25_27649819` 显示：

1. 逻辑层直接内联访问 `Config_Item.<StackLimit>k__BackingField`（偏移 `0x5C`），并不经由 `get_StackLimit` 方法；且启动阶段游戏会扫描全表，在进档前污染 getter 会触发非物品行异常。
2. 官方创意工坊接口 `ModSetItemStackLimit` 受限于 87 件白名单与 4800g 硬上限，无法覆盖本 mod 需求的「默认放开常规物品」「可开关 4800g 限重」「热改上限」能力。
3. 地面物品与新档引导家具物品在 `ItemManager.StartBattle` 之前创建，其他兄弟 mod 也会直接向 `ConfigManager._Config_Item_Dict` 追加新物品行。
4. 原版 `TryAddItemToBag` 合并时直接覆写 `dst.StartTime/TimeLeft` 且不检 `InstanceVD`/`NoPackage`；`ExecuteSmartDrop`/`ExecuteSwap` 不合并 `ItemCount`；8 个非交易整理 Redux Reducer 直接消费快照排格、不先合堆。

## 决策

我们采用 **「配置表直写 + 原生合并管线精准接管」** 架构：

1. 在 `ItemManager.StartBattle(GameSaveData)` 前缀按单源准入规则 `StackEligibility` 批量直写符合条件物品的 `Config_Item.StackLimit`，在 `ItemManager.AddItem`（21 参长重载）前缀做单行 + 5 秒节流全表兜底，并在 ModCenter 配置变更时于主线程即时重刷；进程内记录每条首次修改前的原值，停用时全量还原。
2. 禁止挂 `Config_Item.get_StackLimit`；禁止无差别全表改写（表级即永久排除 `Category <= 0`、`UseTimes < 0` 无限使用品、非安全品类与 `CutProductId > 0` 整块可切食材）。
3. 复用官方角标、存档、工作台/粉碎机/求援扣除与卸载拆堆保护；对 5 条合并入口（`TryAddItemToBag`、`AddItem` 兜底、`TryQuickMoveItem`/`ExecuteMoveBag`、`ExecuteSmartDrop`/`ExecuteSwap` + `TryMergeIntoOwner`、以及 8 个非交易 `Trigger_RA_Sort*` 派发前逻辑层合堆 + `SyncSingleBag`）做统一 `CanStackMerge` 接管，并补齐烹饪上灶预拆、调酒、压缩机、酿酒返瓶与多次品交易定价 5 处安全补丁。

## 理由

- **单一真源与全链路一致：** 直接改写 `[cfg+0x5C]` 后，游戏内所有内联读取点自动对齐新上限，无需重写角标显示、工作台逐件取料或卸载自动拆堆保护。
- **已被仓库实证安全：** 同仓库 `ItemOneCell`（ADR-0001）已验证 `StartBattle` prefix + `AddItem` prefix 兜底写入 `Config_Item` 耗时仅几十毫秒、零每帧开销且不触发启动扫描污染。
- **全入包口闭环无漏网：** 补齐 `TryAddItemToBag` 与 `Trigger_RA_Sort*` 派发前逻辑合堆，避免原版覆写保质期、混叠带独立属性成品菜以及 Redux 快照幽灵格问题。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 角标、存档序列化、工作台/粉碎机/求援扣除与卸载拆堆全自动复用原版 | 需维护 `StartBattle`/`AddItem`/5 条合并入口与 5 处下游/交易补丁的签名兼容性 |
| 配置热修改立即在后续操作生效，关闭总开关可无损还原原表 | 关闭总开关不会强行拆开背包里已存在的超限堆（需重读档由官方拆堆逻辑接管） |
| 表级严格排除非安全与无限品，避免破坏书籍、工具、任务品与整块食材语义 | 放开范围超出官方 87 件白名单，需同步承担下游消费者补丁的长期维护 |

## 影响

- 代码必须通过统一准入模块 `StackEligibility` 判定某行是否允许写入 `Config_Item.StackLimit`，禁止在任意业务补丁中直接写表。
- 整理合并必须在 `Trigger_RA_Sort*`（Redux Reducer 读取快照之前）于逻辑层完成并调用 `SyncSingleBag`，严禁在 Reducer 内部重入触发 `3002/3005` 通知。
- 任何新增或改动的 Harmony 靶点必须同步登记到 `suite/tools/gamekb/moddeps.json`。
- 明确禁止挂 `Config_Item.get_StackLimit`、禁止手工克隆 `ItemData` 实例字段、禁止留下 `ItemCount == 0` 残留对象。
- 若将来官方全面改写堆叠存储结构，只需替换 `StackTableManager` 与 `StackMergeHooks` 两层，纯规则层与拆分 UI 层不受影响。

## 备选方案

- **挂 `Config_Item.get_StackLimit` 动态返回上限：** 反汇编已证实逻辑层大量内联直读偏移 `0x5C`，挂 getter 拦不住核心读取，且在启动全表扫描期返回错误上限会导致游戏寻路/非物品表项异常。
- **不改 `Config_Item.StackLimit`，纯外挂接管所有合并与 UI：** 需重写背包数字角标、拾取空间预判、快捷转移、工作台取料与卸载拆堆，代码量倍增且每次官方 UI 更新都易失效。
- **仅调用官方 `ConfigManager.ModSetItemStackLimit`：** 内部硬锁 87 件白名单与 `ModLimits.StackLimitFor` 4800g 限重，直接违背核心需求。

## 重新评估的触发条件

- 游戏更新后 `Config_Item.StackLimit` 改为只读或每帧被官方逻辑覆写（自证日志连续出现兜底全表自愈）。
- 游戏官方内置了无白名单、无 4800g 限制的完整堆叠与拆分 API。
- 单次游戏大更新导致下游消费者补丁失效数量超过 3 处且无法通过最小补丁修复。

## 参考

- [ItemStack 设计文档](../superpowers/specs/2026-12-30-itemstack-design.md) §3、§5.2–5.4、§5.6
- [ItemOneCell ADR-0001](../../../ItemOneCell/docs/adr/0001-flatten-item-table-at-battle-start.md)
