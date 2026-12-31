# ADR 0003 — 负重比例与多次品线性重算单点收口于 GetActualWeight 并同步容器缓存

- **状态：** Proposed
- **日期：** 2026-12
- **决策人：** 作者 / ItemStack 设计评审

## 背景

反汇编基线 `2026-12-25_27649819` 暴露出游戏负重计算的三处关键机制：

1. 全游戏 26 处重量读取（含 `ItemManager.GetItemActualWeight`、`GetBagCurrentWeight`、`RecalcOwnerWeight` 与 UI 层 `State_Extensions_Item.GetWeight`）统一调用 `ItemWeightRules.GetActualWeight(config, itemCount, useTimes, instanceWeight)`（`0x3D88750`）。但该函数对普通多次使用品（`StackLimit <= 1` 且 `CutProductId == 0`）存在隐式上限：只要 `useTimes >= cfg.UseTimes`，就固定返回 `1 * cfg.weight`。一旦开启多次品累加次数（如 5 瓶水合并成 `20/20`），玩家会白嫖 4 瓶负重。
2. `SetItemCount`、`IncreaseItemCount`、`DecreaseItemCount`、`TakeOneFromStack`、`RemoveItem`、`ForceRemoveItem`、`CostItem`、`TrySplitStackTo` 等增量更新路径直接把 `delta * cfg.weight` 传给 `ItemManager.UpdateOwnerBagWeight(ownerId, delta)`；而 `ExecuteMoveBag`（`0x3662DF5..0x3662E10`）也在整包转移循环内自行累加 `xfer * cfg.weight` 做超重预判，全部绕过了 `GetActualWeight`。同时核实了真实的负重缓存归属：**主角背包负重与超重 Buff** 在 **`BagComponent`**（`BagWeight` `0x40`），**储物容器负重与视觉状态** 在 **`BagStateComponent`**（`CurrentWeight` `0x48`），UI 负重条读 Redux `State_Extensions_Item.GetWeight`；`ItemDetailsComponent` 仅为主角分类统计字典，无容器总重字段。
3. 官方 `patches.scale.weight` 仅能在启动期按 0.25–4 倍修改部分品类的静态 `Config_Item.weight`，无法覆盖全品类、无法热生效、也无法解决多次品累加负重问题。

## 决策

1. **单点接管计算：** Hook `ItemWeightRules.GetActualWeight`，在 `Enabled == true` 时先按真实等效数量计算原重（对 `cfg.UseTimes > 1 && useTimes > cfg.UseTimes` 按 `Round(useTimes / cfg.UseTimes * cfg.weight)` 线性放缩，其余沿用原版），再统一乘以配置项 `Stack:WeightRatio`（默认 `1.0`，作用于全部物品含单件 1 个，确保拆堆/合堆前后背包总重严格守恒）。不修改 `Config_Item.weight` 静态表。
2. **容器缓存防漂移同步与转移对齐：** Hook `ItemManager.UpdateOwnerBagWeight` Postfix，当 `WeightRatio != 1.0f` 或涉及多次品合并/拆分时，调用 `ItemManager.GetBagCurrentWeight(ownerId)` 精确重算并将对应 **`BagComponent.BagWeight`**（主角背包）或 **`BagStateComponent.CurrentWeight`**（储物容器）对齐为真实总重（不误改 `ItemDetailsComponent`）；在 `ExecuteMoveBag` 中按 `GetActualWeight` 计算转移负重预算，避免 `WeightRatio < 1.0` 时提前误报超重；配置热修改 `WeightRatio` 时同步重算全部已加载容器并发 `Ac_Item_RefreshAllBagViews` 刷 UI。

## 理由

- **一处算重、处处一致：** 物品悬停提示、背包负重条、角色超重减速判定、储物柜上限判定与整包转移预算都对齐到 `GetActualWeight` 真实值，零分歧、零累加漂移。
- **拆合守恒、体感自然：** 负重比例作用于全部物品（含单件 1 个）后，拆堆/合堆前后总重严格守恒，绝不会出现「合堆变轻、拆 1 个瞬间超重卡死」的反直觉割裂。
- **不污染配置表原值：** 不改 `Config_Item.weight`，避免与官方 `patches.scale.weight` 或其他调重 mod 叠乘冲突，停用 mod 即时恢复官方负重，无需重启。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 彻底修复多次品累加后的白嫖负重漏洞与 `ExecuteMoveBag` 误报超重 | `UpdateOwnerBagWeight` 每次触发时（仅在 `WeightRatio != 1.0` 或多次品变动时）多一次容器内物品遍历 `O(N)` |
| 支持 `0.0 ~ 4.0` 全范围实时热调负重比例，拆合总重严格守恒 | 依赖 `BagComponent` / `BagStateComponent` 字段及 `Ac_Item_RefreshAllBagViews` 的版本稳定性 |
| 零修改 `Config_Item.weight`，停用与卸载零残留 | 需在 `moddeps.json` 中登记这两个组件的字段依赖 |

## 影响

- `WeightMath` 必须独立为纯 C# 规则模块并配齐单元测试（覆盖 `InstanceWeight > 0`、`CutProductId > 0`、`KeepWeightOnUse`、多次品 `< cfg.UseTimes` 阶梯衰减、`> cfg.UseTimes` 线性缩放、`WeightRatio == 0` 与最低 1g 保底）。
- `UpdateOwnerBagWeight` Postfix 必须带防重入守卫，严禁递归触发自身。
- 禁止通过放大 `Config_Bag.Burden` 冒充负重缩减，禁止误写 `ItemDetailsComponent`。

## 备选方案

- **在 `StartBattle` 同步改写全表 `Config_Item.weight`：** 无法修复多次品 `useTimes > cfg.UseTimes` 封顶 1 份重的问题；整数克重经 `0.1` 比例反复舍入失真、与数据 mod 冲突、且不能消除增量缓存漂移。
- **负重比例仅对 `ItemCount > 1` 生效，单件保持 `1.0`：** 0.5 比例下 2 件 2000g 物品拆成两格各 1 件后总重瞬间翻倍至 4000g，破坏守恒性。
- **逐一给 8 个增量计数方法打 Transpiler：** IL2CPP 原生汇编内联 `imul [cfg+0x84]` 无法靠 Harmony Transpiler 修改，在 `UpdateOwnerBagWeight` 出口统一重算对齐是唯一稳健方案。

## 重新评估的触发条件

- 单个超大容器物品实例数超过 500 格且实测 `UpdateOwnerBagWeight` 同步重算单次耗时超过 2 ms（届时可改为按帧合并去重 `dirtyOwners` 批处理）。
- 游戏更新将 `ItemManager` 全部增量负重路径与 `ExecuteMoveBag` 重构为统一调用 `GetActualWeight`（届时可移除 Postfix 重算）。

## 参考

- [ItemStack 设计文档](../superpowers/specs/2026-12-30-itemstack-design.md) §3.3、§5.5
- [ADR-0002：多次使用品累加次数与易腐品保质期策略合并](./0002-usetimes-accumulation-and-perishable-life-merge.md)
