(function () {
    'use strict';
    if (window.__ITEMSTACK__) return;

    var CELL = 56;
    var PAD = 3;

    var cfg = {
        enabled: true,
        allowMultiUse: false,
        splitOneIsMiddle: true,
        splitPopupIsMiddle: false,
        multiUseDefaults: {}
    };

    var cmds = [];
    var boundDoc = null;
    var boundWin = null;
    var hoverEl = null;
    var focusSent = false;
    var modalApi = null;

    function refVal(v) {
        return (v && typeof v === 'object' && typeof v.value !== 'undefined') ? v.value : v;
    }

    function enqueue(cmd) {
        cmds.push(cmd);
    }

    function isFrameVisible(frame) {
        if (!frame) return false;
        if (frame.style.display === 'none' || frame.style.visibility === 'hidden') return false;
        return true;
    }

    function isTradeVisible() {
        var tf = document.getElementById('Trade') || document.getElementById('TradeUI');
        return isFrameVisible(tf);
    }

    function findBackpack() {
        var frame = document.getElementById('Backpack') || document.getElementById('BackpackUI');
        if (!isFrameVisible(frame)) return null;
        try {
            var doc = frame.contentDocument;
            var win = frame.contentWindow;
            if (!doc || !win || !doc.body) return null;
            var app = doc.getElementById('app');
            var comp = app && app._vnode && app._vnode.component;
            var su = comp && comp.setupState;
            if (!su || !su.bagA) return null;
            return { frame: frame, doc: doc, win: win, app: app, su: su };
        } catch (e) {
            return null;
        }
    }

    function isBusy(su) {
        if (!su) return true;
        if (isTradeVisible()) return true;
        if (su.dragState && su.dragState.draggingId !== -1) return true;
        if (refVal(su.sprayMode) || refVal(su.wipeMode)) return true;
        if (refVal(su.renaming) || refVal(su.tagPickerOpen)) return true;
        return false;
    }

    function findLiveItemById(su, id) {
        if (!su || !(id > 0)) return null;
        var lists = [su.bagA && su.bagA.items, su.bagB && su.bagB.items];
        for (var li = 0; li < lists.length; li++) {
            var arr = lists[li];
            if (!Array.isArray(arr)) continue;
            for (var i = 0; i < arr.length; i++) {
                if (arr[i] && arr[i].id === id) return arr[i];
            }
        }
        return null;
    }

    function resolveItemFromEl(p, itemEl) {
        if (!p || !itemEl || !itemEl.isConnected) return null;
        if (itemEl.classList.contains('dragging') || itemEl.classList.contains('drag-ghost')) return null;
        var gridEl = itemEl.closest('.grid-container');
        if (!gridEl) return null;

        var isB = false;
        if (itemEl.closest('.bag-panel.is-storage')) {
            isB = true;
        } else {
            var grids = p.doc.querySelectorAll('.grid-container');
            if (grids.length > 1 && grids[1] === gridEl) isB = true;
        }

        var bag = isB ? p.su.bagB : p.su.bagA;
        var items = bag && bag.items;
        if (!Array.isArray(items) || !items.length) return null;

        var leftPx = parseFloat(itemEl.style.left);
        var topPx = parseFloat(itemEl.style.top);
        var hasPos = !isNaN(leftPx) && !isNaN(topPx);
        var col = hasPos ? Math.round((leftPx - PAD) / CELL) : -1;
        var row = hasPos ? Math.round((topPx - PAD) / CELL) : -1;

        var nodes = gridEl.querySelectorAll('.item');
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
        return null;
    }

    function getHoveredItem(p) {
        if (!p || isBusy(p.su)) return null;
        var ts = p.su.tooltipState;
        if (ts && ts.visible && ts.item && ts.item.id > 0) {
            var live = findLiveItemById(p.su, ts.item.id);
            if (live) return live;
        }
        if (hoverEl && hoverEl.isConnected) {
            var byEl = resolveItemFromEl(p, hoverEl);
            if (byEl) return byEl;
        }
        return null;
    }

    function getSplitInfo(item) {
        if (!item || !(item.id > 0)) return null;
        var cnt = item.count | 0;
        if (cnt > 1) {
            return {
                itemId: item.id,
                cfgId: item.cfgId | 0,
                name: item.name || '物品',
                isUseTimes: false,
                total: cnt,
                unit: '个',
                singleUses: 0
            };
        }
        var uses = item.useTimes | 0;
        var defaults = cfg.multiUseDefaults;
        var singleUses = (defaults && item.cfgId) ? (defaults[item.cfgId] | 0) : 0;
        if (cfg.allowMultiUse && uses > 1 && singleUses > 1) {
            return {
                itemId: item.id,
                cfgId: item.cfgId | 0,
                name: item.name || '物品',
                isUseTimes: true,
                total: uses,
                unit: '次',
                singleUses: singleUses
            };
        }
        return null;
    }

    function setFocus(active) {
        if (active) {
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

    function onDocMouseOver(e) {
        if (isModalOpen()) return;
        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        hoverEl = (el && el.closest('.grid-container')) ? el : null;
    }

    function onDocMouseMove(e) {
        if (isModalOpen() || hoverEl) return;
        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        if (el && el.closest('.grid-container')) hoverEl = el;
    }

    function onDocMouseLeave() {
        hoverEl = null;
    }

    function onDocMouseDown(e) {
        if (e.button !== 1) return;
        if (!cfg.enabled || isModalOpen()) return;
        if (!cfg.splitOneIsMiddle && !cfg.splitPopupIsMiddle) return;

        var p = findBackpack();
        if (!p || isBusy(p.su)) return;

        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        if (!el || !el.closest('.grid-container')) return;
        hoverEl = el;

        var item = resolveItemFromEl(p, el);
        if (!item && p.su.tooltipState && p.su.tooltipState.visible && p.su.tooltipState.item) {
            item = findLiveItemById(p.su, p.su.tooltipState.item.id);
        }
        var info = getSplitInfo(item);
        if (!info) return;

        e.preventDefault();
        e.stopPropagation();

        if (cfg.splitPopupIsMiddle) {
            openModalFor(p, info);
        } else if (cfg.splitOneIsMiddle) {
            enqueue({ op: 'split', itemId: info.itemId, qty: 1 });
        }
    }

    function onDocAuxClick(e) {
        if (e.button !== 1 || !cfg.enabled || isModalOpen()) return;
        if (!cfg.splitOneIsMiddle && !cfg.splitPopupIsMiddle) return;
        var el = e.target && e.target.closest ? e.target.closest('.item') : null;
        if (!el || !el.closest('.grid-container')) return;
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
        boundDoc = null;
        boundWin = null;
        hoverEl = null;
    }

    function bind(p) {
        if (boundDoc === p.doc) return;
        unbind();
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
        var p = findBackpack();
        if (!p) {
            if (boundDoc || isModalOpen() || focusSent) unbind();
            return null;
        }
        bind(p);
        return p;
    }

    var api = {
        _modal: null,
        _attachModal: function (next) {
            modalApi = next;
            api._modal = next;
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
            var info = getSplitInfo(getHoveredItem(p));
            if (!info) return 0;
            enqueue({ op: 'split', itemId: info.itemId, qty: 1 });
            return 1;
        },
        openModal: function () {
            if (!cfg.enabled || isModalOpen()) return 0;
            var p = syncFrame();
            if (!p) return 0;
            var info = getSplitInfo(getHoveredItem(p));
            if (!info) return 0;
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
