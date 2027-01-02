(function () {
    'use strict';
    if (window.__ITEMSTACK__) return;

    var CELL = 56;
    var PAD = 3;
    var SKIP_FRAMES = {
        CoreUI0: 1, CoreUI1: 1, MainUI: 1, Minimap: 1, MinimapFull: 1,
        ModManager: 1, ItemDetailPopup: 1, TipsPopup: 1, ConfirmDialog: 1,
        PopText: 1, Shop: 1, ShopUI: 1,
        HusbandryManual: 1, Codex: 1, Aquarium: 1, ActionEcho: 1
    };

    var cfg = {
        enabled: true,
        allowMultiUse: false,
        splitOneIsMiddle: true,
        splitPopupIsMiddle: false,
        multiUseDefaults: {}
    };

    var cmds = [];
    var boundPage = null;
    var boundDoc = null;
    var boundWin = null;
    var hoverEl = null;
    var focusSent = false;
    var modalApi = null;
    var lastUiState = -1;

    function refVal(v) {
        return (v && typeof v === 'object' && typeof v.value !== 'undefined') ? v.value : v;
    }

    function postBridge(body) {
        if (!window.__IS_BRIDGE__ || !window.vuplex || !window.vuplex.postMessage) return false;
        try {
            window.vuplex.postMessage('__ITEMSTACK__:' + body);
            return true;
        } catch (e) {
            return false;
        }
    }

    function computeUiState() {
        try {
            if (!document.getElementById('iframe-container')) return 0;
            return (boundDoc || isModalOpen()) ? 2 : 1;
        } catch (e) {
            return 0;
        }
    }

    function reportUi(force) {
        var st = computeUiState();
        if (!force && st === lastUiState) return st;
        if (postBridge('ui:' + st)) lastUiState = st;
        return st;
    }

    function enqueue(cmd) {
        if (postBridge('cmd:' + JSON.stringify([cmd]))) return;
        cmds.push(cmd);
    }

    function isFrameVisible(frame) {
        if (!frame) return false;
        if (frame.style.display === 'none' || frame.style.visibility === 'hidden') return false;
        try {
            var cs = window.getComputedStyle(frame);
            if (cs && (cs.display === 'none' || cs.visibility === 'hidden')) return false;
        } catch (e) { }
        return true;
    }

    function isBlockedOverlayVisible() {
        var ids = ['Shop', 'ShopUI'];
        for (var i = 0; i < ids.length; i++) {
            if (isFrameVisible(document.getElementById(ids[i]))) return true;
        }
        return false;
    }

    function readVueFrame(frame) {
        if (!isFrameVisible(frame)) return null;
        try {
            var doc = frame.contentDocument;
            var win = frame.contentWindow;
            if (!doc || !win || !doc.body) return null;
            var app = doc.getElementById('app');
            var comp = app && app._vnode && app._vnode.component;
            var su = comp && comp.setupState;
            if (!su) return null;
            return { frame: frame, doc: doc, win: win, app: app, su: su };
        } catch (e) {
            return null;
        }
    }

    function readTradePage(frame) {
        var v = readVueFrame(frame);
        if (!v || !v.su.bag || !v.su.drone || !v.su.foot) return null;
        if (!refVal(v.su.ready) || v.su.foot.phase !== 'trade') return null;
        v.isBackpack = false;
        v.isTrade = true;
        return v;
    }

    function findBackpack() {
        var v = readVueFrame(document.getElementById('Backpack') || document.getElementById('BackpackUI'));
        if (!v || !v.su.bagA) return null;
        v.isBackpack = true;
        v.isTrade = false;
        return v;
    }

    function findActivePage() {
        if (isBlockedOverlayVisible()) return null;
        var tradeFrame = document.getElementById('Trade') || document.getElementById('TradeUI');
        if (isFrameVisible(tradeFrame)) return readTradePage(tradeFrame);
        var bp = findBackpack();
        if (bp) return bp;

        var host = document.getElementById('iframe-container');
        if (!host) return null;
        var frames = host.querySelectorAll('iframe');
        for (var i = frames.length - 1; i >= 0; i--) {
            var frame = frames[i];
            if (!frame || SKIP_FRAMES[frame.id] || frame.id === 'Trade' || frame.id === 'TradeUI' || !isFrameVisible(frame)) continue;
            try {
                var doc = frame.contentDocument, win = frame.contentWindow;
                if (!doc || !win || !doc.body || !doc.querySelector('.slot')) continue;
                return { frame: frame, doc: doc, win: win, app: doc.getElementById('app') || doc.body, su: null, isBackpack: false, isTrade: false };
            } catch (e) { }
        }
        return null;
    }

    function isBusy(p) {
        if (!p || isBlockedOverlayVisible()) return true;
        if (p.isTrade) {
            var tsu = p.su;
            if (!tsu || !refVal(tsu.ready) || !tsu.foot || tsu.foot.phase !== 'trade') return true;
            return !!(tsu.dragState && tsu.dragState.dragging);
        }
        if (!p.isBackpack) return false;
        var su = p.su;
        if (!su) return true;
        if (su.dragState && su.dragState.draggingId !== -1) return true;
        if (refVal(su.sprayMode) || refVal(su.wipeMode)) return true;
        if (refVal(su.renaming) || refVal(su.tagPickerOpen)) return true;
        return false;
    }

    function isBagItemEl(p, el) {
        if (!p || !el || !el.isConnected) return false;
        if (el.classList.contains('dragging') || el.classList.contains('drag-ghost')) return false;
        if (p.isBackpack) return !!el.closest('.grid-container');
        if (p.isTrade) {
            var gridEl = el.closest('.grid-container');
            if (!gridEl) return false;
            if (gridEl.id === 'tradeBagGrid') return !refVal(p.su.bag.isRack);
            return !!gridEl.closest('.col.mid');
        }
        var id = parseInt(el.id, 10);
        if (!(id > 0)) return false;
        var par = el.parentElement;
        return !!(par && par.querySelector('.slot'));
    }

    function findInLists(lists, pred) {
        for (var li = 0; li < lists.length; li++) {
            var arr = lists[li];
            if (!Array.isArray(arr)) continue;
            for (var i = 0; i < arr.length; i++) {
                if (arr[i] && pred(arr[i])) return arr[i];
            }
        }
        return null;
    }

    function findLiveItemById(su, id) {
        if (!su || !(id > 0)) return null;
        return findInLists([su.bagA && su.bagA.items, su.bagB && su.bagB.items], function (it) { return it.id === id; });
    }

    function findLiveTradeItem(su, tsItem) {
        if (!su || !tsItem || !(tsItem.id > 0) || tsItem.dimTip) return null;
        return findInLists([(su.bag && !refVal(su.bag.isRack)) ? su.bag.items : null, su.drone && su.drone.items], function (it) { return it === tsItem; });
    }

    function matchGridItem(gridEl, items, itemEl, directChild) {
        if (!gridEl || !Array.isArray(items) || !items.length) return null;
        var leftPx = parseFloat(itemEl.style.left);
        var topPx = parseFloat(itemEl.style.top);
        var hasPos = !isNaN(leftPx) && !isNaN(topPx);
        var col = hasPos ? Math.round((leftPx - PAD) / CELL) : -1;
        var row = hasPos ? Math.round((topPx - PAD) / CELL) : -1;

        var nodes = gridEl.querySelectorAll(directChild ? ':scope > .item' : '.item');
        var idx = Array.prototype.indexOf.call(nodes, itemEl);
        if (idx >= 0 && idx < items.length) {
            var cand = items[idx];
            if (cand && (!hasPos || (cand.x === col && cand.y === row))) return cand;
        }
        if (hasPos) {
            for (var i = 0; i < items.length; i++) {
                var it = items[i];
                if (it && it.x === col && it.y === row) return it;
            }
        }
        return (directChild && idx >= 0 && idx < items.length) ? items[idx] : null;
    }

    function resolveItemFromEl(p, itemEl) {
        if (!p || !isBagItemEl(p, itemEl)) return null;
        var gridEl = itemEl.closest('.grid-container');
        if (!gridEl) return null;
        if (p.isTrade) {
            var tradeItems = (gridEl.id === 'tradeBagGrid')
                ? (p.su.bag && p.su.bag.items)
                : (p.su.drone && p.su.drone.items);
            return matchGridItem(gridEl, tradeItems, itemEl, true);
        }
        if (!p.isBackpack) return null;
        var isB = false;
        if (itemEl.closest('.bag-panel.is-storage')) {
            isB = true;
        } else {
            var grids = p.doc.querySelectorAll('.grid-container');
            if (grids.length > 1 && grids[1] === gridEl) isB = true;
        }
        var bag = isB ? p.su.bagB : p.su.bagA;
        return matchGridItem(gridEl, bag && bag.items, itemEl, false);
    }

    function getSplitInfo(item) {
        if (!item || !(item.id > 0)) return null;
        var cnt = (typeof item.count === 'number' ? item.count : item.ct) | 0;
        var cfgId = (typeof item.cfgId === 'number' ? item.cfgId : item.cfg) | 0;
        var name = item.name || item.n || '物品';
        if (cnt > 1) return { itemId: item.id, cfgId: cfgId, name: name, isUseTimes: false, total: cnt, unit: '个', singleUses: 0 };
        var uses = item.useTimes | 0;
        var maxUses = (item.useTimesMax || item.maxUseTimes) | 0;
        var singleUses = (cfg.multiUseDefaults && cfgId) ? (cfg.multiUseDefaults[cfgId] | 0) : 0;
        if (cfg.allowMultiUse && uses > 1 && (singleUses > 1 || maxUses > 1)) {
            return { itemId: item.id, cfgId: cfgId, name: name, isUseTimes: true, total: uses, unit: '次', singleUses: singleUses > 1 ? singleUses : 1 };
        }
        return null;
    }

    function parseDomSplitTarget(p, el) {
        if (!isBagItemEl(p, el)) return null;
        var id = parseInt(el.id, 10);
        if (!(id > 0)) return null;

        var cntEl = el.querySelector('.item-count');
        if (cntEl) {
            var cntMatch = /(\d+)/.exec(cntEl.textContent || '');
            if (cntMatch && parseInt(cntMatch[1], 10) > 1) {
                return { itemId: id, info: null };
            }
        }
        if (cfg.allowMultiUse) {
            var useEl = el.querySelector('.item-use');
            if (useEl) {
                var useMatch = /(\d+)\s*\//.exec(useEl.textContent || '');
                if (useMatch && parseInt(useMatch[1], 10) > 1) {
                    return { itemId: id, info: null };
                }
            }
        }
        return null;
    }

    function resolveTarget(p, el) {
        if (!p || isBusy(p)) return null;
        if (p.isBackpack || p.isTrade) {
            var item = el ? resolveItemFromEl(p, el) : null;
            if (!item && p.su.tooltipState && p.su.tooltipState.visible && p.su.tooltipState.item) {
                item = p.isTrade
                    ? findLiveTradeItem(p.su, p.su.tooltipState.item)
                    : findLiveItemById(p.su, p.su.tooltipState.item.id);
            }
            var info = getSplitInfo(item);
            return info ? { itemId: info.itemId, info: info } : null;
        }
        return el ? parseDomSplitTarget(p, el) : null;
    }

    function getHoveredTarget(p) {
        if (!p || isBusy(p)) return null;
        if (p.isTrade) {
            if (hoverEl && hoverEl.isConnected) {
                var trHover = resolveTarget(p, hoverEl);
                if (trHover) return trHover;
            }
            var trTs = p.su.tooltipState;
            if (trTs && trTs.visible && trTs.item) {
                var trLive = findLiveTradeItem(p.su, trTs.item);
                var trInfo = getSplitInfo(trLive);
                if (trInfo) return { itemId: trInfo.itemId, info: trInfo };
            }
            return null;
        }
        if (p.isBackpack) {
            var ts = p.su.tooltipState;
            if (ts && ts.visible && ts.item && ts.item.id > 0) {
                var live = findLiveItemById(p.su, ts.item.id);
                var tsInfo = getSplitInfo(live);
                if (tsInfo) return { itemId: tsInfo.itemId, info: tsInfo };
            }
        }
        if (hoverEl && hoverEl.isConnected) {
            return resolveTarget(p, hoverEl);
        }
        return null;
    }

    function setFocus(active) {
        if (active) {
            reportUi(false);
            focusSent = true;
            enqueue({ op: 'focus', active: true });
        } else if (focusSent) {
            focusSent = false;
            enqueue({ op: 'focus', active: false });
        }
    }

    function isModalOpen() {
        return !!(modalApi && modalApi.isOpen());
    }

    function closeModal() {
        hoverEl = null;
        if (modalApi) modalApi.destroy();
        setFocus(false);
    }

    function openModalFor(p, info) {
        if (!modalApi || !p || !info || info.total <= 1) return false;
        closeModal();
        hoverEl = null;
        return modalApi.open(p, info, {
            enqueue: enqueue,
            setFocus: setFocus,
            close: closeModal
        });
    }

    function requestModal(p, target) {
        if (!p || !target) return false;
        if (target.info) return openModalFor(p, target.info);
        enqueue({ op: 'modalInfo', itemId: target.itemId });
        return true;
    }

    function onDocMouseOver(e) {
        if (isModalOpen() || !boundPage) return;
        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        hoverEl = isBagItemEl(boundPage, el) ? el : null;
    }

    function onDocMouseMove(e) {
        if (isModalOpen() || hoverEl || !boundPage) return;
        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        if (isBagItemEl(boundPage, el)) hoverEl = el;
    }

    function onDocMouseLeave() {
        hoverEl = null;
    }

    function onDocMouseDown(e) {
        if (e.button !== 1) return;
        if (!cfg.enabled || isModalOpen()) return;
        if (!cfg.splitOneIsMiddle && !cfg.splitPopupIsMiddle) return;

        var p = findActivePage();
        if (!p || isBusy(p)) return;

        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        if (!isBagItemEl(p, el)) return;
        hoverEl = el;

        var target = resolveTarget(p, el);
        if (!target) return;

        e.preventDefault();
        e.stopPropagation();

        if (cfg.splitPopupIsMiddle) {
            requestModal(p, target);
        } else if (cfg.splitOneIsMiddle) {
            enqueue({ op: 'split', itemId: target.itemId, qty: 1 });
        }
    }

    function onDocAuxClick(e) {
        if (e.button !== 1 || !cfg.enabled || isModalOpen() || !boundPage) return;
        if (!cfg.splitOneIsMiddle && !cfg.splitPopupIsMiddle) return;
        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        if (!isBagItemEl(boundPage, el)) return;
        e.preventDefault();
        e.stopPropagation();
    }

    function unbind() {
        closeModal();
        if (boundDoc) {
            try {
                boundDoc.removeEventListener('mouseover', onDocMouseOver, true);
                boundDoc.removeEventListener('mousemove', onDocMouseMove, true);
                boundDoc.removeEventListener('mousedown', onDocMouseDown, true);
                boundDoc.removeEventListener('auxclick', onDocAuxClick, true);
                if (boundDoc.documentElement) {
                    boundDoc.documentElement.removeEventListener('mouseleave', onDocMouseLeave, false);
                }
            } catch (e) { }
        }
        boundPage = null;
        boundDoc = null;
        boundWin = null;
        hoverEl = null;
    }

    function bind(p) {
        if (boundDoc === p.doc) {
            boundPage = p;
            return;
        }
        unbind();
        boundPage = p;
        boundDoc = p.doc;
        boundWin = p.win;
        p.doc.addEventListener('mouseover', onDocMouseOver, true);
        p.doc.addEventListener('mousemove', onDocMouseMove, true);
        p.doc.addEventListener('mousedown', onDocMouseDown, true);
        p.doc.addEventListener('auxclick', onDocAuxClick, true);
        if (p.doc.documentElement) {
            p.doc.documentElement.addEventListener('mouseleave', onDocMouseLeave, false);
        }
    }

    function syncFrame() {
        if (isModalOpen() && modalApi.isConnected && !modalApi.isConnected()) {
            closeModal();
        }
        var p = findActivePage();
        if (!p) {
            if (boundDoc || isModalOpen() || focusSent) unbind();
            reportUi(false);
            return null;
        }
        bind(p);
        reportUi(false);
        return p;
    }

    var api = {
        _modal: null,
        _attachModal: function (next) {
            modalApi = next;
            api._modal = next;
        },
        _notifyReady: function () {
            lastUiState = -1;
            syncFrame();
            if (postBridge('ready')) reportUi(true);
        },
        setConfig: function (next) {
            try {
                var obj = typeof next === 'string' ? JSON.parse(next) : next;
                if (!obj || typeof obj !== 'object') return;
                cfg.enabled = !!obj.enabled;
                cfg.allowMultiUse = !!obj.allowMultiUse;
                cfg.splitOneIsMiddle = !!obj.splitOneIsMiddle;
                cfg.splitPopupIsMiddle = !!obj.splitPopupIsMiddle;
                if (obj.multiUseDefaults && typeof obj.multiUseDefaults === 'object') {
                    cfg.multiUseDefaults = obj.multiUseDefaults;
                }
                if (!cfg.enabled && isModalOpen()) closeModal();
            } catch (e) { }
        },
        ui: function () {
            try {
                if (!document.getElementById('iframe-container')) return 0;
                return syncFrame() ? 2 : 1;
            } catch (e) {
                return 0;
            }
        },
        triggerSplitOne: function () {
            if (!cfg.enabled || isModalOpen()) return 0;
            var p = syncFrame();
            if (!p) return 0;
            var target = getHoveredTarget(p);
            if (!target) return 0;
            enqueue({ op: 'split', itemId: target.itemId, qty: 1 });
            return 1;
        },
        openModal: function () {
            if (!cfg.enabled || isModalOpen()) return 0;
            var p = syncFrame();
            if (!p) return 0;
            var target = getHoveredTarget(p);
            if (!target) return 0;
            return requestModal(p, target) ? 1 : 0;
        },
        openModalWithInfo: function (info) {
            if (!cfg.enabled || isModalOpen() || !info) return 0;
            var p = syncFrame();
            if (!p || isBusy(p)) return 0;
            return openModalFor(p, info) ? 1 : 0;
        },
        closeModal: function () {
            closeModal();
        },
        drain: function () {
            if (!cmds.length) return '';
            var out = JSON.stringify(cmds);
            cmds.length = 0;
            return out;
        },
        poll: function () {
            var st = api.ui();
            if (!cmds.length) return String(st);
            var out = JSON.stringify(cmds);
            cmds.length = 0;
            return st + ':' + out;
        }
    };

    window.__ITEMSTACK__ = api;
    setInterval(function () {
        try { syncFrame(); } catch (e) { }
    }, 250);
})();
