using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Show;
using GameCore.HotUpdate.ReduxUI;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace SurvivalLog.ItemStack;

internal static class SplitUiBridge
{
    private static readonly string[] ScriptParts =
    {
        "SurvivalLog.ItemStack.itemstack.split.js",
        "SurvivalLog.ItemStack.itemstack.split.modal.js"
    };
    private const int MaxCommandsPerFrame = 8;
    private const float PollIntervalVisibleSec = 0.06f;
    private const float PollIntervalHiddenSec = 1.0f;
    private const float InjectCooldownSec = 1.0f;
    private const float CallbackTimeoutSec = 1.5f;

    private readonly record struct SplitCmd(string Op, long ItemId, int Qty, bool Active);
    private readonly record struct PollPacket(int Seq, string Raw);

    private static readonly Il2CppSystem.Type[] SplitUiTypes =
    {
        Il2CppType.From(typeof(WebUI_BackpackUI)),
        Il2CppType.From(typeof(WebUI_Cooking)),
        Il2CppType.From(typeof(WebUI_Husbandry)),
        Il2CppType.From(typeof(WebUI_RatCage)),
        Il2CppType.From(typeof(WebUI_Brew)),
        Il2CppType.From(typeof(WebUI_Dye)),
        Il2CppType.From(typeof(WebUI_Shredder)),
        Il2CppType.From(typeof(WebUI_Compressor)),
        Il2CppType.From(typeof(WebUI_FeedMill)),
        Il2CppType.From(typeof(WebUI_FuelGenerator)),
        Il2CppType.From(typeof(WebUI_Heater)),
        Il2CppType.From(typeof(WebUI_ToolTable)),
        Il2CppType.From(typeof(WebUI_DroneHub)),
        Il2CppType.From(typeof(WebUI_TrashCan)),
        Il2CppType.From(typeof(WebUI_GreenhouseBuild)),
        Il2CppType.From(typeof(WebUI_HusbandryUpgrade)),
        Il2CppType.From(typeof(WebUI_TrapPanel)),
        Il2CppType.From(typeof(WebUI_DailyFert)),
        Il2CppType.From(typeof(WebUI_AidDepot)),
        Il2CppType.From(typeof(WebUI_MaterialRack))
    };
    private static readonly Il2CppSystem.Type ShopUiType = Il2CppType.From(typeof(WebUI_ShopUI));
    private static readonly ConcurrentQueue<PollPacket> _pollInbox = new();
    private static readonly ConcurrentQueue<string> _bridgeInbox = new();
    private static readonly Queue<SplitCmd> _cmdQueue = new();
    private static readonly HashSet<string> _warned = new();

    private static string _bootstrap;
    private static IntPtr _lastWebPtr;
    private static bool _bootstrapTried, _live, _injectedLogged, _configPushed, _multiUseMapReady;
    private static bool _modalFocusHeld, _wasBackpackVisible, _jsUiStateSeen;
    private static int _jsUiState, _nextPollSeq, _modalFocusPollSeq;
    private static int _cbInFlight, _inFlightPollSeq, _ackPending;
    private static float _cbSentAt, _nextPollTime, _nextInjectTime;

    private static volatile bool _configDirty = true;
    private static volatile bool _pendingTradeRefresh;
    private static Il2CppSystem.Action<string> _ackCb, _pollCb;

    internal static void MarkConfigDirty() => _configDirty = true;
    internal static void RequestTradeRefresh() => _pendingTradeRefresh = true;
    internal static void EnqueueBridgeMessage(string msg)
    {
        if (!string.IsNullOrEmpty(msg)) _bridgeInbox.Enqueue(msg);
    }

    internal static void Tick()
    {
        try
        {
            if (_pendingTradeRefresh)
            {
                _pendingTradeRefresh = false;
                if (StackMergeHelper.IsTradeUiActive())
                {
                    try { Ac_TradeUI_RefreshBag.SendAction(); } catch { }
                }
            }
            var s = ItemStackConfig.Snapshot();
            var layer = GetWebUILayer();
            var web = GetWebView(layer);
            bool isBackpackVisible = IsBackpackVisible();

            CheckWebViewLifecycle(web, layer);
            ConsumeAsyncSignals(layer);
            DrainPendingCommands(isBackpackVisible, s.Enabled, web, layer);
            EnforceFocusWatchdog(isBackpackVisible, s.Enabled, web, layer);

            if (web == null) { _wasBackpackVisible = isBackpackVisible; return; }

            if (isBackpackVisible && !_wasBackpackVisible)
            {
                if (!SplitMessageBridge.Installed) _jsUiStateSeen = false;
                _nextPollTime = 0f;
                if (!_multiUseMapReady) _configDirty = true;
            }
            _wasBackpackVisible = isBackpackVisible;

            if (_live && (_configDirty || !_configPushed)) PushConfig(web, in s);
            if (s.Enabled && isBackpackVisible && _live && !_modalFocusHeld && !IsGameTextInputActive(layer))
                PollHotKeys(web, in s);

            float now = Time.unscaledTime;
            if (SplitMessageBridge.Installed)
            {
                if (!_live && now >= _nextInjectTime)
                {
                    _nextInjectTime = now + InjectCooldownSec;
                    TryInjectBootstrap(web, now);
                }
                return;
            }

            if (!CanStartCallback(now)) return;

            if (_live && now >= _nextPollTime)
            {
                _nextPollTime = now + ((isBackpackVisible || _modalFocusHeld) ? PollIntervalVisibleSec : PollIntervalHiddenSec);
                TryPoll(web, now);
            }
            else if (!_live && now >= _nextInjectTime)
            {
                _nextInjectTime = now + InjectCooldownSec;
                TryInjectBootstrap(web, now);
            }
        }
        catch (Exception e) { WarnOnce("tick", "Tick 异常：" + e.Message); }
    }

    private static bool CanStartCallback(float now)
    {
        if (Volatile.Read(ref _cbInFlight) == 0) return true;
        if (now - _cbSentAt < CallbackTimeoutSec) return false;
        Interlocked.Exchange(ref _cbInFlight, 0);
        return true;
    }

    private static void CheckWebViewLifecycle(Vuplex.WebView.IWebView web, WebUILayer layer)
    {
        IntPtr ptr = web != null ? web.Pointer : IntPtr.Zero;
        if (ptr == _lastWebPtr) return;

        _lastWebPtr = ptr;
        _live = _configPushed = _jsUiStateSeen = false;
        _configDirty = true;
        _jsUiState = 0;
        _nextPollSeq++;
        _nextInjectTime = _nextPollTime = 0f;
        Interlocked.Exchange(ref _cbInFlight, 0);
        if (_modalFocusHeld) SetModalFocus(false, layer, "WebView重建");
    }

    private static void ConsumeAsyncSignals(WebUILayer layer)
    {
        while (_bridgeInbox.TryDequeue(out var msg)) HandleBridgeMessage(msg, layer);

        if (Interlocked.Exchange(ref _ackPending, 0) > 0)
        {
            MarkBridgeLive();
        }

        while (_pollInbox.TryDequeue(out var pkt)) HandlePollPacket(pkt);
    }

    private static void MarkBridgeLive()
    {
        _live = true;
        _configPushed = false;
        _configDirty = true;
        if (!_injectedLogged)
        {
            _injectedLogged = true;
            ItemStackPlugin.Log?.LogInfo("[ItemStack] 背包拆分脚本已注入 WebView");
            ItemStackTrace.Write("split script injected");
        }
    }

    private static void HandleBridgeMessage(string msg, WebUILayer layer)
    {
        if (msg == "reload")
        {
            _cmdQueue.Clear();
            _live = _configPushed = _jsUiStateSeen = false;
            _jsUiState = 0;
            _configDirty = true;
            _nextInjectTime = 0f;
            if (_modalFocusHeld) SetModalFocus(false, layer, "Root重载");
            return;
        }
        if (msg == "ready")
        {
            _jsUiStateSeen = false;
            _jsUiState = 0;
            MarkBridgeLive();
            return;
        }
        if (msg.StartsWith("ui:", StringComparison.Ordinal) && msg.Length >= 4)
        {
            int st = msg[3] == '2' ? 2 : (msg[3] == '1' ? 1 : 0);
            _jsUiStateSeen = true;
            _jsUiState = st;
            if (st == 0)
            {
                _live = _configPushed = false;
                _configDirty = true;
            }
            return;
        }
        if (msg.StartsWith("cmd:", StringComparison.Ordinal))
        {
            ParseRawBatch(msg.Substring(4));
        }
    }

    private static void HandlePollPacket(PollPacket pkt)
    {
        string raw = UnquoteVuplexString(pkt.Raw);
        int state = !string.IsNullOrEmpty(raw) ? (raw[0] == '2' ? 2 : (raw[0] == '1' ? 1 : 0)) : 0;
        if (state == 0)
        {
            if (!_modalFocusHeld || pkt.Seq >= _modalFocusPollSeq) { _jsUiStateSeen = true; _jsUiState = 0; }
            _live = _configPushed = false;
            _configDirty = true;
            return;
        }

        if (!_modalFocusHeld || pkt.Seq >= _modalFocusPollSeq) { _jsUiStateSeen = true; _jsUiState = state; }
        if (raw.Length > 2 && raw[1] == ':') ParseRawBatch(raw.Substring(2));
    }

    private static void DrainPendingCommands(bool isBackpackVisible, bool enabled, Vuplex.WebView.IWebView web, WebUILayer layer)
    {
        int executed = 0;
        while (executed < MaxCommandsPerFrame && _cmdQueue.Count > 0)
        {
            var cmd = _cmdQueue.Dequeue();
            executed++;
            if (cmd.Op == "focus")
            {
                if (cmd.Active && (!isBackpackVisible || !enabled))
                {
                    if (_modalFocusHeld) SetModalFocus(false, layer, "弹窗焦点被拒");
                    Exec(web, "window.__ITEMSTACK__&&__ITEMSTACK__.closeModal()");
                }
                else SetModalFocus(cmd.Active, layer, null);
            }
            else if (cmd.Op == "split" && enabled)
            {
                SplitService.ExecuteSplit(cmd.ItemId, cmd.Qty);
            }
            else if (cmd.Op == "modalInfo" && enabled && isBackpackVisible && web != null)
            {
                string json = SplitService.TryBuildModalInfoJson(cmd.ItemId);
                if (!string.IsNullOrEmpty(json))
                    Exec(web, "window.__ITEMSTACK__&&__ITEMSTACK__.openModalWithInfo(" + json + ")");
            }
        }
    }

    private static void EnforceFocusWatchdog(bool isBackpackVisible, bool enabled, Vuplex.WebView.IWebView web, WebUILayer layer)
    {
        if (!_modalFocusHeld) return;
        bool jsHidden = _jsUiStateSeen && _jsUiState != 2;
        if (!enabled || !isBackpackVisible || web == null || !_live || jsHidden)
        {
            string reason = !enabled ? "开关关闭" : (!isBackpackVisible ? "背包关闭" : (jsHidden ? "JS不可见" : "WebView离线"));
            SetModalFocus(false, layer, "看门狗强制归还(" + reason + ")");
            Exec(web, "window.__ITEMSTACK__&&__ITEMSTACK__.closeModal()");
            return;
        }
        try { if (layer != null && !layer.IsKeyboardEnabled) layer.SetKeyboardEnabled(true); } catch { }
    }

    private static void SetModalFocus(bool active, WebUILayer layer, string reason)
    {
        if (_modalFocusHeld == active) return;
        _modalFocusHeld = active;
        if (active && !SplitMessageBridge.Installed)
        {
            _modalFocusPollSeq = _nextPollSeq + 1;
            _jsUiStateSeen = false;
        }

        try { layer?.SetKeyboardEnabled(active); }
        catch (Exception e) { WarnOnce("kb", "SetKeyboardEnabled 异常：" + e.Message); }
        try { EventDispatcherTools.NotifyGlobal(EnumNotify_HotKey.HotKey_SetTextInputActive, active); }
        catch (Exception e) { WarnOnce("hotkey", "HotKey_SetTextInputActive 异常：" + e.Message); }
        try { EventDispatcherTools.NotifyGlobal(EnumNotify_Camera.SetKeyboardMoveBlock, active); }
        catch (Exception e) { WarnOnce("cam", "SetKeyboardMoveBlock 异常：" + e.Message); }

        if (!string.IsNullOrEmpty(reason)) ItemStackTrace.Write("[焦点守卫] " + reason);
    }

    private static void PollHotKeys(Vuplex.WebView.IWebView web, in StackSettings s)
    {
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

        if (IsBindingTriggered(s.SplitPopupKey, ctrl, alt, shift))
        {
            Exec(web, "window.__ITEMSTACK__&&__ITEMSTACK__.openModal()");
            _nextPollTime = 0f;
            return;
        }
        if (IsBindingTriggered(s.SplitOneKey, ctrl, alt, shift))
        {
            Exec(web, "window.__ITEMSTACK__&&__ITEMSTACK__.triggerSplitOne()");
            _nextPollTime = 0f;
        }
    }

    private static bool IsBindingTriggered(string raw, bool ctrl, bool alt, bool shift)
    {
        var b = HotkeyBinding.Parse(raw);
        if (!b.Valid || b.IsNone) return false;
        if (b.Ctrl != ctrl || b.Alt != alt || b.Shift != shift) return false;
        return Enum.TryParse<KeyCode>(b.MainKeyName, false, out var kc) && kc != KeyCode.None && Input.GetKeyDown(kc);
    }

    private static bool IsGameTextInputActive(WebUILayer layer)
    {
        try
        {
            var hkm = BaseSingleton<BattleShowWorld>.IsInstanceCreated ? BaseSingleton<BattleShowWorld>.Instance?._HotKeyManager : null;
            if (hkm != null && (hkm._isTextInputActive || hkm._isInputDisabled)) return true;
            if (layer != null && layer.IsKeyboardEnabled) return true;
        }
        catch { }
        return false;
    }

    private static bool IsBackpackVisible()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return false;
            var rus = BaseSingleton<ReduxUISystem>.Instance;
            if (rus == null) return false;
            if (rus.IsUIActive(ShopUiType))
            {
                var shopSt = rus.GetStateByUI(ShopUiType);
                if (shopSt == null || !shopSt.IsClearedByClearUI) return false;
            }
            if (StackMergeHelper.IsTradeUiActive())
                return StackMergeHelper.IsTradeUiReadyForSplit();
            for (int i = 0; i < SplitUiTypes.Length; i++)
            {
                var t = SplitUiTypes[i];
                if (!rus.IsUIActive(t)) continue;
                var st = rus.GetStateByUI(t);
                if (st == null || !st.IsClearedByClearUI) return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static void PushConfig(Vuplex.WebView.IWebView web, in StackSettings s)
    {
        var defaults = SplitService.BuildMultiUseDefaultsMap();
        if (defaults.Count > 0) _multiUseMapReady = true;

        var oneBind = HotkeyBinding.Parse(s.SplitOneKey);
        var popupBind = HotkeyBinding.Parse(s.SplitPopupKey);
        bool suppressMid = oneBind.IsMiddleMouse || popupBind.IsMiddleMouse;

        var sb = new StringBuilder(256 + defaults.Count * 10);
        sb.Append("{\"enabled\":").Append(s.Enabled ? "true" : "false")
          .Append(",\"allowMultiUse\":").Append(s.AllowMultiUseMerge ? "true" : "false")
          .Append(",\"suppressMiddleScroll\":").Append(suppressMid ? "true" : "false")
          .Append(",\"multiUseDefaults\":{");
        bool first = true;
        foreach (var kv in defaults)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(kv.Key).Append("\":").Append(kv.Value);
        }
        sb.Append("}}");

        Exec(web, "window.__ITEMSTACK__&&__ITEMSTACK__.setConfig(" + sb + ")");
        _configDirty = false;
        _configPushed = true;
    }

    private static void TryPoll(Vuplex.WebView.IWebView web, float now)
    {
        _pollCb ??= Cb(OnPoll);
        Volatile.Write(ref _inFlightPollSeq, ++_nextPollSeq);
        _cbSentAt = now;
        Interlocked.Exchange(ref _cbInFlight, 1);
        try { web.ExecuteJavaScript("window.__ITEMSTACK__?__ITEMSTACK__.poll():\"0\"", _pollCb); }
        catch (Exception e) { Interlocked.Exchange(ref _cbInFlight, 0); WarnOnce("poll", "轮询异常：" + e.Message); }
    }

    private static void TryInjectBootstrap(Vuplex.WebView.IWebView web, float now)
    {
        if (!_bootstrapTried) { _bootstrapTried = true; _bootstrap = ReadBootstrap(); }
        if (string.IsNullOrEmpty(_bootstrap)) return;

        if (SplitMessageBridge.Installed)
        {
            Exec(web, "window.__IS_BRIDGE__=1;if(!(window.__ITEMSTACK__&&window.__ITEMSTACK__._modal)){" + _bootstrap + "}if(window.__ITEMSTACK__&&window.__ITEMSTACK__._notifyReady)window.__ITEMSTACK__._notifyReady();");
            return;
        }

        _ackCb ??= Cb(OnAck);
        _cbSentAt = now;
        Interlocked.Exchange(ref _cbInFlight, 1);
        try { web.ExecuteJavaScript("(function(){if(!(window.__ITEMSTACK__&&window.__ITEMSTACK__._modal)){" + _bootstrap + "}return window.__ITEMSTACK__&&window.__ITEMSTACK__._modal?'IS_OK':'IS_BAD';})()", _ackCb); }
        catch (Exception e) { Interlocked.Exchange(ref _cbInFlight, 0); WarnOnce("inject", "注入异常：" + e.Message); }
    }

    private static string ReadBootstrap()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var sb = new StringBuilder();
            for (int i = 0; i < ScriptParts.Length; i++)
            {
                string part = ScriptParts[i];
                using var stream = asm.GetManifestResourceStream(part);
                if (stream == null) { WarnOnce("res", "内嵌资源缺失：" + part); return null; }
                using var sr = new StreamReader(stream, Encoding.UTF8);
                string text = sr.ReadToEnd().TrimEnd(';', ' ', '\r', '\n', '\t');
                if (sb.Length > 0) sb.Append(";\n");
                sb.Append(text);
            }
            if (sb.Length > 0) sb.Append(';');
            return sb.ToString();
        }
        catch (Exception e) { WarnOnce("res", "内嵌资源读取失败：" + e.Message); return null; }
    }

    private static string UnquoteVuplexString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(s) ?? ""; }
            catch { return s.Trim('"'); }
        }
        return s;
    }

    private static void ParseRawBatch(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]") return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.Object) continue;
                if (!elem.TryGetProperty("op", out var opProp) || opProp.ValueKind != JsonValueKind.String) continue;
                string op = opProp.GetString();
                if (op == "focus")
                {
                    bool active = elem.TryGetProperty("active", out var a) && a.ValueKind == JsonValueKind.True;
                    _cmdQueue.Enqueue(new SplitCmd("focus", 0L, 0, active));
                }
                else if (op == "split")
                {
                    long itemId = ReadInt64(elem, "itemId");
                    long qty = ReadInt64(elem, "qty");
                    if (itemId > 0 && qty > 0 && qty <= int.MaxValue)
                        _cmdQueue.Enqueue(new SplitCmd("split", itemId, (int)qty, false));
                }
                else if (op == "modalInfo")
                {
                    long itemId = ReadInt64(elem, "itemId");
                    if (itemId > 0)
                        _cmdQueue.Enqueue(new SplitCmd("modalInfo", itemId, 0, false));
                }
            }
        }
        catch (Exception e) { WarnOnce("parse", "命令解析失败：" + e.Message); }
    }

    private static long ReadInt64(JsonElement elem, string name)
    {
        if (!elem.TryGetProperty(name, out var p)) return 0L;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out long v)) return v;
        if (p.ValueKind == JsonValueKind.String && long.TryParse(p.GetString(), out long s)) return s;
        return 0L;
    }

    private static void OnAck(string r)
    {
        if ((r ?? "").Trim().Trim('"') == "IS_OK") Interlocked.Exchange(ref _ackPending, 1);
        Interlocked.Exchange(ref _cbInFlight, 0);
    }

    private static void OnPoll(string r)
    {
        _pollInbox.Enqueue(new PollPacket(Volatile.Read(ref _inFlightPollSeq), r ?? "0"));
        Interlocked.Exchange(ref _cbInFlight, 0);
    }

    private static Il2CppSystem.Action<string> Cb(Action<string> fn) =>
        DelegateSupport.ConvertDelegate<Il2CppSystem.Action<string>>(fn);

    private static void Exec(Vuplex.WebView.IWebView web, string js)
    {
        if (web == null) return;
        try { web.ExecuteJavaScript(js, null); }
        catch (Exception e) { WarnOnce("exec", "ExecuteJavaScript 异常：" + e.Message); }
    }

    private static WebUILayer GetWebUILayer()
    {
        try { return BaseSingleton<ReduxUISystem>.IsInstanceCreated ? BaseSingleton<ReduxUISystem>.Instance?.GetWebUILayer() : null; }
        catch { return null; }
    }

    private static Vuplex.WebView.IWebView GetWebView(WebUILayer layer)
    {
        try { return layer?.canvasWebViewPrefab?.WebView; }
        catch { return null; }
    }

    private static void WarnOnce(string key, string msg)
    {
        if (_warned.Add(key))
        {
            try { ItemStackPlugin.Log?.LogWarning("[ItemStack] SplitUiBridge " + msg); } catch { }
            ItemStackTrace.Write("[警告] SplitUiBridge " + msg);
        }
    }
}
