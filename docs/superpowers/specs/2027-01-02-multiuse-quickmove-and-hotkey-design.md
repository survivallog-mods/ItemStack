# 设计方案：三档右键按整份快转（功能家具 / 交易 / 求援）+ ModCenter 通用组合键录制（最终定稿）

> 涉及仓库：`SurvivalLog.ModCenter`（新增通用快捷键录制控件）+ `SurvivalLog.ItemStack`（功能家具/交易/求援右键按 1 个或 1 整份移动、拆分弹窗份数提示、组合键拆分）

---

## 一页大白话摘要

### 做什么
1. **三档右键移动规则（ItemStack）**：
   - **第 1 档（保持原版移 1 次，零改动）**：烹饪锅、电火锅、压制机调味料槽，完全不改，不碰 `SplitItem`。
   - **第 2 档（右键单次移 1 个 / 1 整份）**：
     - **10 类功能家具**（养殖家具含升级待交、鼠笼、酿酒桶、粉碎机、压制机主槽放入、染缸、饲料机、调酒台、温室建造、宠物食盆）：单次品移 1 个，多次品移 **1 整份**（如维修零件 `15/15`、燕麦片 `10/10`、大体型活体 1 整只 2 倍次数；不足 1 份的零头整件移走；乱炖等动态多次料理整碗移入）。
     - **无人机交易界面（`TradeUI`）**：左栏 → 货舱右键移 1 个 / 1 整份，连点自动叠进货舱同一格（省货舱格子）；货舱 → 左栏右键每次退回 1 个 / 1 整份并自动合回左栏；左栏满格也能正常操作，取消交易/重置/关闭时自动合回原堆绝不叠格。
     - **求援站（`AidDepot`）**：右键上架单次品或多次品时，同样每次只上架 **1 个 / 1 整份**（上架失败自动无损合回原堆）。
   - **第 3 档（保持整堆移动）**：背包、普通柜子、冰箱、无人机站、垃圾桶等纯储物/弃置容器。
2. **拆分弹窗补充折合份数提示（ItemStack）**：
   - 格子角标保持原版 `44/45` 不变；拆分弹窗对超过 1 整份的多次品在标题里补充折合份数（如 `当前 44 次 · 2 整份 + 14 次`），背包页与交易页的大体型活体统一回 C# 计算准确单份次数；拆 1 快捷键（默认中键）对多次品保持拆 1 次。
3. **通用快捷键录制控件 + 组合键自定义（ModCenter + ItemStack）**：
   - `ModCenter` 新增通用 `type: "hotkey"` 录制控件：点击按键框进入录制态，自动识别任意键盘单键、鼠标中键/侧键（`Mouse2`/`Mouse3`/`Mouse4`）及 `Ctrl`/`Shift`/`Alt` 组合键；按 `Esc` 仅取消录制不关闭暂停菜单与 ModCenter；按到禁止键（左/右键含组合）或冲突键（`Q`/`B`/`L`/`Tab`/`1~6` 等）时提示具体冲突并保持录制态重录。
   - `ItemStack` 接入该控件，支持任意合法单键与组合键拆堆，全部在 C# 主线程统一判定，零竞态、零串键。

### 不做什么
- **不改**多次使用物品底层存储模式（保持安全的 `UseTimes` 累加）。
- **不碰**烹饪锅/电火锅/压制机调味料槽及 `ItemManager.SplitItem`。
- **不改**背包、普通柜子、无人机站、垃圾桶的整堆右键逻辑；**不改**中键拆 1 对多次品拆 1 次的粒度。
- **不允许**绑定鼠标左键（`Mouse0`）与鼠标右键（`Mouse1`，含组合键），不额外 Hook `HotKeyManager` 吞键。

### 你操作什么会看到什么
- 在酿酒桶、粉碎机、压制机主槽、食盆等功能家具界面，对着 `45/45` 维修零件右键 → 直接移 1 整份 `15/15`（带包装返空瓶），原堆变 `30/30`；剩 `7/15` 零头时整件移走。
- 在无人机交易界面，对着左栏 `99` 个木头或 `45/45` 维修零件连点 3 下右键 → 中间货舱只占 **1 格**，显示 `x3` 或 `45/45`；右键点货舱物品每次退回 1 个 / 1 整份自动合回左栏；点重置或关闭交易自动无损归还。
- 在求援站对着 `99` 个材料或 `45/45` 维修零件右键 → 每次上架 1 个 / 1 整份，不把整堆全上光。
- 对着 `44/45` 维修零件按自定义组合键打开拆分弹窗 → 标题显示 `拆分：维修零件 (当前 44 次 · 2 整份 + 14 次)`。
- 在「Mod 管理中心 → 物品堆叠 → 背包拆分」点击快捷键框 → 按住修饰键实时预览 `Shift + …`，按下按键自动保存，冲突键明确提示重录，按 `Esc` 仅取消录制。

---

## 一、模块 A：`ModCenter` 通用快捷键录制控件（`type: "hotkey"`）

1. **清单协议（`mcSpec 3` 增量扩展，向后兼容）**：
   - 绑定 `ConfigEntry<string>` 的项可声明 `"type": "hotkey"`，可选 `allowMouse`（默认 `true`）、`allowCombo`（默认 `true`）、`conflictKeys`（`string[]`，冲突主键名单）。
   - 旧版 ModCenter 自动降级为普通文本框（`t: "str"`），不报错不隐藏。
2. **键位规范与校验（`HotkeyCapture.cs` + `HotkeyRules.cs` 纯函数）**：
   - 格式：`[Ctrl+][Alt+][Shift+]<MainKey>`，空为 `"None"`；修饰键固定顺序 `Ctrl` → `Alt` → `Shift`。
   - 允许主板键：`A`–`Z`、`Alpha0`–`Alpha9`、`Keypad0`–`Keypad9`、`F1`–`F12`、常用符号/导航键、及 `allowMouse=true` 时的 `Mouse2`/`Mouse3`/`Mouse4`。
   - 明确拒绝并提示重录：所有 `Mouse0`/`Mouse1`（含组合键）、Win/Command 键、`allowCombo=false` 时的修饰组合、命中 `conflictKeys` 的主键（不论是否带修饰键）。
   - `Escape` 取消录制；单按修饰键仅推送实时预览 `Ctrl + …`。
3. **C# 帧采集与防穿透**：
   - 进入录制态调用 `EventDispatcherTools.NotifyGlobal(EnumNotify_HotKey.HotKey_SetEscBlock, true)`，退出/取消录制后**延迟 1 帧**释放（`false`），防止在局内暂停菜单按 `Esc` 误关菜单与 ModCenter；`MC_CLOSE` 兜底成对释放。
   - 前端录制期间挂全屏透明捕获遮罩（屏蔽 `keydown`/`mousedown`/`mouseup`/`click`/`auxclick`/`contextmenu`/`wheel` 透传），遮罩卡片提供「取消录制」按钮；控件旁提供 `×` 清空按钮直接写 `"None"`。
   - 消息流：`MC_HK_START` / `MC_HK_STOP` → `MC_HK_PREVIEW` / `MC_HK_CAPTURED` / `MC_HK_CANCEL` / `MC_HK_REJECT`；捕获后前端复用 `MC_SET` 写回 cfg。

---

## 二、模块 B：`ItemStack` 三档右键快转 + 弹窗份数提示 + 组合键拆分

1. **纯算法层（均纳入 `SurvivalLog.ItemStack.Tests` 离线单测）**：
   - `QuickMoveMath.cs`：
     - `ResolveUnitUses(cfgUseTimes, itemMaxUseTimes, isLiveAnimal, animalTraits)`：活体用 `ComputeLiveUnitUses`，常规多次品用 `cfgUseTimes`，动态多次品用 `itemMaxUseTimes`。
     - `PlanMultiUseMove(itemUseTimes, unitUses)`：若 `itemUseTimes <= unitUses` 返回 `ShouldSplit = false`（整件移）；否则拆 `MoveUses = unitUses`、`RemainingUses = itemUseTimes - unitUses`、`NewMaxUses = unitUses`、`SrcMaxUses = Math.Max(unitUses, RemainingUses)`。
   - `HotkeyBinding.cs`：规范化解析组合键串、同口径合法性校验、`IsConflict` 规范串比对。
2. **功能家具右键移 1 整份（`FurnitureQuickMove.cs`）**：
   - 10 类功能家具双向右键多次品走 `QuickMoveMath.PlanMultiUseMove`：整份优先合入目标已有可合并堆，否则按整份重量校验负重并找空位新建 1 整份实例（`addNoPackage = src.NoPackage` 继承包装），无空位时兜底部分合入已有堆；零头 `<= unitUses` 放行原快转整件移走。
3. **交易界面 & 求援站按 1 个 / 1 整份移动（新增 `TradeAndAidQuickMove.cs`）**：
   - **`Reducer_Web_TradeUI.ClickItemCore(string, string, bool, State_Web_TradeUI)`**：
     - `rightClick == true && fromGrid == "bag"`（左栏 → 货舱）：
       - 单次品（`ItemCount > 1`）或超 1 整份多次品（`UseTimes > unitUses`）：
         1. 先扫描当前 `GiveJson` 中已有待送出项，若存在同源容器、同配置、可合并且未达堆叠上限的实例 `existingDst`，直接把 1 个 / 1 整份合并到 `existingDst`（不新占货舱格），同步负重与 `Refresh(state)`；
         2. 否则在源容器拆出 1 个 / 1 整份的新实例 `splitItem`（源容器有空位放空位，满格用 `skipBagPos: true` 并记入 `_tradeSplits[splitId] = (srcId, usedSkipPos)`），改传 `itemKey = splitItem.InstanceId.ToString()` 放行给原版 `ClickItemCore`；若原版未将其纳入 `GiveJson`（货舱满/禁售/不收），在 Postfix/Finalizer 无损合回源件。
     - `rightClick == true && fromGrid == "drone"`（货舱 → 左栏）：
       - 挂账项（`entry.o != state.DroneOwnerId`）：若 `ItemCount > 1` 或超 1 整份，直接退回 1 个 / 1 整份合回源容器原堆（或同类堆/空位），仅剩 1 份时放行原版移除出 `GiveJson` 并在 Postfix 将 `_tradeSplits` 临时拆出件自动合回原堆；
       - 实体货舱项（`entry.o == state.DroneOwnerId`）：超过 1 个 / 1 整份时直接转移 1 个 / 1 整份到左栏当前目标容器并刷新交易视图，最后 1 份放行原版 `MoveHoldItemToLeft`。
     - 生命周期收尾守卫（`RA_Reset`、`RA_Close`、`RA_ClearUI`、`BackToRoster`）：清理已不再 `GiveJson` 中的 `_tradeSplits` 临时拆出件，自动合回源件（源件不存在时寻空位落格），彻底杜绝叠格与碎片。
   - **`AidPlatformManager.TryDepotList(long, int)`**：
     - Prefix 对 `ItemCount > 1` 或超 1 整份多次品用 `skipBagPos: true` 拆出 1 个 / 1 整份并替换 `__0` 放行原版上架；Finalizer 若原版返回 `false`（上架失败），无损合回源件并同步背包。
   - 以上新 Hook 全部登记到 `ItemStack/game-contract.json`。
4. **弹窗份数提示与大体型活体统一口径（`SplitService.cs` + `itemstack.split.js` + `itemstack.split.modal.js`）**：
   - `SplitService.ResolveUnitUses` 统一处理普通多次品与大体型活体（`ComputeLiveUnitUses`），供 `ExecuteSplit` 与 `TryBuildModalInfoJson` 共用；
   - `BackpackUI` / `TradeUI` 多次品弹窗改走 `modalInfo` 取准确 `singleUses`；
   - `itemstack.split.modal.js` 标题对超过 1 整份多次品显示 `当前 N 次 · X 整份` 或 `当前 N 次 · X 整份 + Y 次`。
5. **组合键拆分与配置接入（`ItemStackConfig.cs` + `StackSettings.cs` + `SplitUiBridge.cs` + `itemstack.split.js` + `modcenter.json`）**：
   - 移除 `SplitOneKey` / `SplitPopupKey` 的下拉白名单限制，在 `modcenter.json` 声明 `type: "hotkey"` 与 `conflictKeys`；
   - 所有快捷键（键盘单键/组合键、`Mouse2`/`Mouse3`/`Mouse4` 及组合键）全部由 C# `SplitUiBridge.PollHotKeys` 严格比对修饰键触发；前端仅在绑定含 `Mouse2` 时拦截 `button === 1` 防浏览器中键滚屏。
