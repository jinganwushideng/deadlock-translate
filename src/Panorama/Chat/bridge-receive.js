function receive(payload) {
    if (payload.session && payload.session !== state.session) return false;
    if (payload.error) { audit('bridge-error'); state.metrics.errors++; try { $.Msg('[DLT] bridge response error (no message content logged)'); } catch (_) {} return false; }
    if (!state.pending || payload.seq !== state.pending.seq) return false;
    // A compact reply is valid only for the exact snapshot and process
    // acknowledged by this request. Otherwise ask for a full refresh.
    var stamp = payload.configStamp;
    var current = payload.session === state.session && payload.serverId &&
        payload.version === CLIENT_VERSION && payload.buildId === BUILD_ID &&
        typeof stamp === 'number' && stamp > 0 && stamp <= 2147483647 && Math.floor(stamp) === stamp;
    if (!payload.config && stamp) {
        if (current && state.pending.serverId === payload.serverId &&
            stamp === state.configStamp && stamp === state.pending.configStamp) payload.config = state.config;
        else state.forcePoll = true;
    }
    state.configStamp = 0;
    state.hotkeyAvailable = payload.hotkeyAvailable;
    var sentHint = state.pending.sentHint;
    var editorSent = state.pending.nativeEditor;
    var editorServerChanged = payload.serverId && state.serverId && payload.serverId !== state.serverId;
    var correctionAge = Date.now() - state.pending.at;
    var compatibleRosterReply = payload.session === state.session && typeof payload.serverId === 'string' && !!payload.serverId &&
        correctionAge >= 0 && correctionAge <= 4500 && payload.version === CLIENT_VERSION && payload.buildId === BUILD_ID &&
        payload.config && payload.config.heroNameCorrectionEnabled === true;
    if (compatibleRosterReply && payload.serverId === state.pending.serverId && Array.isArray(payload.capabilities) &&
        payload.capabilities.indexOf('hero-correction-roster-v1') >= 0) {
        state.heroRosterSupported = true;
        if (!state.heroCorrection) state.heroCorrection = { scene: null, sawLobby: false, seen: Object.create(null), matches: 0, last: null, proof: null };
    } else {
        if (state.heroRosterSupported) clearCorrectionProof();
        // The first reply can identify a new backend. Its capability can be
        // trusted only on a subsequent request addressed to that incarnation.
        if (compatibleRosterReply && payload.serverId !== state.pending.serverId) state.forcePoll = true;
    }
    state.lastReplyAt = Date.now();
    var accepted = state.pending.messages || [];
    for (var a = 0; a < accepted.length; a++) { for (var q = 0; q < state.outbox.length; q++) if (state.outbox[q].id === accepted[a].id) { state.outbox.splice(q, 1); break; } }
    state.metrics.submitted += accepted.length;
    var acceptedOutgoing = state.pending.outgoing || [];
    for (var o = 0; o < acceptedOutgoing.length; o++) {
        var admitted = state.outgoingKnown[acceptedOutgoing[o].id]; if (admitted) admitted.registrationAcked = true;
        state.outgoingQueue = state.outgoingQueue.filter(function (item) { return item.id !== acceptedOutgoing[o].id; });
    }
    var acknowledged = state.pending.outgoingSent || [];
    state.outgoingSent = state.outgoingSent.filter(function (id) { return acknowledged.indexOf(id) < 0; });
    var partAcknowledged = state.pending.outgoingPartAcks || [];
    state.outgoingPartAcks = state.outgoingPartAcks.filter(function (item) { return !partAcknowledged.some(function (ack) { return ack.id === item.id && ack.part === item.part; }); });
    var statusAcknowledged = state.pending.outgoingStatus || [];
    state.outgoingStatus = state.outgoingStatus.filter(function (item) { return !statusAcknowledged.some(function (ack) { return ack.seq === item.seq; }); });
    if (state.pending.refused) state.outgoingRefused = state.outgoingRefused.filter(function (e) { return !state.pending.refused.some(function (r) { return r.id === e.id && r.reason === e.reason; }); });
    state.pending = null; state.online = true;
    // A newly created chat adapter cannot inherit a keypress from the previous scene.
    if (payload.serverId && !state.serverId) state.hotkeySeen = payload.hotkey || 0;
    if (payload.serverId && state.serverId && payload.serverId !== state.serverId) {
        state.voiceShown = [];
        clearVoiceCaptions();
        state.outgoingQueue = []; state.outgoingSent = []; state.outgoingPartAcks = []; state.outgoingKnown = {}; state.nextSendAt = 0;
        state.pendingHotkey = null; state.closeWatch = null; state.outgoingRefused = [];
        state.deepSeekSeen = 0; state.expenseToast = null; state.sendLanguageRevision = null;
        state.echoes = []; state.outgoingStatus = []; state.channelFault = ''; state.recentOwn = [];
        state.hotkeySeen = payload.hotkey || 0;
        audit('bridge-reset');
        for (var s = 0; s < state.records.length; s++) {
            var retry = state.records[s];
            if (!retry.done && Date.now() - retry.created < 30000 && state.outbox.length < 64 && !state.outbox.some(function (m) { return m.id === retry.id; }))
                state.outbox.push({ id: retry.id, text: retry.original, sender: retry.sender, channel: retry.channel });
        }
    }
    if (payload.serverId) state.serverId = payload.serverId;
    var editorCurrent = ROOT.__dltNativeEditorCommand, editorResult = payload.nativeEditor;
    if (editorSent && editorCurrent && editorSent.id === editorCurrent.id && editorSent.request === editorCurrent.request) {
        if (editorServerChanged) editorResult = { id: editorSent.id, request: editorSent.request, state: 'error', message: '后台已重新启动，请保留当前文字，取消后重新编辑。' };
        else if (!editorResult && payload.capabilities && payload.capabilities.indexOf('native-settings-editor') < 0) editorResult = { id: editorSent.id, request: editorSent.request, state: 'error', message: '后台尚不支持原生输入，请成套更新后重试。' };
        if (editorResult && editorResult.id === editorSent.id && editorResult.request === editorSent.request) {
            ROOT.__dltNativeEditorReply = editorResult; ROOT.__dltNativeEditorCommand = null;
        }
    }
    if (payload.config) {
        state.config = payload.config;
        if (payload.buildTextConfig) ROOT.__dltBuildTextConfig = payload.buildTextConfig;
        ROOT.__dltSettingsBackgroundMode = state.config.settingsBackgroundMode || 'static';
        if (typeof state.config.fontSize !== 'number' || !isFinite(state.config.fontSize) || state.config.fontSize < 12 || state.config.fontSize > 24) state.config.fontSize = 17;
        syncOwnDisplay(); maintainFeed();
        if (current) state.configStamp = stamp;
    }
    draftHintsSupported = Array.isArray(payload.capabilities) && payload.capabilities.indexOf('live-term-hints') >= 0;
    if (editorServerChanged) resetDraftHints();
    else {
        updateDraftHints(inputOpen(), Date.now());
        if (sentHint && payload.session === state.session) acceptDraftHints(sentHint, payload.seq, correctionAge, payload.draftHints);
    }
    if (!LITE) {
    if (payload.displayPreview) acceptDisplayPreview(payload.displayPreview);
    var voice = payload.voice;
    if (state.voiceEnabled !== !!(voice && voice.enabled)) {
        state.voiceEnabled = !!(voice && voice.enabled);
        if (state.voiceEnabled) state.nextHeartbeat = 0;
    }
    state.voiceBusyUntil = state.voiceEnabled && voice.active ? Date.now() + 1500 : 0;
    state.measureVoiceHud = !!(voice && voice.measureHud);
    if (!state.measureVoiceHud) state.voiceShown = [];
    if (state.voiceEnabled && voice.captionsAvailable !== false) updateVoiceCaption(voice.caption, voice.previous, voice.retract, voice.retractPrevious);
    else clearVoiceCaptions();
    updateVoiceDebug(voice && voice.debug);
    showDictation(payload.dictation, payload.outgoing);
    }
    if (!state.config.incomingScope) state.config.incomingScope = 'all_players';
    if (!state.config.incomingTargetLanguage) state.config.incomingTargetLanguage = 'zh-Hans';
    if (!state.config.outgoingTargetLanguage) state.config.outgoingTargetLanguage = 'en';
    var capabilities = payload.capabilities;
    state.partyAvailable = !!capabilities && capabilities.indexOf('outgoing-party-channel') >= 0;
    state.multiLanguageAvailable = !!capabilities && capabilities.indexOf('multilingual-targets') >= 0;
    state.statusSupported = !!capabilities && capabilities.indexOf('outgoing-status-v1') >= 0;
    state.diagSupported = !!capabilities && capabilities.indexOf('diagnostic-logs') >= 0;
    if (typeof payload.logAck === 'number') state.logs = state.logs.filter(function (event) { return event.seq > payload.logAck; });
    else if (state.serverId && !state.diagSupported) state.logs = [];
    state.backendDisplayMode = typeof state.config.outgoingDisplayMode === 'string' &&
        (!capabilities || capabilities.indexOf('outgoing-display-mode') >= 0);
    if (!state.config.outgoingDisplayMode) state.config.outgoingDisplayMode = 'translation';
    showExpense(payload.deepSeekNotice);
    maintainLocalToast();
    if (payload.sendLanguage) {
        var revision = payload.sendLanguage.revision;
        if (state.sendLanguageRevision !== null && state.sendLanguageRevision !== revision)
            showLocalToast('发送语言已切换为 '+payload.sendLanguage.label, false);
        state.sendLanguageRevision = revision;
    }
    if (state.config.outgoingHotkey === 'Enter' && payload.localChatRevision !== 1) {
        if (!state.p0Mismatch) showLocalToast('同频后台版本不匹配，已暂停翻译发送', false);
        state.p0Mismatch = true; state.pendingHotkey = null;
        state.hotkeySeen = Math.max(state.hotkeySeen, payload.hotkey || 0);
    }
    else if (Array.isArray(payload.sendHotkeys)) captureVersionedHotkeys(payload.sendHotkeys);
    else if (payload.hotkey && payload.hotkey > state.hotkeySeen) {
        // Do not mark the chord as seen yet: captureOutgoing retries while the sendable
        // outcome is still unknown, and only then advances hotkeySeen.
        if (!state.pendingHotkey || state.pendingHotkey.seq !== payload.hotkey)
            state.pendingHotkey = { seq: payload.hotkey, at: Date.now() };
        captureOutgoing();
    }
    // Cache bridge results only. Native close/focus changes must settle in
    // scheduled game callbacks before any text is handed to the controller.
    cacheOutgoing(payload.outgoing || []);
    var results = payload.results || [];
    for (var i = 0; i < results.length; i++) {
        var result = results[i];
        var record = state.recordsById[result.id];
        if (!record) continue;
        if (!record.done && result.done) audit(result.text || record.translation ? 'receive-result' : 'receive-empty',
            record.id, record.channel || 'unknown', null, null, null, null, Math.max(0, Date.now() - record.created));
        record.done = record.done || result.done;
        if (result.revision > record.revision && result.text) {
            record.revision = result.revision; record.translation = result.text; record.stage = result.stage; queueRender(record);
        }
    }
    var progress = payload.translationProgress || {}, working = '';
    ROOT.__dltTranslationProgress = progress;
    if (progress.thinking) working += ' · 思考 ' + progress.thinking;
    if (progress.generating) working += ' · 生成 ' + progress.generating;
    if (progress.waiting) working += ' · 等待 ' + progress.waiting;
    status(state.config.enabled ? (payload.configuredLlm ? '翻译已连接' + working : '免费翻译已连接 · 大模型翻译未配置') : '翻译已暂停');
    return true;
}
