# ADR 0004 — 拆分交互采用 WebView 内嵌弹窗与主线程原生构造拆堆

- **状态：** Proposed
- **日期：** 2026-12
- **决策人：** 作者 / ItemStack 设计评审

## 背景

*Survival Log* 的背包界面（`BackpackUI.html`）运行在 Vuplex WebView 的 iframe 中，具备四项硬技术事实（已由基线 `2026-12-25_27649819` 及 Builder-Check 反汇编复核确认）：

1. C# 侧无法通过 Unity 射线获知鼠标当前悬停在哪一个 HTML 物品格上；只有前端 DOM / Vue `tooltipState` 掌握悬停的 `itemId`。
2. WebView 预制体默认 `KeyboardEnabled = 0` 且 iframe 无 DOM 焦点，前端 `window.keydown` 收不到常规按键；游戏原版 `Q`/`L` 均由 C# 轮询按键通知前端读取悬停项。游戏已内置 `WebUILayer.SetKeyboardEnabled(bool)` 与 `HotKey_SetTextInputActive = 23008` 用于文本输入期间临时开放 WebView 键盘并屏蔽游戏热键。
3. 同仓库 `CookQueue` / `CabinetEverywhere` 实证：在 WebView 回调线程或 `WebUIVm.HandleCallback` 内直接修改 `ItemData` 会造成桥接重入死锁；手工克隆 `ItemData` 字段会导致共享数组指针与原生删物崩溃。
4. 反汇编复核暴露出原版两个便捷拆分入口不能直接照搬于背包同容器拆分：① `ItemManager.SplitItem`（`0x368A770`）专为灶台预拆编写，硬编码 `skipBagPos = true`（叠在源格不寻空位）、`noPackage = true`（导致丢空瓶且破坏合堆一致）并丢弃 `TimeLeftFrac`/`OriginalTimeLeft`；② `ItemManager.TrySplitStackTo`（`0x36953A0`）未排除同容器拆分（`fromOwnerId == toOwnerId`）的超重检查且硬编码 `count * cfg.weight`，近满负重拆堆会误报超重。

## 决策

1. **交互分层（WebView 注入 + C# 按键桥）**：向 `BackpackUI` 注入单份内嵌脚本 `itemstack.split.js`（沿用 `CookQueueUi` / `RailUi` 幂等 Bootstrap 注入 + `drain()` 轮询协议）。前端负责追踪悬停物品、在捕获阶段拦截鼠标中键（默认拆 1 键），并在鼠标旁渲染游戏暗色卡片风格的内嵌拆分数量弹窗（滑条 + 数字输入框 + 预设按钮 + 确认/取消）；C# 负责轮询键盘拆分键（默认 `K`）触发前端弹窗，并在弹窗打开/关闭及背包隐藏时成对托管 `WebUILayer.SetKeyboardEnabled` 与 `HotKey_SetTextInputActive`。不尝试 Hook 位于未导出闭包内的原生 `planSmartDrop` / `canMergePreview`（常规容器原生已显示绿框）。
2. **数据执行（主线程串行 + 原生空位与 21 参 `AddItem` 构造）**：前端所有操作仅推入指令队列，由 C# `drain()` 转入 `ConcurrentQueue<string>` 并在 Unity 主线程 `Update` 串行消费。拆堆（统一覆盖 `ItemCount` 与 `UseTimes`）不调用带副作用的 `SplitItem` 或会误报超重的 `TrySplitStackTo`，也不手工克隆字段，而是组合调用官方 **`TryFindStackSplitPos`**（同容器寻空位，满格发 `Text_ItemManager_BagNoSpace` 中止）→ 在 `_suppressAutoStackForSplit = true`（`try/finally` 同时压制 `CountStack` 与 `UseTimesMerge` 自动回吸）保护下调用官方 **21 参 `ItemManager.AddItem(...)`** 构造完整新实例（保留 `NoPackage`、`OriginalTimeLeft`、`InstanceVD` 等属性并复制 `TimeLeftFrac`）→ 调用官方 **`DecreaseItemCount`** 或 **`SetUseTimes`**（并对齐双方 `MaxUseTimes`）→ 通过 `AddOrNotifyItem(3002)` / `SyncSingleBag` 刷新界面。交易界面（`TradeUI`）与工作台虚拟抽屉（`IsSyntheticBagOwner`）一律禁用。

## 理由

- **画风、缩放与输入焦点完全原生化：** 内嵌在 `BackpackUI` 同一 DOM 上下文与 `viewportZoom` 下，视觉统一、无跨层穿透；复用原版 `SetKeyboardEnabled` + `HotKey_SetTextInputActive` 后，支持滑条/按钮与键盘直接输入数字 + Enter/Esc，且绝不误触快捷栏 `1–9`。
- **复用仓库已验证稳定通道：** `CookQueue`、`CraftQueue`、`CabinetEverywhere` 均长期验证「Bootstrap JS 注入 + `drain()` 队列 + 主线程消费」，重入风险为零。
- **零克隆、零污染、零误报超重：** 用官方 `TryFindStackSplitPos` + 21 参 `AddItem` + `DecreaseItemCount`/`SetUseTimes` 统一拆数量与拆次数，既规避了 `SplitItem` 的坐标重叠与 `noPackage = true` 污染，也彻底绕开了 `TrySplitStackTo` 同容器近满负重误报超重的问题。

## 权衡

| 收益 | 代价 |
| :--- | :--- |
| 拆分弹窗与原版背包视觉、缩放、输入体验浑然一体 | 需维护轻量前端脚本 `itemstack.split.js` 对 `BackpackUI` DOM 结构的兼容 |
| 统一拆数量与拆次数路径，无 `noPackage` 污染、无同容器误报超重、无字段克隆风险 | 需在 `SplitService` 中显式传递 21 参 `AddItem` 的全部实例属性，若游戏后续给 `ItemData` 新增独立属性字段需同步补传 |
| 复用官方文本输入焦点锁，键盘输数字不穿键 | 必须在弹窗关闭、Esc、界面切走、异常退出全路径兜底复位 `KeyboardEnabled=false` |

## 影响

- 严禁在 `ExecuteJavaScript` 回调或 `WebUIVm.HandleCallback` 内直接修改任何游戏状态；所有变更必须经 `ConcurrentQueue<string>` 回到主线程。
- 必须在 `BackpackUI` 隐藏或每帧检查中增加守护：一旦检测到背包不可见而 `_modalFocusHeld == true`，立即强制复位 `SetKeyboardEnabled(false)` 与 `HotKey_SetTextInputActive(false)`。
- 拆堆调用 21 参 `AddItem` 必须用 `try/finally` 包裹 `_suppressAutoStackForSplit`，且该标志必须同时屏蔽 `TryAddItemToBag` / `AddItem` 的 `CountStack` 与 `UseTimesMerge` 自动合并分支。

## 备选方案

- **直接调用原版 `SplitItem` 与 `TrySplitStackTo` 并外包补丁修副作用：** 需同时压制 `TryGetTargetBagConfig` 的负重检查、事后修补 `NoPackage`/`TimeLeftFrac`/`OriginalTimeLeft` 并重排 `SplitItem` 叠在源格的坐标，补丁层层套娃、更脆弱。
- **Unity IMGUI / UGUI 绘制独立拆分弹窗：** 仍省不掉前端 JS 注入（拿不到悬停 `itemId` 与中键事件），反而引入双层坐标换算、高分屏模糊与键盘抢焦点。
- **无弹窗、纯多套快捷键分档拆：** 违背作者明确要求的「一个弹窗选择拆分数量、一个点一次拆分一个」，且占用过多空闲快捷键。

## 重新评估的触发条件

- 游戏大版本重构 `BackpackUI`，彻底移除 Vuplex WebView 改用 Unity UGUI 渲染背包（届时前端注入层整体替换为 UGUI 悬停与原生弹窗，`SplitService` 保持不变）。
- 游戏更新后官方新增了支持同容器零重误判、保留 `NoPackage`/`TimeLeftFrac` 且兼容 `UseTimes` 的原生背包拆分 API。
- 游戏版本给 `ItemData`/`ItemSave` 新增需拆堆继承的新字段（核对 `moddeps.json` 21 参 `AddItem` 签名变更即可触发）。

## 参考

- [ItemStack 设计文档](../superpowers/specs/2026-12-30-itemstack-design.md) §3.2、§3.5、§5.7
- `CookQueue/SurvivalLog.CookQueue/CookQueueUi.cs`、`CabinetEverywhere/SurvivalLog.CabinetEverywhere/RailUi.cs`
