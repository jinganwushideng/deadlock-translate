function queueRender(record) { if (!record.renderQueued) { record.renderQueued = true; state.render.push(record); } }
function hasLiveBubble(record) {
    return record.views.some(function (view) { return view.kind === 'hud' && valid(view.row) && !has(view.row, 'Expired') && view.row.__dltRecord === record && state.hud.some(function (entry) { return inside(view.row, entry.panel); }); });
}
function nextRender(preferBubble) {
    if (preferBubble) for (var i = 0; i < state.render.length; i++) if (hasLiveBubble(state.render[i])) return state.render.splice(i, 1)[0];
    return state.render.shift();
}
// Use the live source's ancestry, rather than the first duplicate MessageContents ID.
// Retired snippets may remain attached with exactly the same IDs.
function displayHidden(panel) {
    for (var depth = 0; depth < 32 && valid(panel); depth++) {
        try {
            var style = panel.style || {};
            if (panel.visible === false || style.visibility === 'collapse' || style.visibility === 'hidden' || zeroOpacity(style.opacity)) return true;
            panel = panel.GetParent ? panel.GetParent() : null;
        } catch (_) { return true; }
    }
    return false;
}
function hudSource(row) {
    var first = find(row, 'MessageText'), selected = first;
    if (!valid(first) || displayHidden(first)) {
        var stack = [row]; selected = null;
        for (var budget = 0; budget < 48 && stack.length; budget++) {
            var item = stack.pop(); if (!valid(item)) continue;
            if (item.id === 'MessageText' && !displayHidden(item)) { selected = item; break; }
            if (has(item, 'DltNativeBubbleBox') || has(item, 'DltBubbleTranslation')) continue;
            for (var i = Math.min(count(item), 16) - 1; i >= 0; i--) stack.push(child(item, i));
        }
        if (!selected) selected = first;
    }
    var host = selected;
    for (var depth = 0; depth < 16 && valid(host) && host !== row; depth++) {
        if (host.id === 'MessageContents') return { text: selected, host: host };
        try { host = host.GetParent(); } catch (_) { break; }
    }
    return { text: selected, host: row };
}
function nativeDisplayState(view, record) {
    var row = view.row;
    if (!valid(row)) return 'panel-gone';
    if (has(row, 'Expired')) return 'native-expired';
    if (row.__dltRecord !== record || row.__dltFingerprint !== view.fingerprint || row.__dltSession !== state.session) return 'message-changed';
    if (!inside(row, ROOT)) return 'detached';
    if (displayHidden(row)) return 'hidden';
    if (!state.hud.some(function (entry) { return inside(row, entry.panel); })) return 'container-missing';
    var source = hudSource(row);
    if (!valid(source.text) || !valid(source.host)) return 'host-missing';
    if (displayHidden(source.text)) return 'hidden';
    if (normalized(text(source.text)) !== record.original) return 'message-changed';
    return '';
}
function waitForHud(record, view, reason) {
    if (view.displayState !== reason) { view.displayState = reason; state.metrics.hudWaits++; audit('hud-wait', record.id, null, reason); }
    if (record.hudRetryQueued) return;
    if (state.hudRetries.length >= 64) {
        var dropped = state.hudRetries.shift(); dropped.hudRetryQueued = false;
        state.metrics.hudRetryDropped++; audit('hud-retry-ended', dropped.id, null, 'queue-full');
    }
    record.hudRetryQueued = true;
    record.hudRetryUntil = record.hudRetryUntil || Date.now() + 30000;
    record.hudRetryAt = Date.now() + 400;
    state.hudRetries.push(record);
}
function retryHud() {
    // Fixed work budget; reuse the existing scan loop instead of a per-message timer.
    for (var i = 0, n = Math.min(4, state.hudRetries.length); i < n; i++) {
        var record = state.hudRetries.shift(); record.hudRetryQueued = false;
        if (state.recordsById[record.id] !== record) continue;
        if (!record.hudRetryUntil) continue;
        if (Date.now() >= record.hudRetryUntil) {
            state.metrics.hudRetryDropped++; audit('hud-retry-ended', record.id, null, 'retry-expired'); continue;
        }
        if (Date.now() < record.hudRetryAt) { record.hudRetryQueued = true; state.hudRetries.push(record); continue; }
        queueRender(record);
    }
}
function independentDisplay() { return state.config.incomingDisplayMode === 'independent' || state.config.incomingDisplayMode === 'both'; }
function nativeDisplay() { return state.config.incomingDisplayMode !== 'independent'; }
function appearance(options) {
    var c = state.config, o = options || {};
    function number(key, fallback, min, max) { var n = Number(o[key]); return isFinite(n) ? Math.max(min, Math.min(max, n)) : fallback; }
    return { mode: o.mode || c.incomingDisplayMode || 'native', opacity: number('opacity', Number(c.incomingOpacity) || 90, 20, 100),
        width: number('width', Number(c.incomingFeedWidth) || 340, 240, 600), position: o.position || c.incomingFeedPosition || 'center-left',
        offsetX: number('offsetX', typeof c.incomingFeedOffsetX === 'number' ? c.incomingFeedOffsetX : 28, 0, 120), offsetY: number('offsetY', Number(c.incomingFeedOffsetY) || 0, 0, 120),
        fontSize: number('fontSize', Number(c.fontSize) || 17, 12, 24), seconds: number('seconds', Number(c.incomingFeedSeconds) || 8, 3, 15), lines: number('lines', Number(c.incomingFeedLines) || 3, 1, 10),
        showHeroName: typeof o.showHeroName === 'boolean' ? o.showHeroName : c.incomingShowHeroName !== false,
        showAccountName: typeof o.showAccountName === 'boolean' ? o.showAccountName : c.incomingShowAccountName !== false,
        heroNamePosition: o.heroNamePosition || c.incomingHeroNamePosition || 'before', chineseNameStyle: o.chineseNameStyle || c.chineseNameStyle || 'current' };
}
