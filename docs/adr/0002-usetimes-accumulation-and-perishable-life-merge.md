# ADR 0002 — 多次使用品累加次数与易腐品保质期策略合并

- **状态：** Proposed
- **日期：** 2026-12
- **决策人：** 作者 / ItemStack 设计评审

## 背景

在 *Survival Log* 中，两类高风险物品在官方默认规则下不能自由堆叠：

1. **多次使用品（`Config_Item.UseTimes > 1`，如瓶装水、绷带、药瓶、弹药盒）**：物品实例的消耗与 UI 进度条由 `ItemData.UseTimes`（`0x5C`）和 `ItemData.MaxUseTimes`（`0x60`）驱动。反汇编证实：若强行将这类物品的 `StackLimit` 设为 > 1 叠加 `ItemCount`，调酒/饮用/弹药等路径按 `UseTimes` 扣减到 0 后仅移除 1 件，会留下 `N-1` 件 `UseTimes == 0` 的僵尸堆叠。相反，`ItemSave` 原生同时保存 `UseTimes`（`0x28`）与 `MaxUseTimes`（`0x48`），`AddItem` 读档还原不做上限裁剪，`GetEffectiveMaxUseTimes` 直接读取 `item.MaxUseTimes`，UI 也原生渲染 `{useTimes}/{useTimesMax}`。但反汇编同时发现两处伴生缺口：`TradeValueUses.Effective`（`0x2ECA400`）按 `useTimes / MaxUseTimes * cfg.UseTimes` 计价会导致合并多瓶后交易只算 1 瓶钱；`TryFinishBrew` 对多次品只返还 1 个空瓶；原版 `ApplyMerge` 已完全内联进 `TryMergeIntoOwner`（`0x36912D0`）。
2. **易腐品（`Config_Item.Life > 0`）**：每个实例持有 `StartTime`、`TimeLeft`、`TimeLeftFrac`（单位：游戏小时，`TryMergeIntoOwner` 除以 `3600.0f`）与容器保鲜倍率 `TimeScale`。原版 `TryAddItemToBag` 合堆时会直接覆写 `dst.StartTime/TimeLeft`，必须由本 mod 统一接管保质期计算。

## 决策

1. **多次使用品（开关 `AllowMultiUseMerge`，默认关）**：永不抬高其 `Config_Item.StackLimit`（保持官方原值）。开关开启后，同类合并一律经 `TryAddItemToBag` / `TryMergeIntoOwner` / `FindMergeTarget` / 整理合堆走 **累加 `UseTimes` 并抬高 `MaxUseTimes`** 路径（上限为等效堆叠上限 × `cfg.UseTimes`）；同步补丁 `TradeValueUses.Effective`（`useTimes > cfg.UseTimes` 按实际次数计价）与 `TryFinishBrew`（按等效消耗瓶数返还空瓶）；拆分走 `TryFindStackSplitPos` + 21 参 `AddItem` + `SetUseTimes` 并将双方 `MaxUseTimes` 对齐为 `Max(cfg.UseTimes, 当前剩余次数)`。
2. **易腐品（开关 `AllowPerishableStack`，默认关）**：关闭时易腐单次品保持官方 `StackLimit`、易腐多次品不超额合并；开启后允许在全 5 条合并路径合堆，并统一通过 `ShelfLifeMath` 按配置策略 `PerishableLifeRule`（默认 `WeightedAverage` 加权平均，可选 `Shortest`、`Longest`、`Within1Day`）重算目标项的 `TimeLeft`、`TimeLeftFrac` 与 `OriginalTimeLeft`。所有比较与加权一律先经 `TimeScale` 归一化到常温基准小时，再反算回目标容器的 `TimeScale`。

## 理由

- **彻底规避多次品僵尸堆叠与坏档：** 累加 `UseTimes` 复用游戏自带的 `ItemSave.UseTimes` / `MaxUseTimes` 持久化，饮用、治疗、调酒、炮塔供弹原生兼容，卸载 mod 后已合并物品仍可正常用完不丢次数。
- **堵住多次品合并的交易与返瓶漏洞：** 同步修复 `TradeValueUses.Effective` 与 `TryFinishBrew`，保证 5 瓶合 `20/20` 在交易和酿酒中不会静默亏钱或少退空瓶。
- **数学口径与原版严格一致且全入包口闭环：** 复用原版「`(StartTime + TimeLeft + TimeLeftFrac - nowHours) * TimeScale`」归一化模型，且覆盖 `TryAddItemToBag`、`TryQuickMoveItem`、`ExecuteMoveBag`、`TryMergeIntoOwner` 与整理，防止拾取或搬运直接覆写整堆保质期。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 多次品无需给饮用/治疗/调酒/供弹打脆弱的 `ItemCount` 补丁 | 合并链路需同时维护 `CountStack` 与 `UseTimesMerge` 两条分支 |
| 卸载 mod 后已合并的多次品保留全部次数、零坏档，且交易/酿酒无折损 | 必须同步修正 `GetActualWeight` 封顶 1 份重（ADR-0003）及 `TradeValueUses.Effective`、`TryFinishBrew` |
| 易腐品合并策略可控，`Within1Day` 兼顾收纳与新鲜度真实感 | 拆堆无法还原合并前的原始各自过期时间（合并后统一按重算后的保质期走） |

## 影响

- `StackEligibility` 必须保证任意 `cfg.UseTimes > 1` 永不进入 `CountStack`，`cfg.UseTimes < 0` 永久排除。
- 多次品易腐策略补丁必须挂在 `TryMergeIntoOwner`（不得挂已内联 0 调用的 `ApplyMerge`）。
- 多次品拆分弹窗文案与上限必须以「次数」为单位（并额外提供「1 整份 = `cfg.UseTimes`」快捷按钮）。
- `ShelfLifeMath` 必须设计为无 Unity/IL2CPP 依赖的纯 C# 模块并配齐单元测试。

## 备选方案

- **把多次品也改 `StackLimit` 走 `ItemCount` 堆叠：** 消耗 1 次时必须先拆出 1 件未满实例，否则会导致 `UseTimes=0` 僵尸堆或一次扣光整堆，复杂度与故障面极高。
- **易腐品合并时硬编码「取最短」或「取最长」：** 取最短会被临期品拖垮整堆，取最长可拿单件新鲜品无限刷新临期堆。故默认加权平均、提供最短/最长/1 天内选项最平衡。

## 重新评估的触发条件

- 游戏版本更新后 `ItemManager.AddItem` 读档逻辑开始对 `UseTimes` / `MaxUseTimes` 做不超过 `Config_Item.UseTimes` 的硬裁剪。
- 游戏版本将 `ItemData.TimeLeft` 单位从游戏小时改为秒或引入新的独立腐烂数据结构。

## 参考

- [ItemStack 设计文档](../superpowers/specs/2026-12-30-itemstack-design.md) §3.1、§3.4、§5.2、§5.4、§5.6–5.7
- [ADR-0003：负重比例与多次品线性重算单点收口](./0003-central-weight-ratio-with-owner-recalc.md)
