# 物品堆叠 ItemStack（Survival Log MOD）

> 作者 Night · 抖音 166660371 · 免费分享 · 不改存档 / 不改游戏文件
> 版本以本仓 csproj 为准；适配游戏版本以仓库兼容说明为准。

## 一、这是干什么的

游戏原版只允许少数物品堆叠，并限制单堆不能超过 4800g，多次使用品和易腐品不能自由合堆，背包里也没有拆堆快捷键。本 mod 放开常规物品的堆叠上限、取消 4800g 限重，并按需提供多次品累加合并、易腐品保质期合并、负重比例调节和背包双快捷键拆堆。

## 二、功能清单

- **常规物品堆叠放开**：单次且无保质期的常规物品（材料、日用品、药品、单次食品、包裹、种子、肥料、燃料、陷阱、袋装家具等）默认可堆叠至 99（支持 `1~999` 实时调整），默认取消单堆 4800g 限重
- **安全自动排除**：书籍、电器、工具、宠物、机器人模块、剧情/任务品、无限使用品、整块可切食材与带独立属性差异的物品自动排除，避免破坏游戏机制
- **多次使用品合并（可选，默认关）**：开启后矿泉水、药瓶等多次使用品按使用次数累加合并（不叠件数），支持按次数拆分，且交易按实际次数估值不亏钱
- **易腐品合并（可选，默认关）**：开启后支持「加权平均 / 取最短 / 取最长 / 仅相差 1 天内加权平均」四种保质期策略，支持跨冰箱换算
- **负重比例调节**：支持 `0.0~4.0` 实时调节（`1.0` 原重、`0.5` 减半、`0.0` 零负重），角色背包、储物柜与界面负重条即时同步零漂移
- **双快捷键拆堆与一键整理**：悬停物品按鼠标中键拆 1 个/次，按 `K` 弹出数量选择框拆任意数量；背包及 7 个非交易工作面板点击「整理」自动合堆
- **下游操作安全补丁**：堆叠食材上灶自动预拆 1 件，调酒/压缩机/酿酒返瓶与交易定价全链路防吞料、防刷物、防亏价

## 三、安全与还原

- 不改存档 / 不改游戏文件，所有设置均在「MOD 管理中心 → 物品堆叠」实时生效
- 交易界面与工作台虚拟抽屉自动屏蔽合并与拆分操作，避免误触
- 停用或删除 dll 后重新读档，超限堆叠会由游戏自带的拆堆保护自动拆开（放不下的落在容器旁纸箱里），多次品合并的使用次数照常保留可用，不丢物、不坏档

## 四、安装与卸载

**前置**：Steam 正版《生存日志》（AppID 4164790）+ BepInEx 6（IL2CPP）注入链（套件基座）。
- 把 `SurvivalLog.ItemStack.dll` 放进 `<游戏目录>\BepInEx\plugins\`，重启游戏即可生效。
- 卸载：直接删除 `SurvivalLog.ItemStack.dll` 重启游戏即可（建议卸载前避免把大堆物品塞满无空地的死角，方便官方自动拆堆落箱）。

## 五、配置说明

配置文件：`BepInEx\config\com.local.survivallog.itemstack.cfg`，首次启动游戏时自动生成；推荐在游戏内「MOD 管理中心 → 物品堆叠」直接修改（全部实时生效）。

| 节.键 | 默认 | 说明（人话） |
|---|---|---|
| `General.Enabled` | `true` | 总开关（关闭后立即恢复原版堆叠上限与负重） |
| `Stack.MaxStackCount` | `99` | 单堆最大数量上限（`1~999`） |
| `Stack.RemoveWeightCap` | `true` | 取消 4800g 单堆限重（关闭后重物按 `floor(4800 / 单件重)` 收紧） |
| `Stack.WeightRatio` | `1.0` | 负重比例（`0.0~4.0`，`0.5` 减半、`0.0` 零负重） |
| `Advanced.AllowMultiUseMerge` | `false` | 允许合并多次使用物品（累加使用次数） |
| `Advanced.AllowPerishableStack` | `false` | 允许合并有保质期的易腐品 |
| `Advanced.PerishableLifeRule` | `WeightedAverage` | 易腐品合并保质期策略（`WeightedAverage` / `Shortest` / `Longest` / `Within1Day`） |
| `Split.SplitOneKey` | `Mouse2` | 悬停拆 1 个/次的快捷键（可选 `Mouse2/J/K/U/I/O/P/Y/None`） |
| `Split.SplitPopupKey` | `K` | 悬停弹出拆分数量框的快捷键（冲突时弹窗优先） |

## 六、English

**Item Stack** — Raises stack limits for regular single-use non-perishable items (default `99`), removes the vanilla `4800g` per-stack weight cap by default, and adds optional multi-use accumulation, perishable shelf-life merging, configurable weight scaling, and dual split hotkeys.

**Features**
- **Expanded Stacking**: Regular single-use, non-perishable items stack up to `99` (`1–999` configurable) with the `4800g` stack cap removed by default. Books, tools, appliances, pets, robot modules, story/task items, infinite-use items, and cuttable whole ingredients remain excluded.
- **Optional Multi-Use Merging (off by default)**: Accumulates `UseTimes` (raising `MaxUseTimes`) without stacking `ItemCount`, supports splitting by uses, and preserves full trade value.
- **Optional Perishable Stacking (off by default)**: Supports 4 shelf-life merge rules (`WeightedAverage`, `Shortest`, `Longest`, `Within1Day`), including cross-fridge `TimeScale` conversion.
- **Weight Ratio & Zero Drift**: Scales actual item weight (`0.0–4.0`, default `1.0`) with live player backpack, storage container, and UI synchronization.
- **Dual Split Hotkeys & Auto-Consolidate**: Middle-click (`Mouse2`) to split 1 item/use, press `K` for a quantity modal (both rebindable), plus auto-merging across 8 non-trade sort buttons.
- **Downstream Safety**: Auto pre-splits 1 item when placing stacked ingredients into cooking/hotpot, fixes bartending stock/consumption, compressor single-item consumption, and brewing empty-bottle returns.

**Requirements / Install / Uninstall**
Survival Log (Steam AppID 4164790) + BepInEx 6 IL2CPP. Drop `SurvivalLog.ItemStack.dll` into `BepInEx\plugins\` and restart the game. Uninstall by removing the DLL: on next load, vanilla stack-split protection unpacks oversized stacks without losing items, and accumulated multi-use items keep their remaining uses.

**Configuration**
Config file: `BepInEx\config\com.local.survivallog.itemstack.cfg` (auto-generated on first launch, live-editable in ModCenter).

**Credits**
By Night (Douyin 166660371). Free for personal use. Do NOT re-upload or redistribute anywhere without permission.
