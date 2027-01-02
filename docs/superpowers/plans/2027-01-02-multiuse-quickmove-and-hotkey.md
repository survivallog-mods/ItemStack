# 三档右键快转 + ModCenter 通用组合键录制 实施计划

> **For agentic workers:** 按任务顺序执行，每个纯逻辑模块严格先写失败测试再实现，全部验证通过后统一编译 Release 并报告结果。

**Goal:** 给 `ModCenter` 增加通用 `type: "hotkey"` 组合键自动录制控件，并将 `ItemStack` 升级为三档右键移动（功能家具/交易/求援站移 1 个或 1 整份、烹饪/压制调味保持原版移 1 次、背包/普通柜子整堆移）、弹窗折合份数提示及任意合法组合键拆堆。

**Architecture:** `ModCenter` 侧新增纯规则与 Unity `Input` 采集状态机（`HotkeyRules.cs` + `HotkeyCapture.cs`），通过现有 `MC_*` 消息通道与 `panel.js` 协同并管理 `HotKey_SetEscBlock`；`ItemStack` 侧将整份规划与组合键解析抽为纯 C# 模块（`QuickMoveMath.cs`、`HotkeyBinding.cs`）纳入离线单测，再分别落地于 `FurnitureQuickMove.cs`、`TradeAndAidQuickMove.cs`、`SplitService.cs`、`SplitUiBridge.cs` 与前端脚本。

**Tech Stack:** C# (.NET 6 / BepInEx IL2CPP / HarmonyLib)、Vanilla JS (Vuplex WebView)、套件自带 `sdk\dotnet\dotnet.exe`。

**Spec:** [2027-01-02-multiuse-quickmove-and-hotkey-design.md](../specs/2027-01-02-multiuse-quickmove-and-hotkey-design.md)

## Global Constraints

- 严格遵守单文件行数上限（模块 ≤ 500 行、工具 ≤ 300 行），按职责拆分。
- 所有 `modcenter.json` 必须保存为 **UTF-8 无 BOM**。
- 所有新增 Harmony 钩子与游戏事件同步登记到对应仓的 `game-contract.json`。
- 禁止绑定 `Mouse0`/`Mouse1`（含组合键），录制期间按 `Esc` 不得关闭暂停菜单，不碰 `ItemManager.SplitItem`。
- 编译工具路径：`E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe`。

## Review Focus

1. 录制态按 `Esc` 同帧释放 `EscBlock` 导致暂停菜单被关闭 → 必须延迟 1 帧释放，并在 `MC_CLOSE` / 异常路径保证计数归零。
2. 交易页左栏满格时右键拆 1 份进货舱后取消/重置/关闭 → 临时 `skipBagPos` 实例必须自动合回原堆，不得叠格或残留在背包里。
3. 交易页点货舱退回最后 1 份时，原版 `ClickItemCore` 会将 `InstanceId` 移出 `GiveJson` → Postfix 必须及时合回源堆并刷新视图。
4. 多次品合并后的大体型活体在背包页/交易页打开拆分弹窗 → 前端必须走 `modalInfo` 从 C# 取 `ComputeLiveUnitUses`，避免按表读成 1 倍。
5. `Shift+K` 与 `shift + k` 冲突判定、旧 cfg 升级与非法配置值 → `HotkeyBinding` 规范化后再比较，非法值回退 `"None"` 不抛异常。

---

### Task 1: ModCenter 纯规则与清单透传（`HotkeyRules.cs` + `Meta/ThirdParty/Payload/ConfigBridge`）

**Files:**
- Create: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\HotkeyRules.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\Meta.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\ThirdParty.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\Payload.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\ConfigBridge.cs`
- Test: `E:\Game\Mod\survivallog-mods\ModCenter\.superpowers\sdd\2026-12-27-tree-select\selfcheck\Program.cs`（或新增独立 `hotkey` 离线自检）

- [ ] **Step 1:** 创建纯 C# `HotkeyRules.cs`：定义允许的主键白名单、规范化组合键串 `Format(ctrl, alt, shift, mainKey)`、解析校验 `Validate(mainKey, ctrl, alt, shift, allowMouse, allowCombo, conflictKeys, out canonical, out rejectReason)`、中文友好标签 `DisplayLabel(raw)`。
- [ ] **Step 2:** 在 `Meta.cs`、`ThirdParty.cs`、`Payload.cs`、`ConfigBridge.cs` 透传 `type: "hotkey"` 及可选字段 `allowMouse`（默认 `true`）、`allowCombo`（默认 `true`）、`conflictKeys`（`List<string>`）。
- [ ] **Step 3:** 在离线自检中验证 `modcenter.json` 解析 `type: "hotkey"`、JSON 序列化省略默认值、规范化/禁左右键/冲突键拒绝逻辑全部通过。

---

### Task 2: ModCenter C# 帧采集与前端 `hotkey` 控件（`HotkeyCapture.cs` + `ModCenterPlugin.cs` + `panel.js`）

**Files:**
- Create: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\HotkeyCapture.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\ConfigBridge.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\ModCenterPlugin.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\panel.js`
- Modify: `E:\Game\Mod\survivallog-mods\ModCenter\SurvivalLog.ModCenter\game-contract.json`

- [ ] **Step 1:** 实现 `HotkeyCapture.cs`：管理录制状态（token、allowMouse、allowCombo、conflictKeys、起始帧跳过标志、EscBlock 持有与延迟 1 帧释放计数）、`Tick()` 每帧扫修饰键预览与合法/拒绝按键并经 `ConfigBridge` 推送 `MC_HK_PREVIEW` / `MC_HK_CAPTURED` / `MC_HK_CANCEL` / `MC_HK_REJECT`。
- [ ] **Step 2:** 在 `ConfigBridge.HandleOutbox` 增加 `MC_HK_START` / `MC_HK_STOP` 路由并在 `MC_CLOSE` 自动调用 `HotkeyCapture.Stop()`；在 `ModCenterTicker.Update` 每帧调用 `HotkeyCapture.Tick()`。
- [ ] **Step 3:** 在 `panel.js` 增加 `hotkey` 控件 CSS 与渲染（友好按键胶囊 + 清空 `×` 按钮）、全屏透明捕获遮罩（拦截全部键盘/鼠标/滚轮穿透、含取消按钮与冲突错误提示）、以及 `MC_HK_*` 事件处理并复用 `MC_SET` 写回。
- [ ] **Step 4:** 更新 `ModCenter/game-contract.json` 登记 `HotKey_SetEscBlock`，用 `sdk\dotnet\dotnet.exe build -c Release` 验证编译零错误。

---

### Task 3: ItemStack 纯规则模块与 TDD 单测（`QuickMoveMath.cs` + `HotkeyBinding.cs` + `SplitMath`）

**Files:**
- Create: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\QuickMoveMath.cs`
- Create: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\HotkeyBinding.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\StackSettings.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack.Tests\SurvivalLog.ItemStack.Tests.csproj`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack.Tests\Program.cs`

- [ ] **Step 1:** 在 `SurvivalLog.ItemStack.Tests` 先补齐 `QuickMoveMath`（常规多次品整份/零头/整除、大体型活体 ×2、动态料理）、`HotkeyBinding`（单键/组合键/修饰键排序归一化/大小写/鼠标中侧键/禁左右键/冲突比对）及 `StackSettings` 组合键冲突退让测试用例并确认编译/运行红灯。
- [ ] **Step 2:** 实现 `QuickMoveMath.cs`、`HotkeyBinding.cs`，更新 `StackSettings.IsKeyConflict` 使用 `HotkeyBinding.Normalize`。
- [ ] **Step 3:** 运行 `SurvivalLog.ItemStack.Tests` 确认原有 + 新增全部绿灯。

---

### Task 4: ItemStack 功能家具右键移 1 整份（`FurnitureQuickMove.cs`）

**Files:**
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\FurnitureQuickMove.cs`

- [ ] **Step 1:** 对多次品使用 `QuickMoveMath.ResolveUnitUses` + `PlanMultiUseMove`：零头 `<= unitUses` 放行原快转整件移走；超 1 整份优先整份合入目标已有可合并堆，无整份堆时按整份重量校验负重并找空位新建 1 整份实例（`addNoPackage = src.NoPackage`），无空位时兜底部分合入已有堆，双向同步双方容器负重与 UI。
- [ ] **Step 2:** 验证编译无警告。

---

### Task 5: ItemStack 交易界面与求援站右键按 1 个 / 1 整份移动（`TradeAndAidQuickMove.cs`）

**Files:**
- Create: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\TradeAndAidQuickMove.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\ItemStackPlugin.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\game-contract.json`

- [ ] **Step 1:** 实现 `TradeAndAidQuickMove.cs`：
  - Hook `Reducer_Web_TradeUI.ClickItemCore`：左栏右键单次品/多次品先找 `GiveJson` 同源同类可合并堆原地加 1 份（省货舱格），否则在源容器拆 1 份（满格用 `skipBagPos: true` 并登记 `_tradeSplits`）交原版放入货舱（失败自动合回）；货舱右键挂账项逐份退回源堆（最后 1 份由原版移出并在 Postfix 自动合回），实体货舱项逐份移回左栏。
  - Hook `Reducer_Web_TradeUI.RA_Reset` / `RA_Close` / `RA_ClearUI` / `BackToRoster`：自动把不再 `GiveJson` 中的临时拆出件合回原堆（或归还空位），零叠格零残留。
  - Hook `AidPlatformManager.TryDepotList`：Prefix 拆 1 个 / 1 整份交原版上架，Finalizer 上架失败无损合回原堆。
- [ ] **Step 2:** 在 `ItemStackPlugin.Load()` 注册 `TradeAndAidQuickMove.Install(HarmonyInstance)`，同步登记所有新靶点到 `ItemStack/game-contract.json`。

---

### Task 6: ItemStack 弹窗份数提示 + 组合键配置与运行时触发 + 文档更新

**Files:**
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\SplitService.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\ItemStackConfig.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\SplitUiBridge.cs`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\itemstack.split.js`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\itemstack.split.modal.js`
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\modcenter.json`（UTF-8 无 BOM）
- Modify: `E:\Game\Mod\survivallog-mods\ItemStack\SurvivalLog.ItemStack\DESIGN.md`

- [ ] **Step 1:** `SplitService` 增加 `ResolveUnitUses` 统一处理大体型活体，用于 `ExecuteSplit` 与 `TryBuildModalInfoJson`。
- [ ] **Step 2:** `itemstack.split.js` 改为多次品弹窗统一走 `modalInfo`；移除前端主动发 `split`/`openModal` 的中键逻辑，仅在绑定含 `Mouse2` 时拦截中键默认行为防滚屏；`itemstack.split.modal.js` 标题补充折合份数提示（如 `当前 44 次 · 2 整份 + 14 次`）。
- [ ] **Step 3:** `ItemStackConfig.cs` 放开 `SplitOneKey`/`SplitPopupKey` 下拉白名单，改用 `HotkeyBinding` 规范化与冲突退让；`SplitUiBridge.cs` 用 `HotkeyBinding` 统一在 C# 主线程严格比对修饰键 + `Input.GetKeyDown` 触发所有快捷键（含 `Mouse2`/`Mouse3`/`Mouse4` 及组合键）。
- [ ] **Step 4:** 更新 `modcenter.json`（UTF-8 无 BOM）为两项快捷键加 `type: "hotkey"` 与 `conflictKeys` 及说明，更新 `DESIGN.md`。

---

### Task 7: 全量离线测试与两仓 Release 构建终验

- [ ] **Step 1:** 运行 `ItemStack` 全部离线单测（`dotnet run` on `SurvivalLog.ItemStack.Tests`），断言 `ALL GREEN`。
- [ ] **Step 2:** 运行 `ModCenter` 离线自检（含 `hotkey` 清单解析、Payload 序列化与 `HotkeyRules` 测试），断言 0 FAIL。
- [ ] **Step 3:** 使用套件自带 `sdk\dotnet\dotnet.exe` 分别 `Release` 构建 `SurvivalLog.ModCenter.csproj` 与 `SurvivalLog.ItemStack.csproj`，断言 0 Error；校验 `modcenter.json` 为 UTF-8 无 BOM；向用户汇总真实产物与实机验证步骤。
