(function () {
    'use strict';
    var IS = window.__ITEMSTACK__;
    if (!IS || IS._modal) return;

    var STYLE_ID = 'is-split-style';
    var MODAL_ID = 'is-split-backdrop';
    var modal = null;

    var MODAL_CSS =
        '#' + MODAL_ID + '{position:fixed;inset:0;z-index:99999;display:flex;align-items:center;justify-content:center;' +
        'padding:12px;background:rgba(0,0,0,0.58);backdrop-filter:blur(2px);font-family:"Microsoft YaHei","PingFang SC",sans-serif;}' +
        '.is-card{width:min(352px,calc(100vw - 24px));max-height:calc(100vh - 24px);overflow-y:auto;' +
        'background:linear-gradient(180deg,rgba(36,35,31,0.98) 0%,rgba(22,21,19,0.98) 100%);' +
        'border:1px solid rgba(255,193,7,0.45);border-radius:12px;padding:16px 18px 15px;color:#eee;' +
        'box-shadow:0 16px 44px rgba(0,0,0,0.72),inset 0 1px 0 rgba(255,220,140,0.1);user-select:none;}' +
        '.is-head{display:flex;align-items:center;justify-content:space-between;gap:10px;margin-bottom:14px;}' +
        '.is-title{font-size:14px;font-weight:700;color:#ffe69b;line-height:1.35;word-break:break-word;}' +
        '.is-close{flex:none;width:28px;height:28px;border:1px solid rgba(255,255,255,0.16);border-radius:7px;' +
        'background:rgba(255,255,255,0.06);color:#ccc;cursor:pointer;display:flex;align-items:center;justify-content:center;' +
        'font-size:16px;line-height:1;transition:background .15s,color .15s,border-color .15s;}' +
        '.is-close:hover{background:rgba(255,193,7,0.18);border-color:rgba(255,193,7,0.55);color:#fff;}' +
        '.is-qty-row{display:flex;align-items:center;gap:8px;margin-bottom:12px;}' +
        '.is-step{width:36px;height:36px;border:1px solid rgba(255,255,255,0.18);border-radius:8px;' +
        'background:linear-gradient(180deg,rgba(56,54,48,0.94) 0%,rgba(36,35,31,0.96) 100%);color:#f2e7c9;' +
        'font-size:18px;font-weight:700;cursor:pointer;display:flex;align-items:center;justify-content:center;' +
        'transition:border-color .15s,background .15s;}' +
        '.is-step:hover:not(:disabled){border-color:rgba(255,193,7,0.65);background:rgba(74,67,44,0.95);}' +
        '.is-step:disabled{opacity:0.38;cursor:not-allowed;}' +
        '.is-input{flex:1;height:36px;min-width:0;padding:0 10px;border:1px solid rgba(255,193,7,0.45);border-radius:8px;' +
        'background:rgba(10,10,12,0.92);color:#fff;font-size:16px;font-weight:700;text-align:center;outline:none;' +
        'font-family:inherit;user-select:text;-webkit-user-select:text;}' +
        '.is-input:focus{border-color:#FFC107;box-shadow:0 0 0 2px rgba(255,193,7,0.24);}' +
        '.is-slider{width:100%;height:6px;margin:4px 0 8px;accent-color:#FFC107;cursor:pointer;}' +
        '.is-summary{font-size:12px;color:#b8b2a6;text-align:center;margin-bottom:12px;}' +
        '.is-presets{display:flex;flex-wrap:wrap;gap:7px;margin-bottom:15px;}' +
        '.is-preset{flex:1 1 auto;min-width:56px;height:30px;padding:0 10px;border:1px solid rgba(255,255,255,0.16);' +
        'border-radius:7px;background:rgba(46,44,39,0.92);color:#e4dcc8;font-size:12px;font-weight:600;' +
        'cursor:pointer;white-space:nowrap;transition:border-color .15s,background .15s,color .15s;}' +
        '.is-preset:hover{border-color:rgba(255,193,7,0.6);background:rgba(70,63,40,0.92);color:#fff;}' +
        '.is-preset.active{border-color:#FFC107;background:rgba(255,193,7,0.18);color:#ffd966;}' +
        '.is-actions{display:flex;justify-content:flex-end;gap:10px;}' +
        '.is-btn{height:34px;padding:0 16px;border-radius:8px;font-size:13px;font-weight:600;cursor:pointer;' +
        'font-family:inherit;transition:filter .15s,border-color .15s,background .15s;}' +
        '.is-btn-cancel{border:1px solid rgba(255,255,255,0.18);background:rgba(48,48,50,0.9);color:#ddd;}' +
        '.is-btn-cancel:hover{border-color:rgba(255,255,255,0.34);background:rgba(62,62,66,0.95);color:#fff;}' +
        '.is-btn-ok{border:1px solid #FFC107;background:#FFC107;color:#1a1710;font-weight:700;}' +
        '.is-btn-ok:hover{filter:brightness(1.08);}';

    function ensureStyle(doc) {
        if (!doc || !doc.head || doc.getElementById(STYLE_ID)) return;
        var st = doc.createElement('style');
        st.id = STYLE_ID;
        st.textContent = MODAL_CSS;
        doc.head.appendChild(st);
    }

    function destroy() {
        if (!modal) return;
        try {
            if (modal.win && modal.onKeyDown) {
                modal.win.removeEventListener('keydown', modal.onKeyDown, true);
            }
            if (modal.onKeyDown && window !== modal.win) {
                window.removeEventListener('keydown', modal.onKeyDown, true);
            }
            if (modal.backdrop && modal.backdrop.parentNode) {
                modal.backdrop.parentNode.removeChild(modal.backdrop);
            }
        } catch (e) { }
        modal = null;
    }

    function open(p, info, host) {
        if (!p || !info || info.total <= 1) return false;
        ensureStyle(p.doc);

        var maxQty = info.total - 1;
        var curQty = Math.max(1, Math.min(maxQty, Math.floor(info.total / 2)));

        var backdrop = p.doc.createElement('div');
        backdrop.id = MODAL_ID;
        backdrop.className = 'unity-interactive';

        var card = p.doc.createElement('div');
        card.className = 'is-card unity-interactive';
        var appZoom = p.app ? parseFloat(p.app.style.zoom) : 1;
        if (appZoom > 0 && appZoom < 1) {
            card.style.zoom = String(Math.max(0.75, appZoom));
        }

        var head = p.doc.createElement('div');
        head.className = 'is-head';
        var title = p.doc.createElement('div');
        title.className = 'is-title';
        var titleDetail = '当前 ' + info.total + ' ' + info.unit;
        if (info.isUseTimes && info.singleUses > 1 && info.total > info.singleUses) {
            var fullPacks = Math.floor(info.total / info.singleUses);
            var remUses = info.total % info.singleUses;
            titleDetail += remUses > 0
                ? ' · ' + fullPacks + ' 整份 + ' + remUses + ' 次'
                : ' · ' + fullPacks + ' 整份';
        }
        title.textContent = '拆分：' + info.name + ' (' + titleDetail + ')';
        var closeBtn = p.doc.createElement('button');
        closeBtn.type = 'button';
        closeBtn.className = 'is-close';
        closeBtn.setAttribute('aria-label', '关闭');
        closeBtn.textContent = '×';
        head.appendChild(title);
        head.appendChild(closeBtn);

        var qtyRow = p.doc.createElement('div');
        qtyRow.className = 'is-qty-row';
        var minusBtn = p.doc.createElement('button');
        minusBtn.type = 'button';
        minusBtn.className = 'is-step';
        minusBtn.setAttribute('aria-label', '减少');
        minusBtn.textContent = '−';
        var input = p.doc.createElement('input');
        input.type = 'text';
        input.className = 'is-input';
        input.setAttribute('inputmode', 'numeric');
        input.setAttribute('autocomplete', 'off');
        input.spellcheck = false;
        var plusBtn = p.doc.createElement('button');
        plusBtn.type = 'button';
        plusBtn.className = 'is-step';
        plusBtn.setAttribute('aria-label', '增加');
        plusBtn.textContent = '+';
        qtyRow.appendChild(minusBtn);
        qtyRow.appendChild(input);
        qtyRow.appendChild(plusBtn);

        var slider = p.doc.createElement('input');
        slider.type = 'range';
        slider.className = 'is-slider';
        slider.min = '1';
        slider.max = String(maxQty);
        slider.step = '1';

        var summary = p.doc.createElement('div');
        summary.className = 'is-summary';

        var presetsWrap = p.doc.createElement('div');
        presetsWrap.className = 'is-presets';
        var presetDefs = [
            { label: '1', val: 1 },
            { label: '1/4', val: Math.max(1, Math.min(maxQty, Math.floor(info.total / 4))) },
            { label: '一半', val: Math.max(1, Math.min(maxQty, Math.floor(info.total / 2))) }
        ];
        if (info.isUseTimes && info.singleUses > 1 && info.singleUses < info.total) {
            presetDefs.push({ label: '1 整份 (' + info.singleUses + ')', val: info.singleUses });
        }

        var presetBtns = [];
        for (var i = 0; i < presetDefs.length; i++) {
            (function (def) {
                var btn = p.doc.createElement('button');
                btn.type = 'button';
                btn.className = 'is-preset';
                btn.textContent = def.label;
                btn.addEventListener('click', function () { setQty(def.val, true); });
                presetsWrap.appendChild(btn);
                presetBtns.push({ el: btn, val: def.val });
            })(presetDefs[i]);
        }

        var actions = p.doc.createElement('div');
        actions.className = 'is-actions';
        var cancelBtn = p.doc.createElement('button');
        cancelBtn.type = 'button';
        cancelBtn.className = 'is-btn is-btn-cancel';
        cancelBtn.textContent = '取消';
        var okBtn = p.doc.createElement('button');
        okBtn.type = 'button';
        okBtn.className = 'is-btn is-btn-ok';
        okBtn.textContent = '确认拆分';
        actions.appendChild(cancelBtn);
        actions.appendChild(okBtn);

        card.appendChild(head);
        card.appendChild(qtyRow);
        card.appendChild(slider);
        card.appendChild(summary);
        card.appendChild(presetsWrap);
        card.appendChild(actions);
        backdrop.appendChild(card);

        function clamp(v) {
            if (isNaN(v)) return curQty;
            if (v < 1) return 1;
            if (v > maxQty) return maxQty;
            return v | 0;
        }

        function render(syncInput) {
            if (syncInput) input.value = String(curQty);
            slider.value = String(curQty);
            minusBtn.disabled = curQty <= 1;
            plusBtn.disabled = curQty >= maxQty;
            summary.textContent = '拆出 ' + curQty + ' ' + info.unit + ' / 原堆保留 ' + (info.total - curQty) + ' ' + info.unit;
            for (var j = 0; j < presetBtns.length; j++) {
                presetBtns[j].el.classList.toggle('active', presetBtns[j].val === curQty);
            }
        }

        function setQty(v, syncInput) {
            curQty = clamp(v);
            render(syncInput);
        }

        function submit() {
            var raw = String(input.value || '').replace(/[^\d]/g, '');
            var parsed = raw ? parseInt(raw, 10) : curQty;
            var qty = clamp(parsed);
            var targetId = info.itemId;
            host.close();
            host.enqueue({ op: 'split', itemId: targetId, qty: qty });
        }

        minusBtn.addEventListener('click', function () { setQty(curQty - 1, true); });
        plusBtn.addEventListener('click', function () { setQty(curQty + 1, true); });
        slider.addEventListener('input', function () { setQty(parseInt(slider.value, 10), true); });
        input.addEventListener('input', function () {
            var digits = String(input.value || '').replace(/[^\d]/g, '');
            if (digits !== input.value) input.value = digits;
            if (!digits) return;
            var n = parseInt(digits, 10);
            var clamped = clamp(n);
            curQty = clamped;
            if (clamped !== n) input.value = String(clamped);
            render(false);
        });
        input.addEventListener('blur', function () { render(true); });
        closeBtn.addEventListener('click', host.close);
        cancelBtn.addEventListener('click', host.close);
        okBtn.addEventListener('click', submit);
        backdrop.addEventListener('mousedown', function (e) {
            e.stopPropagation();
            if (e.target === backdrop) {
                e.preventDefault();
                host.close();
            }
        });
        card.addEventListener('mousedown', function (e) { e.stopPropagation(); });
        card.addEventListener('click', function (e) { e.stopPropagation(); });
        backdrop.addEventListener('keydown', function (e) { e.stopPropagation(); });

        function onKeyDown(e) {
            if (!modal) return;
            if (e.isComposing || e.keyCode === 229) return;
            if (e.key === 'Escape') {
                e.preventDefault();
                e.stopPropagation();
                host.close();
                return;
            }
            if (e.key === 'Enter') {
                e.preventDefault();
                e.stopPropagation();
                submit();
                return;
            }
            if (e.key === 'ArrowUp') {
                e.preventDefault();
                e.stopPropagation();
                setQty(curQty + 1, true);
                return;
            }
            if (e.key === 'ArrowDown') {
                e.preventDefault();
                e.stopPropagation();
                setQty(curQty - 1, true);
                return;
            }
        }

        render(true);
        p.doc.body.appendChild(backdrop);
        p.win.addEventListener('keydown', onKeyDown, true);
        if (window !== p.win) window.addEventListener('keydown', onKeyDown, true);
        modal = { backdrop: backdrop, doc: p.doc, win: p.win, input: input, onKeyDown: onKeyDown };

        host.setFocus(true);
        try { p.win.focus(); } catch (e) { }
        try {
            input.focus();
            input.select();
        } catch (e) { }
        setTimeout(function () {
            if (modal && modal.input && modal.input.isConnected) {
                try { p.win.focus(); } catch (e) { }
                try {
                    if (p.doc.activeElement !== modal.input) {
                        modal.input.focus();
                        modal.input.select();
                    }
                } catch (e) { }
            }
        }, 40);
        return true;
    }

    IS._attachModal({
        isOpen: function () { return !!modal; },
        isConnected: function () {
            var w = modal && modal.doc && modal.doc.defaultView;
            return !!(modal && modal.backdrop && modal.backdrop.isConnected && w && w.frameElement && w.frameElement.isConnected);
        },
        open: open,
        destroy: destroy
    });
})();
