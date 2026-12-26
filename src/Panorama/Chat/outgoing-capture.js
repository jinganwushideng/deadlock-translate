function settingsVisible() { var window = ROOT.__dltActiveSettingsWindow; return state.openSettings || valid(window) && !window.__dltClosing; }
function inputOpen() { return nativeInputOpen(); }
function hasPendingOutgoing() {
    return Object.keys(state.outgoingKnown).some(function (id) { return !state.outgoingKnown[id].done; });
}
// Optional metadata only. Bodies are held solely by the existing task and the
// short-lived local echo observers, never included in status/log records.
function outgoingStatus(job, part, status, reason) {
    if (!state.statusSupported) return;
    if (status === 'waiting_input' || status === 'waiting_channel' || status === 'ready') {
        if (job.lastWait === status + ':' + (reason || '') + ':' + part) return;
        job.lastWait = status + ':' + (reason || '') + ':' + part;
        state.outgoingStatus = state.outgoingStatus.filter(function (x) { return x.id !== job.id || x.part !== part || ['waiting_input','waiting_channel','ready'].indexOf(x.state) < 0; });
    }
    state.outgoingStatus.push({ seq: ++state.statusSerial, id: job.id, part: part, state: status, channel: job.channel, at: Date.now(), reason: reason || '' });
    while (state.outgoingStatus.length > 96) state.outgoingStatus.shift();
    state.forcePoll = true;
}
function queueCaptured(job) {
    if (!job || !job.capture) return;
    if (job.captureRegistered) { job.result = null; outgoingStatus(job, 0, 'capture_ready'); }
    else state.outgoingQueue.push(job.capture);
    job.capture = null; state.forcePoll = true;
}
function outgoingDisplayMode() {
    if (!state.backendDisplayMode) return 'translation';
    return state.config.outgoingDisplayMode === 'bilingual' ? 'bilingual' : 'translation';
}
function hotkeyOutcome(reason) {
    if (!state.pendingHotkey) return;
    state.hotkeySeen = state.pendingHotkey.seq;
    state.pendingHotkey = null;
    noteChannel('hotkey', { result: reason });
    if (reason !== 'captured') audit('hotkey-dropped', null, null, reason === 'input-not-open' ? 'no-chat' : reason === 'unsupported-channel' ? 'unknown-channel' : reason.indexOf('backend-outdated') === 0 ? 'old-client' : reason);
    if (reason !== 'captured') logChannel('hotkey ignored: ' + reason);
}
function captureOutgoing(draft) {
    var held = state.pendingHotkey;
    if (settingsVisible()) { hotkeyOutcome('input-not-open'); return; }
    if (!state.config.outgoingEnabled) { hotkeyOutcome('disabled'); return; }
    if (!draft && !inputOpen()) {
        // The reported chat focus can lag the keypress by a bridge round trip. Keep the chord
        // for a short bounded window and retry instead of losing it silently.
        if (held && Date.now() - held.at > 2500) { state.metrics.hotkeyDrops++; hotkeyOutcome('input-not-open'); }
        return;
    }
    var input = state.input, value = draft ? draft.value : text(input).trim();
    if (!value) { hotkeyOutcome('empty'); return; }
    if (outgoingCharacterCount(value) > 80) { hotkeyOutcome('input-truncated'); return; }
    var capacity = Math.max(3, Math.min(32, Number(state.config.outgoingQueueLimit) || 3));
    var activeOutgoing = Object.keys(state.outgoingKnown).filter(function (id) { return !state.outgoingKnown[id].done; }).length;
    if (activeOutgoing >= capacity) { state.metrics.hotkeyDrops++; hotkeyOutcome('queue-full'); return; }
    var nativeName = nativeChannel();
    var labelName = labelChannel();
    // The native value is the truth; the label is the player's visible choice and covers older
    // builds without a readable property. PARTY is a distinct recipient, never an alias of ALLIES.
    var channel = draft ? draft.channel : nativeName || labelName;
    if (channel === 'party' && !state.partyAvailable) {
        state.metrics.hotkeyDrops++; hotkeyOutcome('backend-outdated-party');
        logChannel('party translation requires a matching backend; draft preserved'); return;
    }
    if (!channel) {
        state.metrics.hotkeyDrops++;
        noteChannel('capture-unsupported', { native: nativeName, label: labelName });
        logChannel('capture: unsupported channel; draft preserved');
        hotkeyOutcome('unsupported-channel');
        return;
    }
    if ((state.config.outgoingTargetLanguage || 'en') !== 'en' && !state.multiLanguageAvailable) {
        state.metrics.hotkeyDrops++; hotkeyOutcome('backend-outdated-language');
        logChannel('language target requires a matching backend; draft preserved'); return;
    }
    var id = draft ? 'send-'+String(held.seq) : 'out-' + String(++state.serial);
    var language = held && held.language;
    // A draft from a closed native input may already have been sent with Enter.
    var mode = draft && (!inputOpen() || draft.epoch !== state.chatTarget.epoch || draft.input !== input) ? 'translation' : outgoingDisplayMode();
    var captured = { id: id, text: value, channel: channel, displayMode: mode, separateBilingual: !!state.config.outgoingSeparateBilingual, splitLong: !!state.config.outgoingSplitLong,
        targetLanguage: language ? language.language : state.config.outgoingTargetLanguage || 'en', customLanguage: language ? language.name : state.config.outgoingCustomLanguage || '',
        customLanguageCode: language ? language.code : state.config.outgoingCustomLanguageCode || '' };
    var choices = (draft || state.liveDraft || {}).choices;
    if (choices && (choices.all || choices.names.length))
        captured.termSelection = {all:choices.all, names:choices.names.slice()};
    state.outgoingKnown[id] = { id: id, channel: channel, capture: captured, timeoutSeconds: state.config.outgoingTimeoutSeconds, ordinal: ++state.outgoingOrdinal, channelProof: draft ? draft.proof : capturedChannelProof(channel), created: Date.now(), attempted: false, done: false, waiting: false, retargets: 0,
        heroCorrectionToken: channel === 'party' ? null : draft ? draft.heroCorrectionToken : captureCorrectionToken(),
        retryAt: 0, before: '', restored: false, original: value, displayMode: mode };
    if (held && held.guarded) {
        var active = state.outgoingKnown[id];
        active.guarded = true;
        active.until = held.at + (held.precise ? Math.min(90, Number(active.timeoutSeconds) || 18) * 1000 : 5000);
        state.latestGuarded = id;
    }
    // New backends register the retained source immediately, but may not start
    // translation until the close gate releases it. Legacy backends keep the
    // snapshot locally until that gate, without receiving an unknown feature.
    if (draft) {
        draft.used = true;
        state.outgoingKnown[id].capture = null;
        state.outgoingQueue.push(captured); state.forcePoll = true;
    } else if (state.statusSupported) {
        captured.holdForInput = true; state.outgoingKnown[id].captureRegistered = true;
        state.outgoingQueue.push(captured); state.forcePoll = true;
    }
    noteChannel('capture', { native: nativeName, label: labelName, channel: channel });
    audit('hotkey-captured', id, channel);
    if (!draft || state.liveDraft === draft && inputOpen() && input === draft.input && text(input).trim() === value) {
        input.text = '';
        if (draft) rememberDraft('closed');
        requestNativeClose(id, channel);
    }
    hotkeyOutcome('captured');
}
