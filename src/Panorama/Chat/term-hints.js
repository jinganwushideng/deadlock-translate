var mountedControls = null, paintedHints = [];
function hideDraftHints() {
    paintedHints = [];
    if (!draftHintsVisible) return;
    draftHintsVisible = false;
    try {
        if (valid(draftHost)) draftHost.visible = false;
        context.SetHasClass('DltHintsOne', false);
        context.SetHasClass('DltHintsTwo', false);
    } catch (_) {}
}
function resetDraftHints() {
    draftHint = null;
    hideDraftHints();
}
function hintElement(type, parent, className, id) {
    var panel = $.CreatePanel(type, parent, id || '');
    panel.hittest = false; panel.hittestchildren = false;
    if (panel.SetAcceptsFocus) panel.SetAcceptsFocus(false);
    if (panel.SetAcceptsInput) panel.SetAcceptsInput(false);
    if (type === 'Label') panel.html = false;
    panel.AddClass(className);
    return panel;
}
function ensureDraftHost() {
    var controls = find(context, 'ChatControls');
    var parent = valid(controls) ? controls.GetParent() : null;
    if (!valid(parent) || !parent.MoveChildBefore) return false;
    if (valid(draftHost) && draftHost.GetParent() !== parent) {
        draftHost.visible = false;
        draftHost.DeleteAsync(0);
        draftHost = null;
    }
    if (!valid(draftHost)) {
        draftRows = []; draftSlots = [];
        mountedControls = null;
        draftHost = hintElement('Panel', parent, 'DltTermHints', 'DltTermHints');
        draftHost.visible = false;
    }
    if (mountedControls !== controls) {
        parent.MoveChildBefore(draftHost, controls);
        mountedControls = controls;
    }
    return true;
}
function hintSlot(index) {
    if (draftSlots[index]) return draftSlots[index];
    var n = Math.floor(index / 3);
    var row = draftRows[n] || (draftRows[n] = hintElement('Panel', draftHost, 'DltHintRow'));
    var card = hintElement('Panel', row, 'DltHintCard');
    var icon = hintElement('Image', card, 'DltHintIcon');
    var fallback = hintElement('Label', card, 'DltHintFallback');
    fallback.text = '词';
    var copy = hintElement('Panel', card, 'DltHintCopy');
    return draftSlots[index] = { card: card, icon: icon, fallback: fallback,
        zh: hintElement('Label', copy, 'DltHintZh'), en: hintElement('Label', copy, 'DltHintEn'),
        digit: hintElement('Label', card, 'DltHintDigit'), strike: hintElement('Panel', card, 'DltHintStrike') };
}
function showHintChoice(slot, index, english) {
    var choices = state.liveDraft.choices;
    var off = choices.all !== (choices.names.indexOf(english.trim()) >= 0);
    var mask = state.config.hintKeyMask;
    var digit = state.config.outgoingTermHintModifier !== 'off' && (mask === undefined || !!(mask & (1 << index)));
    if (slot.off === off && slot.showDigit === digit) return;
    slot.off = off; slot.showDigit = digit;
    slot.digit.visible = digit;
    slot.digit.text = String(index);
    slot.strike.visible = off;
    feedStyle(slot.digit, {ignoreParentFlow:'true', verticalAlign:'bottom', horizontalAlign:'left',
        width:'13px', height:'15px', fontSize:'12px', fontWeight:'bold', textAlign:'center',
        color:'#fff4db', backgroundColor:'#111a18f5', borderRadius:'3px'});
    feedStyle(slot.strike, {ignoreParentFlow:'true', verticalAlign:'center', width:'100%',
        height:'2px', backgroundColor:'#dddddd'});
    feedStyle(slot.card, {opacity:off ? '0.54' : '1', saturation:off ? '0' : '1'});
}
function toggleHint(event) {
    var current = state.liveDraft, index = event.hintSlot;
    if (!current || !current.value || current.used || !inputOpen() || settingsVisible() ||
        !draftHintsEnabled() || state.config.outgoingTermHintModifier === 'off') return;
    var choices = current.choices, view = null;
    for (var i = choices.views.length - 1; i >= 0; i--) {
        if (choices.views[i].seq === event.hintTicket) { view = choices.views[i]; break; }
    }
    if (!view || !view.items.length || index < 0 || index > view.items.length || index !== Math.floor(index)) return;
    if (index === 0) {
        choices.all = !choices.all; choices.names = [];
    } else {
        var name = view.items[index-1].en.trim().toLowerCase(), pos = choices.names.indexOf(name);
        if (pos >= 0) choices.names.splice(pos, 1);
        else if (choices.names.length < 32) choices.names.push(name);
    }
    if (draftHintsVisible) renderDraftHints(paintedHints);
}
function draftDisplay() {
    var mode = state.config.outgoingTermHintDisplay;
    return mode === 'zh' || mode === 'en' ? mode : 'bilingual';
}
function renderDraftHints(items) {
    if (!Array.isArray(items) || !items.length || !ensureDraftHost()) { hideDraftHints(); return; }
    var mode = draftDisplay(), count = Math.min(items.length, 6);
    for (var i = 0; i < count; i++) {
        var item = items[i], slot = hintSlot(i);
        var english = item.en.toLowerCase(), chinese = item.zh.toLowerCase();
        var matched = typeof item.matched === 'string' ? item.matched.trim() : '';
        var alias = matched && matched.toLowerCase() !== english && matched.toLowerCase() !== chinese;
        var path = item.icon;
        if (path === undefined && Object.prototype.hasOwnProperty.call(draftIcons, english))
            path = 'file://{images}/' + draftIcons[english];
        path = typeof path === 'string' && /^(file:\/\/\{images\}\/|s2r:\/\/panorama\/images\/)\S+$/i.test(path) ? path : '';
        var signature = JSON.stringify([mode, item.kind, path, matched, item.zh, item.en]);
        if (slot.signature === signature) {
            if (!slot.card.visible) slot.card.visible = true;
            showHintChoice(slot, i+1, english);
            continue;
        }
        if (path && slot.path !== path) slot.icon.SetImage(path);
        slot.path = path;
        slot.icon.visible = !!path;
        slot.fallback.visible = !path;
        slot.card.SetHasClass('DltHintHero', item.kind === 'hero');
        slot.card.SetHasClass('DltHintItem', item.kind === 'item');
        slot.card.SetHasClass('DltHintAbility', item.kind === 'ability');
        slot.card.SetHasClass('DltHintSingleLanguage', mode !== 'bilingual');
        slot.zh.text = alias ? matched + ' → ' + item.zh : item.zh;
        slot.en.text = mode === 'en' && alias ? matched + ' → ' + item.en : item.en;
        slot.zh.visible = mode !== 'en';
        slot.en.visible = mode !== 'zh';
        slot.card.visible = true;
        slot.signature = signature;
        showHintChoice(slot, i+1, english);
    }
    for (var s = count; s < draftSlots.length; s++) if (draftSlots[s].card.visible) draftSlots[s].card.visible = false;
    var sameRows = draftHintsVisible && (paintedHints.length > 3) === (count > 3);
    paintedHints = items;
    if (sameRows && draftHost.visible) return;
    for (var r = 0; r < draftRows.length; r++) draftRows[r].visible = r * 3 < count;
    draftHintsVisible = true;
    context.SetHasClass('DltHintsOne', count <= 3);
    context.SetHasClass('DltHintsTwo', count > 3);
    if (!draftHost.visible) draftHost.visible = true;
}
function draftHintsEnabled() {
    return draftHintsSupported && state.config.enabled === true && state.config.outgoingEnabled === true &&
        state.config.outgoingTermHints === true;
}
function updateDraftHints(open, now) {
    if (!open || !state.online || !draftHintsEnabled() || !canReadHints() ||
        state.closeWatch || state.pendingHotkey || settingsVisible()) { resetDraftHints(); return; }
    var draft = state.liveDraft;
    if (!draft || draft.input !== state.input || draft.used || !draft.value || draft.value.length > 1024) {
        resetDraftHints(); return;
    }
    var version = state.config.hintRevision, correct = state.config.heroNameCorrectionEnabled, display = draftDisplay() + ":" + state.config.outgoingTermHintModifier + ":" + state.config.hintKeyMask;
    if (!draftHint || draftHint.draft !== draft || version !== draftHint.version || correct !== draftHint.correct) {
        // IME edits can replace the tail, even when every matched word is unchanged.
        // Preserve the ordered, still-present prefix so old shortcut slots never move.
        if (!draftHint || draft.epoch !== draftHint.draft.epoch || draft.input !== draftHint.draft.input ||
            draft.channel !== draftHint.draft.channel || draftHint.version !== version || draftHint.correct !== correct) hideDraftHints();
        else if (draftHintsVisible && draft.value.indexOf(draftHint.draft.value) !== 0) {
            var lower = draft.value.toLowerCase(), pos = 0, keep = 0;
            for (; keep < paintedHints.length; keep++) {
                var token = (paintedHints[keep].matched || '').toLowerCase();
                var at = token ? lower.indexOf(token, pos) : -1;
                if (at < 0) break;
                pos = at + token.length;
            }
            if (keep !== paintedHints.length) renderDraftHints(paintedHints.slice(0, keep));
        }
        draftHint = { draft: draft, version: version, correct: correct, display: display, due: now + 100, items: null };
    } else if (draftHint.display !== display) {
        draftHint.display = display;
        try { renderDraftHints(draftHint.items || paintedHints); } catch (_) { hideDraftHints(); }
    }
}
function acceptDraftHints(ticket, sentSeq, age, reply) {
    if (!ticket || draftHint !== ticket || ticket.items || ticket.draft !== state.liveDraft) return;
    if (age < 0 || age > 4500 || !reply || reply.seq !== sentSeq || !Array.isArray(reply.items)) return;
    if (!draftHintsEnabled() || !inputOpen() || !canReadHints() || settingsVisible() ||
        state.closeWatch || state.pendingHotkey || ticket.version !== state.config.hintRevision ||
        ticket.correct !== state.config.heroNameCorrectionEnabled || ticket.draft.epoch !== state.chatTarget.epoch) { resetDraftHints(); return; }
    if (text(state.input).trim() !== ticket.draft.value) {
        rememberDraft();
        updateDraftHints(true, Date.now());
        return;
    }
    ticket.items = reply.items.slice(0, 6);
    // Resolve delayed number keys against the cards visible at key-down.
    var views = ticket.draft.choices.views;
    views.push({seq:sentSeq, items:ticket.items});
    if (views.length > 8) views.shift();
    state.forcePoll = true;
    try { renderDraftHints(ticket.items); } catch (_) { hideDraftHints(); }
}

