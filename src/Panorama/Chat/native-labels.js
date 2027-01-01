function nativeBubbleBox(label) {
    var parent = valid(label) ? label.GetParent() : null;
    return valid(parent) && has(parent, 'DltNativeBubbleBox') ? parent : null;
}
function nativeBubbleHost(label) {
    var box = nativeBubbleBox(label);
    return valid(box) ? box.GetParent() : (valid(label) ? label.GetParent() : null);
}
function ownHudLabelHidden(label) {
    if (!valid(label)) return false;
    try {
        var box = nativeBubbleBox(label);
        if (valid(box) && (box.visible === false || box.style.visibility === 'collapse' || box.style.visibility === 'hidden' || zeroOpacity(box.style.opacity))) return true;
        return label.visible === false || label.style.visibility === 'collapse' || label.style.visibility === 'hidden' || zeroOpacity(label.style.opacity);
    } catch (_) { return false; }
}
function zeroOpacity(raw) {
    if (raw === undefined || raw === null || String(raw).trim() === '') return false;
    var value = Number(raw); return isFinite(value) && value <= 0.001;
}
function labelFontCurrent(label) {
    if (!valid(label)) return false;
    var raw = '';
    try { raw = String(label.style.fontSize || '').trim(); } catch (_) {}
    // Panorama can canonicalize 17px as 17.000px, or omit the getter while the
    // setter still works. String equality causes constant layout invalidation.
    if (/^\d+(?:\.\d+)?px$/i.test(raw)) return Math.abs(parseFloat(raw) - Number(state.config.fontSize)) < 0.01;
    return label.__dltFontSize === state.config.fontSize;
}
function updateLabel(label, value) {
    if (label.text !== value) label.text = value;
    if (label.__dltFontSize !== state.config.fontSize || !labelFontCurrent(label)) label.style.fontSize = state.config.fontSize + 'px';
    label.__dltFontSize = state.config.fontSize;
}
function hudLayoutEvidence(label, source, host, row) {
    function size(panel, key) {
        try { var value = panel[key]; return typeof value === 'number' && isFinite(value) && value >= -16384 && value <= 16384 ? Math.round(value * 10) / 10 : null; } catch (_) { return null; }
    }
    return { labelWidth: size(label, 'actuallayoutwidth'), labelHeight: size(label, 'actuallayoutheight'),
        sourceWidth: size(source, 'actuallayoutwidth'), sourceHeight: size(source, 'actuallayoutheight'),
        hostWidth: size(host, 'actuallayoutwidth'), hostHeight: size(host, 'actuallayoutheight'),
        rowWidth: size(row, 'actuallayoutwidth'), rowHeight: size(row, 'actuallayoutheight'),
        labelX: size(label, 'actualxoffset'), labelY: size(label, 'actualyoffset') };
}
function nativeRenderFlags(record, label) {
    // Fixed bits only; never store the read-back text. Readiness stays engine-owned.
    var flags = 0;
    try { if (typeof label.BReadyForDisplay === 'function') { var ready = label.BReadyForDisplay(); if (typeof ready === 'boolean') { flags |= 1; if (ready) flags |= 2; } } } catch (_) {}
    try { if (typeof label.BIsTransparent === 'function') { var transparent = label.BIsTransparent(); if (typeof transparent === 'boolean') { flags |= 4; if (transparent) flags |= 8; } } } catch (_) {}
    try { if (label.visible === false) flags |= 16; if (zeroOpacity(label.style.opacity)) flags |= 32; } catch (_) {}
    var value = text(label);
    if (value === nativeLabelText(record)) flags |= 128;
    else if (value === '') flags |= 256;
    return flags;
}
// The target-context experiment returned no usable receipt in the real game.
// Use the label's plain-text property; never depend on an unverified script
// context switch to reveal a translated label.
function writeNativeHudLabel(label, record, clear) {
    var started = Date.now();
    try {
        if (!valid(label) || !has(label, 'DltNativeBubbleTemplate')) return 5;
        var box = nativeBubbleBox(label);
        if (clear) {
            // Keep the label in the engine layout: the idle class reserves no
            // space, and a recycled row can use the first-pass path again.
            if (text(label) !== '') label.text = '';
            label.RemoveClass('DltNativeReady'); label.style.opacity = '0'; label.style.visibility = 'visible';
            if (valid(box)) { box.RemoveClass('DltNativeReady'); box.style.opacity = '0'; box.style.visibility = 'visible'; }
            return 2;
        }
        var host = nativeBubbleHost(label), row = valid(host) ? host.GetParent() : null;
        if (!valid(host) || host.id !== 'MessageContents' || !valid(row) || !has(row, 'ChatMessage')) return 5;
        if (has(row, 'Expired') || displayHidden(row)) return 3;
        var source = hudSource(row);
        if (source.host !== host || !valid(source.text) || displayHidden(source.text) || normalized(text(source.text)) !== record.original ||
            (record.nativeId && nativeMessageId(row) !== record.nativeId)) return 4;
        var value = nativeLabelText(record);
        label.html = false; label.hittest = false;
        if (text(label) !== value) label.text = value;
        if (text(label) !== value) return 8;
        if (label.__dltFontSize !== state.config.fontSize || !labelFontCurrent(label)) label.style.fontSize = state.config.fontSize + 'px';
        label.html = false; label.hittest = false; label.visible = true;
        label.AddClass('DltNativeReady'); label.style.visibility = 'visible';
        if (valid(box)) {
            box.visible = true; box.AddClass('DltNativeReady');
            box.style.visibility = 'visible'; box.style.opacity = String(appearance().opacity / 100);
            label.style.opacity = '1';
        } else {
            label.style.opacity = String(appearance().opacity / 100);
        }
        return 1;
    } catch (_) { return 6; }
    finally { if (valid(label)) label.__dltNativeWriteMs = Math.max(0, Date.now() - started); }
}
function nativeHudUpdateKey(record) { return [state.session, record.id, nativeLabelText(record), state.config.fontSize, appearance().opacity].join('\n'); }
function nativeHudUpdateBlocked(label, record) {
    var previous = valid(label) ? label.__dltNativeAttempt : null;
    return !!(previous && previous.key === nativeHudUpdateKey(record) && (previous.failures >= 2 || (previous.attempts >= 2 && !ownHudLabelHidden(label))));
}
function publishNativeLocalUpdate(label, record) {
    // Optional handoff. A missing controller/attribute API never gates the
    // established direct renderer or keeps its label intentionally hidden.
    if (typeof label.SetAttributeString !== 'function') return '';
    var id = state.session + ':' + String(++state.nativeLocalSerial);
    try {
        label.SetAttributeString('dlt_local_command', JSON.stringify({ schema: 1, id: id, at: Date.now(),
            message: state.session + ':' + record.id, original: record.original, nativeId: record.nativeId || '', value: nativeLabelText(record),
            fontSize: state.config.fontSize, opacity: appearance().opacity }));
        return id;
    } catch (_) { return ''; }
}
function nativeLocalMissingStatus(label) {
    var panel = label, readable = false;
    for (var i = 0; i < 8 && valid(panel); i++) {
        try {
            if (typeof panel.GetAttributeString === 'function') {
                readable = true;
                if (panel.GetAttributeString('dlt_local_owner', '')) {
                    var stamp = Number(panel.GetAttributeString('dlt_local_tick', '')), age = Date.now() - stamp;
                    return stamp > 0 && isFinite(age) && age >= 0 && age <= 2000 ? 0 : 9;
                }
            }
            panel = panel.GetParent();
        } catch (_) { break; }
    }
    return readable ? 8 : 10;
}
function nativeAncestry(label) {
    var result = [], panel = label;
    function number(p, key, opacity) {
        try { var value = opacity ? p.style.opacity : p[key];
            if (value === '' || value === undefined || value === null) return null;
            value = Number(value); return isFinite(value) && value >= (opacity ? 0 : -16384) && value <= (opacity ? 1 : 16384) ? Math.round(value * 100) / 100 : null;
        } catch (_) { return null; }
    }
    for (var level = 0; level < 8 && valid(panel); level++) {
        var role = panel === label ? 1 : panel.id === 'MessageContents' ? 2 : has(panel, 'ChatMessage') ? 3 : panel.id === 'Messages' ? 4 :
            panel.id === 'Team1Chat' || panel.id === 'Team2Chat' ? 5 : has(panel, 'ChatContainer') ? 6 : panel.id === 'TopBar' ? 7 : panel === ROOT ? 9 : 0;
        var flags = 0, overflow = 0;
        try { if (panel.visible === false) flags |= 1; if (panel.style.visibility === 'collapse' || panel.style.visibility === 'hidden') flags |= 2;
            if (has(panel, 'Expired')) flags |= 4; if (has(panel, 'gScoreboardOpen')) flags |= 8; if (has(panel, 'gDetailView')) flags |= 16;
            if (typeof panel.BReadyForDisplay === 'function') { flags |= 32; if (panel.BReadyForDisplay()) flags |= 64; }
            if (typeof panel.BIsTransparent === 'function') { flags |= 128; if (panel.BIsTransparent()) flags |= 256; }
            var raw = String(panel.style.overflow || '').trim(); overflow = raw === 'clip' ? 1 : raw === 'noclip' ? 2 : raw === 'scroll' ? 3 : 0;
        } catch (_) {}
        result.push({ level: level, role: role, width: number(panel, 'actuallayoutwidth'), height: number(panel, 'actuallayoutheight'),
            x: number(panel, 'actualxoffset'), y: number(panel, 'actualyoffset'), opacity: number(panel, '', true), flags: flags, overflow: overflow });
        try { panel = panel.GetParent(); } catch (_) { break; }
    }
    return result;
}
function nativeHudCurrent(label, record) {
    if (!valid(label) || !has(label, 'DltNativeBubbleTemplate') || label.__dltNativeValue !== nativeLabelText(record)) return false;
    return text(label) === nativeLabelText(record);
}
function resetNativeLayoutState(label) {
    // A recycled native row (or a cleared label) must be able to use the
    // first-pass layout path again. Only our own attributes are touched.
    try {
        if (typeof label.GetAttributeString !== 'function') return;
        var keys = ['dlt_native_nudge_after_w', 'dlt_native_nudge_after_h', 'dlt_native_nudge_done', 'dlt_native_nudge_state', 'dlt_native_nudge_at', 'dlt_native_nudge_w', 'dlt_native_nudge_h', 'dlt_native_nudge_elapsed', 'dlt_native_layout_at', 'dlt_native_birth', 'dlt_native_nudge', 'dlt_native_nudged',
            'dlt_native_reflow_done', 'dlt_native_reflow_flags', 'dlt_native_value', 'dlt_native_original', 'dlt_native_message',
            'dlt_native_row_gate', 'dlt_native_root_gate'];
        for (var i = 0; i < keys.length; i++) label.SetAttributeString(keys[i], '');
    } catch (_) {}
}
// The engine assigns layout offsets only to panels it has laid out. This
// separates "already laid out and empty" from "never laid out", without
// depending on a translation or changing any native panel.
function nativeLabelPositioned(label) {
    if (!valid(label)) return false;
    try { return typeof label.actualxoffset === 'number' && typeof label.actualyoffset === 'number'; } catch (_) { return false; }
}
function clearNativeHudLabel(label) {
    if (!valid(label) || !has(label, 'DltNativeBubbleTemplate')) return;
    try { if (label.id === 'DltNativeText' && label.GetAttributeString('dlt_native_owned', '') !== '1') return; } catch (_) { return; }
    try { if (typeof label.SetAttributeString === 'function') label.SetAttributeString('dlt_local_command', ''); } catch (_) {}
    var result = writeNativeHudLabel(label, null, true);
    if (result !== 2) {
        // Clearing must hide the old value even if its native setter throws.
        try { label.style.opacity = '0'; } catch (_) {}
        try { var box = nativeBubbleBox(label); if (valid(box)) box.style.opacity = '0'; } catch (_) {}
    }
    label.__dltNativeValue = ''; label.__dltNativeAttempt = null;
    resetNativeLayoutState(label);
}
function clearNativeHudBindings() {
    for (var i = 0; i < state.records.length; i++) for (var j = 0; j < state.records[i].views.length; j++) {
        var view = state.records[i].views[j]; if (view.kind === 'hud' && valid(view.row)) clearNativeHudLabel(view.row.__dltLabel);
    }
    state.nativeChecks = [];
}
function updateNativeHudLabel(record, view, host) {
    var label = null, fallback = null;
    for (var c = 0, n = Math.min(count(host), 16); c < n; c++) {
        var candidate = child(host, c); if (!valid(candidate)) continue;
        if (has(candidate, 'DltNativeBubbleBox')) {
            var nested = find(candidate, 'DltBubbleTranslation');
            if (valid(nested) && has(nested, 'DltNativeBubbleTemplate')) fallback = nested;
            continue;
        }
        if (!has(candidate, 'DltNativeBubbleTemplate')) continue;
        if (candidate.id === 'DltBubbleTranslation') fallback = candidate;
        try { if (candidate.id === 'DltNativeText' && candidate.GetAttributeString('dlt_native_owned', '') === '1') { label = candidate; break; } } catch (_) {}
    }
    if (!label) label = fallback;
    if (!valid(label) || !has(label, 'DltNativeBubbleTemplate') || !inside(label, host)) {
        waitForHud(record, view, 'template-missing'); return false;
    }
    var hadValue = !!label.__dltNativeValue, repairingHost = valid(view.row.__dltLabel) && view.row.__dltLabel !== label && nativeBubbleHost(view.row.__dltLabel) !== host;
    var value = nativeLabelText(record), recoveringHidden = ownHudLabelHidden(label), changed = !nativeHudCurrent(label, record) || !labelFontCurrent(label) || recoveringHidden;
    if (valid(view.row.__dltLabel) && view.row.__dltLabel !== label) clearNativeHudLabel(view.row.__dltLabel);
    view.row.__dltLabel = label;
    if (changed) {
        var previous = label.__dltNativeAttempt, key = nativeHudUpdateKey(record);
        if (previous && previous.key === key && (previous.failures >= 2 || (!recoveringHidden && previous.attempts >= 2))) return false;
        label.__dltNativeAttempt = { key: key, attempts: previous && previous.key === key ? previous.attempts + 1 : 1,
            failures: previous && previous.key === key ? previous.failures : 0 };
        // First write only: was the native label already part of the engine
        // layout before any translation existed? count=1 means it was.
        if (!hadValue) {
            var preSource = hudSource(view.row);
            audit('hud-layout-before', record.id, null, null, nativeLabelPositioned(label) ? 1 : 0, hudLayoutEvidence(label, preSource.text, host, view.row));
        }
        var applied = writeNativeHudLabel(label, record, false);
        if (applied !== 1) {
            label.__dltNativeAttempt.failures++;
            if (view.writeFailure !== applied) { view.writeFailure = applied; audit('hud-native-write-failed', record.id, null, null, applied, null, nativeAncestry(label)); }
            return false;
        }
        label.__dltNativeAttempt.failures = 0;
        view.writeFailure = 0; label.__dltNativeValue = value; label.__dltFontSize = state.config.fontSize;
        if (label.id === 'DltNativeText' && !label.__dltBirthLogged) { label.__dltBirthLogged = true; audit('hud-native-born', record.id); }
        var localId = publishNativeLocalUpdate(label, record);
        audit('hud-direct-applied', record.id, null, null, localId ? 1 : 0, null, nativeAncestry(label), label.__dltNativeWriteMs);
        if (repairingHost) { state.metrics.hudHostRepairs++; audit('hud-host-repaired', record.id); }
        if (recoveringHidden && hadValue) { state.metrics.hudHiddenRepairs++; audit('hud-hidden-repaired', record.id); }
        audit('hud-template-bound', record.id);
        state.nativeChecks = state.nativeChecks.filter(function (entry) { return entry.view !== view; });
        if (state.nativeChecks.length >= 64) state.nativeChecks.shift();
        state.nativeChecks.push({ record: record, view: view, label: label, due: Date.now() + 200, revision: record.revision, sample: 1, localId: localId, localReceiptLogged: false });
    }
    state.metrics.hudRendered++;
    if (view.displayState) { state.metrics.hudRetryRecovered++; audit('hud-restored', record.id); }
    view.displayState = ''; record.hudRetryUntil = 0; audit('hud-written', record.id);
    return true;
}
function checkNativeHudTemplates() {
    if (!state.config.enabled || !nativeDisplay()) { state.nativeChecks = []; return; }
    for (var i = 0, countChecks = Math.min(2, state.nativeChecks.length); i < countChecks; i++) {
        var entry = state.nativeChecks.shift();
        if (state.recordsById[entry.record.id] !== entry.record || entry.record.revision !== entry.revision || !valid(entry.label)) continue;
        if (Date.now() < entry.due) { state.nativeChecks.push(entry); continue; }
        if (!valid(entry.view.row) || entry.view.row.__dltLabel !== entry.label || entry.view.row.__dltRecord !== entry.record || entry.view.row.__dltSession !== state.session) continue;
        var source = hudSource(entry.view.row), evidence = hudLayoutEvidence(entry.label, source.text, source.host, entry.view.row);
        if (entry.localId && !entry.localReceiptLogged) {
            var receipt = null;
            try { if (typeof entry.label.GetAttributeString === 'function') receipt = JSON.parse(entry.label.GetAttributeString('dlt_local_receipt', '')); } catch (_) {}
            if (receipt && receipt.id === entry.localId && typeof receipt.code === 'number' && receipt.code >= 1 && receipt.code <= 7 && receipt.code === Math.floor(receipt.code)) {
                audit('hud-local-receipt', entry.record.id, null, null, receipt.code, null, null, receipt.ms); entry.localReceiptLogged = true;
            } else if (entry.sample === 2) audit('hud-local-receipt', entry.record.id, null, null, nativeLocalMissingStatus(entry.label));
        }
        audit('hud-template-layout', entry.record.id, null, null, entry.sample, evidence, nativeAncestry(entry.label));
        var nudgeState = 0;
        try { if (typeof entry.label.GetAttributeString === 'function') nudgeState = Number(entry.label.GetAttributeString('dlt_native_nudge_state', '0')); } catch (_) {}
        if (nudgeState > 0 && nudgeState < 5 && !entry.nudgeStarted) {
            entry.nudgeStarted = true;
            audit('hud-nudge-start', entry.record.id, null, null, 1, {
                labelWidth: Number(entry.label.GetAttributeString('dlt_native_nudge_w', '0')),
                labelHeight: Number(entry.label.GetAttributeString('dlt_native_nudge_h', '0')) });
        }
        if (nudgeState >= 3 && nudgeState !== entry.nudgeOutcome) {
            entry.nudgeOutcome = nudgeState;
            audit(nudgeState === 3 ? 'hud-nudge-recovered' : 'hud-nudge-failed', entry.record.id, null, null, nudgeState, { labelWidth: Number(entry.label.GetAttributeString('dlt_native_nudge_after_w', '0')), labelHeight: Number(entry.label.GetAttributeString('dlt_native_nudge_after_h', '0')) }, null,
                Number(entry.label.GetAttributeString('dlt_native_nudge_elapsed', '0')));
        }

        try {
            var reflow = Number(entry.label.GetAttributeString('dlt_native_reflow_flags', '0'));
            if (reflow > 0 && reflow <= 31 && reflow !== entry.reflowLogged) {
                entry.reflowLogged = reflow;
                audit('hud-root-reflow', entry.record.id, null, null, reflow, evidence);
            }
        } catch (_) {}
        if (entry.sample === 1) audit('hud-template-render-state', entry.record.id, null, null, nativeRenderFlags(entry.record, entry.label));
        if ((evidence.labelWidth === 0 || evidence.labelHeight === 0) && evidence.sourceWidth > 0 && evidence.sourceHeight > 0) audit('hud-layout-stalled', entry.record.id, null, null, null, evidence);
        if ((entry.sample === 1 || nudgeState > 0 && nudgeState < 3 && entry.sample < 4) && !has(entry.view.row, 'Expired')) { entry.sample++; entry.due = Date.now() + (entry.sample === 2 ? 800 : 400); state.nativeChecks.push(entry); }
    }
}
