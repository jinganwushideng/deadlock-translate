function feedCaption(record, options) {
    var channel = record.displayChannel || record.channel;
    var channelName = channel === 'team' ? '友军' : channel === 'all' ? '全体' : channel === 'party' ? '小队' : '聊天';
    var identity = identityText(record, options, true);
    return (identity ? identity.slice(0, 100) + ' · ' : '') + channelName + (record.stage === 'local' ? ' · 本地复用' : record.stage === 'quality' ? ' · 大模型翻译' : ' · 免费翻译');
}
function layoutFeed(panel, options) {
    var o = options || appearance(), signature = JSON.stringify(o);
    if (panel.__dltLayout === signature) return;
    panel.__dltLayout = signature;
    var horizontal = /left$/.test(o.position) ? 'left' : /right$/.test(o.position) ? 'right' : 'center';
    var vertical = /^top/.test(o.position) ? 'top' : /^bottom/.test(o.position) ? 'bottom' : 'center';
    // Panorama percentage limits can resolve against a transient settings/layout
    // parent. Honor the requested pixel width through every owned layer instead.
    var style = { width: o.width + 'px', minWidth: o.width + 'px', maxWidth: o.width + 'px', overflow: 'noclip', opacity: String(o.opacity / 100), horizontalAlign: horizontal, verticalAlign: vertical, marginLeft: '0px', marginRight: '0px', marginTop: '0px', marginBottom: '0px' };
    style[horizontal === 'right' ? 'marginRight' : 'marginLeft'] = o.offsetX + 'px';
    style[vertical === 'bottom' ? 'marginBottom' : 'marginTop'] = o.offsetY + 'px'; feedStyle(panel, style);
}
function layoutFeedDensity(slots, options) {
    var compact = options.lines > 5, height = compact ? Math.floor(540 / options.lines) - 6 : 84;
    var signature = options.lines + '|' + options.width, cardWidth = options.width + 'px';
    var textWidth = Math.max(120, options.width - (compact ? 16 : 20) - 3) + 'px';
    for (var i = 0; i < slots.length; i++) {
        var slot = slots[i]; if (slot.density === signature) continue; slot.density = signature;
        feedStyle(slot.panel, { flowChildren: 'down', width: cardWidth, minWidth: cardWidth, maxWidth: cardWidth, borderRadius: '4px', height: 'fit-children', minHeight: compact ? '32px' : '42px', maxHeight: height + 'px', padding: compact ? '4px 8px' : '7px 10px' });
        feedStyle(slot.title, { width: textWidth, minWidth: textWidth, maxWidth: textWidth, marginRight: '0px', whiteSpace: 'nowrap', fontSize: compact ? '11px' : '13px', maxHeight: compact ? '14px' : '20px' });
        feedStyle(slot.text, { width: textWidth, minWidth: textWidth, maxWidth: textWidth, whiteSpace: 'normal', maxHeight: compact ? Math.max(18, height - 22) + 'px' : '50px' });
    }
}
function feedStyle(panel, values) { for (var key in values) { try { panel.style[key] = values[key]; } catch (_) {} } }
function revealFeedPanel(panel) {
    if (!valid(panel) || !ownHudLabelHidden(panel)) { if (valid(panel)) panel.__dltFeedRestore = null; return false; }
    var signature = [panel.visible, panel.style.visibility, panel.style.opacity].join('|'), attempt = panel.__dltFeedRestore;
    if (attempt && attempt.key === signature && attempt.count >= 2) return false;
    panel.__dltFeedRestore = { key: signature, count: attempt && attempt.key === signature ? attempt.count + 1 : 1 };
    try {
        if (panel.visible === false) panel.visible = true;
        if (panel.style.visibility === 'collapse' || panel.style.visibility === 'hidden') panel.style.visibility = 'visible';
        if (zeroOpacity(panel.style.opacity)) panel.style.opacity = '1';
    } catch (_) { return false; }
    return !ownHudLabelHidden(panel);
}
function feedEvidence(slot) {
    function number(panel, key) { try { var n = panel[key]; return typeof n === 'number' && isFinite(n) ? n : null; } catch (_) { return null; } }
    var flags = 0, panels = [state.feed, slot.panel, slot.title, slot.text];
    for (var i = 0; i < panels.length; i++) {
        if (ownHudLabelHidden(panels[i])) flags |= 1 << i;
        try {
            if (typeof panels[i].BReadyForDisplay === 'function' && !panels[i].BReadyForDisplay()) flags |= 64;
            if (typeof panels[i].BIsTransparent === 'function' && panels[i].BIsTransparent()) flags |= 128;
        } catch (_) {}
    }
    if (!inside(state.feed, ROOT)) flags |= 16;
    try { if (slot.panel.GetParent() !== state.feed || slot.title.GetParent() !== slot.panel || slot.text.GetParent() !== slot.panel) flags |= 32; } catch (_) { flags |= 32; }
    if (number(slot.text, 'actuallayoutwidth') === 0 || number(slot.text, 'actuallayoutheight') === 0) flags |= 256;
    return { rootWidth: number(state.feed, 'actuallayoutwidth'), rootHeight: number(state.feed, 'actuallayoutheight'),
        rootX: number(state.feed, 'actualxoffset'), rootY: number(state.feed, 'actualyoffset'),
        cardWidth: number(slot.panel, 'actuallayoutwidth'), cardHeight: number(slot.panel, 'actuallayoutheight'),
        textWidth: number(slot.text, 'actuallayoutwidth'), textHeight: number(slot.text, 'actuallayoutheight'),
        flags: flags, remainingMs: Math.max(0, slot.until - Date.now()) };
}
function sampleFeed() {
    for (var i = 0, n = Math.min(2, state.feedChecks.length); i < n; i++) {
        var check = state.feedChecks.shift(), slot = check.slot;
        if (check.record !== slot.record || !valid(slot.panel) || !valid(slot.text) || !valid(state.feed) || Date.now() >= slot.until || !showRecord(slot.record)) continue;
        if (Date.now() < check.due) { state.feedChecks.push(check); continue; }
        audit('feed-layout', slot.record.id, null, null, check.sample, null, null, null, feedEvidence(slot));
        if (check.sample === 1) { check.sample = 2; check.due = Date.now() + 750; state.feedChecks.push(check); }
    }
}
function clearFeed(remove) {
    for (var i = 0; i < state.feedSlots.length; i++) {
        var slot = state.feedSlots[i];
        if (slot.record) slot.record.feedEnded = true;
        if (valid(slot.panel)) slot.panel.visible = false;
        if (valid(slot.title)) slot.title.text = '';
        if (valid(slot.text)) slot.text.text = '';
        slot.record = null;
    }
    if (remove) {
        if (valid(state.feed) && state.feed.__dltOwnedFeed && inside(state.feed, ROOT)) {
            try { state.feed.DeleteAsync(0); } catch (_) {}
        }
        state.feed = null; state.feedSlots = [];
    }
    state.feedChecks = [];
}
function ensureFeed() {
    if (valid(state.feed) && inside(state.feed, ROOT) && state.feedSlots.length === 10 && state.feedSlots.every(function (slot) { return valid(slot.panel) && valid(slot.title) && valid(slot.text) && slot.panel.GetParent() === state.feed && slot.title.GetParent() === slot.panel && slot.text.GetParent() === slot.panel; })) return true;
    if (Date.now() < state.nextFeedCreate) return false;
    var previous = state.feedSlots.slice(0, 10);
    for (var oldSlot = 0; oldSlot < previous.length; oldSlot++) if (valid(previous[oldSlot].panel) && previous[oldSlot].panel.__dltOwnedFeedSlot) previous[oldSlot].panel.visible = false;
    if (valid(state.feed) && state.feed.__dltOwnedFeed && inside(state.feed, ROOT)) { try { state.feed.visible = false; state.feed.DeleteAsync(0); } catch (_) {} }
    // Only own leaf controls; no native XML replacement, input handler or focus capture.
    try {
        state.feed = $.CreatePanel('Panel', ROOT, 'DltIncomingFeed'); state.feed.__dltOwnedFeed = true;
        state.feed.hittest = false; state.feed.hittestchildren = false;
        feedStyle(state.feed, { flowChildren: 'down', width: '350px', height: 'fit-children', maxHeight: '600px',
            visibility: 'visible', horizontalAlign: 'left', verticalAlign: 'center', marginLeft: '28px', marginTop: '0px' });
        state.feedSlots = [];
        for (var i = 0; i < 10; i++) {
            var panel = $.CreatePanel('Panel', state.feed, 'DltFeedSlot' + i);
            panel.__dltOwnedFeedSlot = true;
            panel.hittest = false; panel.hittestchildren = false; panel.visible = false;
            feedStyle(panel, { flowChildren: 'down', width: '100%', height: 'fit-children', maxHeight: '110px',
                backgroundColor: '#191d1dec', borderLeft: '3px solid #b99860', padding: '7px 10px', marginBottom: '6px' });
            var title = $.CreatePanel('Label', panel, 'DltFeedTitle' + i), label = $.CreatePanel('Label', panel, 'DltFeedText' + i);
            title.html = label.html = false; title.hittest = label.hittest = false;
            feedStyle(title, { color: '#c7ae80', fontSize: '13px', width: '100%', maxHeight: '20px', textOverflow: 'ellipsis' });
            feedStyle(label, { color: '#f0e5d0', width: '100%', height: 'fit-children', maxHeight: '70px', whiteSpace: 'normal', textOverflow: 'shrink' });
            state.feedSlots.push({ panel: panel, title: title, text: label, record: null, until: 0, shownAt: 0, revision: 0 });
        }
        for (var i = 0; i < previous.length; i++) {
            var old = previous[i], replacement = state.feedSlots[i];
            if (!old.record || old.until <= Date.now()) continue;
            replacement.record = old.record; replacement.until = old.until; replacement.shownAt = old.shownAt; replacement.revision = old.revision;
            replacement.title.text = old.caption || ''; replacement.caption = old.caption || '';
            replacement.text.text = old.record.translation; replacement.text.style.fontSize = state.config.fontSize + 'px'; replacement.panel.visible = true;
        }
        state.nextFeedCreate = 0; audit('feed-mounted'); return true;
    } catch (_) { state.nextFeedCreate = Date.now() + 3000; audit('feed-unavailable'); return false; }
}
function maintainFeed() {
    maintainDisplayPreview();
    var mode = state.config.incomingDisplayMode || 'native';
    if (state.feedMode !== mode) {
        if (mode === 'native') clearFeed(false); state.feedMode = mode; state.hudRetries = [];
        // Existing original messages remain untouched; remove only our native translations.
        for (var i = 0; i < state.records.length; i++) for (var v = 0; v < state.records[i].views.length; v++) {
            state.records[i].hudRetryQueued = false; state.records[i].hudRetryUntil = 0;
            var view = state.records[i].views[v];
            if (mode === 'independent' && view.kind === 'hud' && valid(view.row) && valid(view.row.__dltLabel)) clearNativeHudLabel(view.row.__dltLabel);
        }
        audit('display-mode');
    }
    if (!state.config.enabled || mode === 'native') { if (valid(state.feed)) state.feed.visible = false; return; }
    if (state.feed && !ensureFeed()) return;
    if (!valid(state.feed)) return;
    if (revealFeedPanel(state.feed)) { state.feed.__dltLayout = null; audit('feed-restored', null, null, null, 1); }
    layoutFeed(state.feed); layoutFeedDensity(state.feedSlots, appearance());
    var now = Date.now(), maxLines = Math.max(1, Math.min(10, Number(state.config.incomingFeedLines) || 3));
    for (var i = 0; i < state.feedSlots.length; i++) {
        var slot = state.feedSlots[i];
        if (slot.record && (now >= slot.until || i >= maxLines)) {
            audit('feed-ended', slot.record.id); state.metrics.feedExpired++;
            slot.record.feedEnded = true; slot.record = null; slot.panel.visible = false; slot.title.text = ''; slot.text.text = '';
        }
        if (slot.record) {
            if (!showRecord(slot.record)) { slot.panel.visible = false; continue; }
            var restored = revealFeedPanel(slot.panel), titleRestored = revealFeedPanel(slot.title), textRestored = revealFeedPanel(slot.text);
            if (restored || titleRestored || textRestored) audit('feed-restored', slot.record.id, null, null, (restored ? 2 : 0) | (titleRestored ? 4 : 0) | (textRestored ? 8 : 0), null, null, null, feedEvidence(slot));
            updateLabel(slot.text, slot.record.translation);
            var caption = feedCaption(slot.record, appearance());
            if (slot.title.text !== caption) { slot.title.text = caption; slot.caption = caption; }
        }
    }
    sampleFeed();
}
function renderFeed(record) {
    // Native HUD binding proves this is a current received message, not old history
    // discovered by opening chat. Preserve eligibility after that bubble expires.
    if (!showRecord(record) || !record.hudSeen || record.feedEnded || !record.translation || Date.now() - record.created > 90000) return;
    if (!ensureFeed()) return;
    maintainFeed(); state.feed.visible = true;
    var slot = null, assigned = false, now = Date.now(), maxLines = Math.max(1, Math.min(10, Number(state.config.incomingFeedLines) || 3));
    for (var i = 0; i < maxLines; i++) if (state.feedSlots[i].record === record) slot = state.feedSlots[i];
    if (!slot) {
        for (var i = 0; i < maxLines; i++) if (!state.feedSlots[i].record) { slot = state.feedSlots[i]; break; }
        if (!slot) {
            slot = state.feedSlots[0];
            for (var i = 1; i < maxLines; i++) if (state.feedSlots[i].shownAt < slot.shownAt) slot = state.feedSlots[i];
            slot.record.feedEnded = true; state.metrics.feedDropped++; audit('feed-displaced', slot.record.id);
        }
        slot.record = record; slot.shownAt = now; assigned = true;
        slot.until = now + Math.max(3, Math.min(15, Number(state.config.incomingFeedSeconds) || 8)) * 1000;
    }
    var caption = feedCaption(record, appearance());
    if (!assigned && slot.revision === record.revision && slot.title.text === caption && slot.text.text === record.translation && slot.panel.visible !== false) return;
    slot.title.text = caption;
    slot.caption = slot.title.text;
    updateLabel(slot.text, record.translation); slot.panel.visible = true;
    slot.revision = record.revision; state.metrics.feedRendered++; audit('feed-written', record.id, null, null, null, null, null, null, feedEvidence(slot));
    state.feedChecks = state.feedChecks.filter(function (entry) { return entry.slot !== slot; });
    if (state.feedChecks.length >= 20) state.feedChecks.shift();
    state.feedChecks.push({ slot: slot, record: record, due: now + 250, sample: 1 });
}
