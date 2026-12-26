function resetTransport() {
    state.pagePoll = null; state.pending = null; state.initialized = false; state.online = false; state.configStamp = 0;
    clearCorrectionProof(); resetDraftHints();
    state.eventTitle = ''; state.lastTitle = ''; state.titleSamples = []; state.nextConnect = 0; state.nextNavigation = 0;
    // Outbox, message IDs, results and native-send acknowledgements are retained.
}
function ensureBridge() {
    if (!valid(state.bridge) || !inside(state.bridge, context)) {
        unbindBridge(); state.bridge = find(context, 'DltBridge');
        if (!valid(state.bridge) && Date.now() >= state.nextBridgeCreate) {
            state.nextBridgeCreate = Date.now() + 5000;
            try {
                state.bridge = $.CreatePanel('HTML', context, 'DltBridge');
                state.bridge.AddClass('DltBridge'); state.bridge.hittest = false;
                state.bridge.style.width = '1px'; state.bridge.style.height = '1px'; state.bridge.style.opacity = '0'; state.bridge.style.position = '-10px -10px 0px';
                audit('bridge-rebuilt');
            } catch (_) { state.bridge = null; state.metrics.errors++; }
        }
    }
    if (valid(state.bridge) && boundBridge !== state.bridge) {
        unbindBridge(); boundBridge = state.bridge; resetTransport(); initialLoads = 0;
        // This browser only transports data; it must never own keyboard input
        // while the separate settings HTML surface is being edited.
        try { if (state.bridge.SetAcceptsInput) state.bridge.SetAcceptsInput(false); } catch (_) {}
        try { if (state.bridge.SetAcceptsFocus) state.bridge.SetAcceptsFocus(false); } catch (_) {}
        for (var e = 0; e < titleEvents.length; e++) { try { $.RegisterEventHandler(titleEvents[e], state.bridge, titleEvent); } catch (_) {} }
        audit('bridge-bound');
    }
    return valid(state.bridge);
}
// Only a matching reply can start local polling. A new command, scene or
// failed lease drops the old sequence before any more replies are accepted.
function acceptBridgeReply(reply, now) {
    var poll = state.pagePoll, pending = state.pending;
    if (!pending) {
        if (!poll || reply.seq !== poll.seq || reply.session !== state.session ||
            !(reply.pageStep > poll.step) || !Number.isInteger(reply.pageStep)) return false;
        pending = state.pending = { seq: poll.seq, at: poll.at, configStamp: poll.stamp, serverId: poll.server };
    }
    if (!receive(reply)) return false;
    if (pending.pollKey && reply.pageStep === 0 && reply.session === state.session && reply.serverId === pending.serverId) {
        state.pagePoll = { key: pending.pollKey, seq: pending.seq, server: pending.serverId,
            stamp: pending.configStamp, step: 0, at: now, expires: now + 120000 };
    } else if (poll) {
        poll.at = now; poll.step = reply.pageStep;
    }
    return true;
}
function bridgeTick() {
    var now = Date.now();
    if (!ensureBridge()) return;
    var event = state.eventTitle || ''; state.eventTitle = '';
    // A live page supplies fresh titles even without a new navigation.
    if (state.pagePoll && (now - state.pagePoll.at > 5000 || now >= state.pagePoll.expires)) {
        state.pagePoll = null; state.forcePoll = true;
    }
    for (var t = 0; t < 4 && (event || !state.initialized || state.pending || state.pagePoll); t++) {
        // Consult fallbacks only while a handshake/reply is actually outstanding.
        if (t >= 2 && state.initialized && !state.pending && !state.pagePoll) break;
        var title = '';
        try {
            if (t === 0) title = event;
            else if (t === 1) title = String(state.bridge.title || '');
            else if (t === 2 && state.bridge.GetTitle) title = String(state.bridge.GetTitle() || '');
            else if (t === 3 && state.bridge.GetAttributeString) title = String(state.bridge.GetAttributeString('title', '') || '');
        } catch (_) {}
        if (state.titleSamples[t] === title) continue; state.titleSamples[t] = title;
        if (title.indexOf('DLT:') !== 0 || title === state.lastTitle) continue;
        if (title === 'DLT:probe') {
            if (!state.initialized && !state.probing) {
                state.probing = true;
                state.bridge.SetURL(base + '#dlt-check');
            }
        } else if (title === 'DLT:ready') {
            if (!state.initialized) { state.initialized = true; state.nextConnect = 0; initialLoads = 0; ROOT.__dltLoopbackHost = loopbackHost; }
        } else if (state.pending || state.pagePoll) {
            try { if (acceptBridgeReply(JSON.parse(title.slice(4)), now)) { state.lastTitle = title; state.initialized = true; } } catch (_) { state.metrics.errors++; }
        }
    }
    if (state.pending && now - state.pending.at > 4500) {
        audit('bridge-timeout'); state.metrics.errors++; state.pagePoll = null; state.pending = null; state.initialized = false; state.online = false; state.configStamp = 0; clearCorrectionProof(); resetDraftHints();
        state.nextConnect = now + 5000; status('后台未连接 · 请运行启动器');
    }
    if (state.pending || now < state.nextConnect) return;
    if (!state.initialized) {
        // Retry only the two SAN-covered loopback names; keep HTTPS and pairing intact.
        if (initialLoads > 0) {
            loopbackHost = loopbackHost === 'localhost' ? '127.0.0.1' : 'localhost';
            base = 'https://' + loopbackHost + ':17866/bridge/__PAIRING__';
            audit('transport-fallback');
        }
        initialLoads++;
        state.lastTitle = ''; state.titleSamples = [];
        state.eventTitle = '';
        if (!state.loggedBridge) { state.loggedBridge = true; try { $.Msg('[DLT] loading localhost bridge; GetTitle=' + String(typeof state.bridge.GetTitle)); } catch (_) {} }
        state.probing = false; state.bridge.SetURL(base); state.metrics.bridges++; state.nextConnect = now + 5000;
        // initial load has a timeout as well; do not busy-loop when localhost is offline
        return;
    }
    // Older profiles use "navigation" to request the lower polling rate only.
    // This cap also applies to queued diagnostics and outgoing bursts.
    if (state.config.transport === 'navigation' && now < state.nextNavigation) return;
    var speaking = state.voiceEnabled ? teammateSpeaking() : undefined;
    var voiceChanged = speaking !== state.lastReportedSpeaking;
    var wantMetrics = !state.pagePoll && now >= state.nextMetrics, wantHeartbeat = now >= state.nextHeartbeat || voiceChanged;
    var chatOpen = inputOpen();
    var pendingLogs = state.diagSupported && state.logs.length > 0;
    var settingsWindow = ROOT.__dltActiveSettingsWindow;
    var settingsOpen = valid(settingsWindow) && !settingsWindow.__dltClosing;
    var editorSource = ROOT.__dltNativeEditorCommand, editorCommand = null;
    if (!settingsOpen) { ROOT.__dltNativeEditorCommand = null; ROOT.__dltNativeEditorReply = null; editorSource = null; }
    if (settingsOpen && editorSource && /^[a-f0-9]{48}$/.test(String(editorSource.id || '')) && typeof editorSource.request === 'number' && editorSource.request >= 1 && editorSource.request <= 1000000000 && ['claim', 'apply', 'cancel'].indexOf(editorSource.action) >= 0) {
        editorCommand = { id: editorSource.id, action: editorSource.action, request: editorSource.request };
        if (editorSource.action === 'apply') {
            if (typeof editorSource.value === 'string' && editorSource.value.length <= 4096) editorCommand.value = editorSource.value;
            else { ROOT.__dltNativeEditorReply = { id: editorSource.id, request: editorSource.request, state: 'error', message: '编辑内容过长或无效，请缩短后重试。' }; ROOT.__dltNativeEditorCommand = null; editorCommand = null; }
        }
    }
    var inputEvidence = ROOT.__dltSettingsInputEvidence;
    if (settingsOpen && inputEvidence && state.settingsInputRevision !== inputEvidence.revision) {
        state.settingsInputRevision = inputEvidence.revision;
        audit('settings-input', null, null, null, inputEvidence.flags);
    }
    var backgroundEvidence = ROOT.__dltSettingsBackgroundEvidence;
    if (settingsOpen && backgroundEvidence && state.settingsBackgroundRevision !== backgroundEvidence.revision) {
        state.settingsBackgroundRevision = backgroundEvidence.revision;
        audit('settings-background', null, null, null, backgroundEvidence.flags);
    }
    var hintDue = draftHint && !draftHint.items && now >= draftHint.due && now >= nextHintAt &&
        chatOpen && !editorCommand && !settingsOpen && !state.outgoingQueue.length && draftHintsEnabled();
    if (state.settingsWasOpen !== settingsOpen) { state.settingsWasOpen = settingsOpen; state.forcePoll = true; }
    // Do not walk history, sort jobs or build a poll payload between deadlines.
    // New messages, commands, voice edges and hint deadlines bypass the idle delay.
    var urgent = editorCommand || pendingLogs || state.outbox.length || state.outgoingQueue.length ||
        state.outgoingSent.length || state.outgoingPartAcks.length || state.statusSupported && state.outgoingStatus.length ||
        state.outgoingRefused.length || state.openSettings || wantMetrics || wantHeartbeat || state.forcePoll || hintDue;
    if (!urgent && now < state.nextPoll) return;
    var outgoingPending = false, waiting = [];
    for (var k in state.outgoingKnown) if (!state.outgoingKnown[k].done) {
        outgoingPending = true;
        if (state.outgoingKnown[k].waiting) waiting.push(k);
    }
    var ids = [], pendingRecords = [], liveBubbles = [];
    for (var i = 0; i < state.records.length; i++) if (!state.records[i].done) {
        if (now - state.records[i].created > 90000) state.records[i].done = true;
        else { pendingRecords.push(state.records[i]); if (hasLiveBubble(state.records[i])) liveBubbles.push(state.records[i]); }
    }
    // Reserve half the response budget for live bubbles. Rotate both groups so a
    // slow first batch can never starve newer messages or the remaining history.
    for (var b = 0; b < Math.min(24, liveBubbles.length); b++) ids.push(liveBubbles[(state.hudPollCursor + b) % liveBubbles.length].id);
    for (var p = 0; p < pendingRecords.length && ids.length < 48; p++) {
        var id = pendingRecords[(state.pollCursor + p) % pendingRecords.length].id;
        if (ids.indexOf(id) < 0) ids.push(id);
    }
    var busy = ids.length || outgoingPending || settingsOpen || state.pendingHotkey || state.closeWatch;
    if (!urgent && !busy && !chatOpen) {
        // No work left. New work is queued explicitly and bypasses nextPoll.
        state.nextPoll = state.nextHeartbeat;
        return;
    }
    var forceUpdate = state.forcePoll;
    state.forcePoll = false;
    var messages = state.outbox.slice(0, 8);
    var payload = { localChatRevision: 1, clientVersion: CLIENT_VERSION, clientBuildId: BUILD_ID, multipartSupported: true, displayPreviewSupported: true, settingsBackgroundSupported: true, session: state.session, seq: ++state.seq, messages: messages, poll: ids,
        openSettings: state.openSettings, metrics: wantMetrics ? state.metrics : null,
        chatOpen: chatOpen, chatChannel: nativeChannel(), settingsOpen: settingsOpen, hotkeySeen: state.hotkeySeen, deepSeekNoticeSeen: state.deepSeekSeen || 0, outgoing: state.outgoingQueue.slice(0, 3),
        outgoingSent: state.outgoingSent.slice(0, 12), outgoingPartAcks: state.outgoingPartAcks.slice(0, 12), outgoingWaiting: waiting.slice(0, 12),
        outgoingStatus: state.statusSupported ? state.outgoingStatus.slice(0, 24) : undefined, outgoingRefused: state.outgoingRefused.slice(0, 12), serverId: state.serverId || '', logs: state.diagSupported || !state.serverId ? state.logs.slice(0, 8) : [] };
    if (chatOpen && draftHintsVisible && state.liveDraft && !settingsOpen && draftHintsEnabled()) {
        var views = state.liveDraft.choices.views, view = views[views.length - 1];
        if (view) { payload.hintTicket = view.seq; payload.hintCount = paintedHints.length; }
    }
    if (!LITE) {
    if (state.voiceEnabled) payload.teammateSpeaking = speaking;
    if (state.measureVoiceHud && state.voiceShown && state.voiceShown.length) payload.voiceShown = state.voiceShown;
    payload.voiceInputMatch = !!state.matchIdentity && state.matchIdentity !== '0';
    var buildText = ROOT.__dltBuildText;
    if (buildText && Array.isArray(buildText.controls) && Array.isArray(buildText.readers)) payload.buildText = {
        controls: buildText.controls.length, readers: buildText.readers.length,
        clicks: buildText.clicks || 0, enabled: buildText.enabled, error: !!buildText.error,
        total: buildText.job ? buildText.job.total : 0, done: buildText.job ? buildText.job.done : 0,
        failed: buildText.job ? buildText.job.failed : 0, pending: !!(buildText.job && buildText.job.pending),
        cacheHits: buildText.job ? buildText.job.cacheHits : 0, translated: buildText.job ? buildText.job.translated : 0,
        collectionMs: buildText.collectionMs || 0, collections: buildText.collections || 0,
        sentParts: buildText.sentParts || 0, receivedParts: buildText.receivedParts || 0,
        maxReplyChars: buildText.maxReplyChars || 0, decodeErrors: buildText.decodeErrors || 0, timeouts: buildText.timeouts || 0,
        clickToCollectMs: buildText.collectDelayMs, clickToDispatchMs: buildText.dispatchDelayMs
    };
    }
    if (editorCommand) {
        // Reuse the already initialised browser/HTTPS channel. Editor text is
        // isolated from incoming/outgoing chat and is never a translation job.
        payload.nativeEditor = editorCommand; payload.messages = []; payload.poll = []; payload.outgoing = []; payload.logs = []; payload.metrics = null;
    }
    // Only acknowledge an installed snapshot. Keep the extra field out of
    // draft/roster packets so no message or hint loses its packet budget.
    if (state.configStamp && !hintDue && !editorCommand && !wantMetrics && !payload.messages.length && !payload.outgoing.length)
        payload.configStamp = state.configStamp;
    var encoded = encodeURIComponent(JSON.stringify(payload));
    if (encoded.length > 6000 && payload.configStamp) {
        delete payload.configStamp;
        encoded = encodeURIComponent(JSON.stringify(payload));
    }
    while (encoded.length > 6000 && payload.logs.length) { payload.logs.pop(); encoded = encodeURIComponent(JSON.stringify(payload)); }
    while (encoded.length > 6000 && payload.messages.length > 1) { payload.messages.pop(); encoded = encodeURIComponent(JSON.stringify(payload)); }
    while (encoded.length > 6000 && payload.outgoing.length > 1) { payload.outgoing.pop(); encoded = encodeURIComponent(JSON.stringify(payload)); }
    if (encoded.length > 6000 && payload.outgoing.length && payload.messages.length) { payload.messages = []; encoded = encodeURIComponent(JSON.stringify(payload)); }
    if (payload.outgoingStatus && payload.outgoingStatus.length) {
        // Never acknowledge a release whose registration was removed by packet
        // budgeting or a settings-editor command. Keep it queued for the retry.
        payload.outgoingStatus = payload.outgoingStatus.filter(function (item) {
            var job = state.outgoingKnown[item.id];
            return job && job.registrationAcked || payload.outgoing.some(function (input) { return input.id === item.id; });
        });
        encoded = encodeURIComponent(JSON.stringify(payload));
        while (encoded.length > 6000 && payload.outgoingStatus.length > 1) { payload.outgoingStatus.pop(); encoded = encodeURIComponent(JSON.stringify(payload)); }
    }
    if (!editorCommand && encoded.length < 6000 && state.heroRosterSupported && state.config.heroNameCorrectionEnabled === true &&
        (payload.messages.some(function (message) { return !message.contextOnly; }) || payload.outgoing.length)) {
        var roster = correctionPacketRoster(payload);
        if (roster) {
            payload.heroCorrectionRoster = roster;
            var withRoster = encodeURIComponent(JSON.stringify(payload));
            if (withRoster.length <= 6000) encoded = withRoster;
            else delete payload.heroCorrectionRoster;
        }
    }
    // Keep optional drafts within the same bounded message as the sequence.
    var sentHint = null;
    if (hintDue) {
        nextHintAt = now + 120;
        // A missing/invalid reply or an oversized packet must not cause a
        // permanent retry loop at typing speed. A new draft gets a fresh ticket.
        draftHint.retry = Math.min(2000, (draftHint.retry || 125) * 2);
        draftHint.due = now + draftHint.retry;
        try {
            payload.draftSeq = payload.seq;
            payload.draftText = draftHint.draft.value;
            var expanded = encodeURIComponent(JSON.stringify(payload));
            if (expanded.length <= 6000) {
                encoded = expanded;
                sentHint = draftHint;
            }
        } catch (_) {}
        delete payload.draftSeq;
        delete payload.draftText;
    }
    if (editorCommand && encoded.length > 24000) {
        ROOT.__dltNativeEditorReply = { id: editorCommand.id, request: editorCommand.request, state: 'error', message: '文本超出当前游戏通信长度，请缩短内容或在浏览器设置中编辑。' };
        ROOT.__dltNativeEditorCommand = null; return;
    }
    if (liveBubbles.length) state.hudPollCursor = (state.hudPollCursor + 24) % liveBubbles.length;
    if (pendingRecords.length) state.pollCursor = (state.pollCursor + 24) % pendingRecords.length;
    var pollDelay = chatOpen ? 80 : state.config.transport === 'navigation' ? 800 : 250;
    if (chatOpen && !busy && !messages.length && !payload.outgoing.length) {
        var idleMs = now - lastEditAt;
        if (!draftFocused) pollDelay = 1000;
        else if (idleMs >= 750) {
            // Keep the shortcut path responsive whenever a send could be requested.
            var canSend = state.config.outgoingEnabled !== false && state.hotkeyAvailable !== false;
            pollDelay = idleMs >= 2500 && (!canSend || !(state.liveDraft && state.liveDraft.value)) ? 750 : 200;
        }
    }
    state.nextPoll = now + pollDelay;
    var resting = !chatOpen && !busy && !messages.length && !payload.outgoing.length && now - lastEditAt >= 10000;
    state.nextHeartbeat = now + (state.dictationEnabled ? 150 : state.voiceEnabled ? 220 :
        state.config.quickMessagesEnabled ? 500 : resting ? 3000 : 2000);
    if (wantMetrics) state.nextMetrics = now + 10000;
    // Never repeat commands or acknowledgements. Stable polling, including
    // waiting for results and voice/hotkeys, lives in the page for up to 2 min.
    var pollKey = '';
    if (payload.serverId && !sentHint && !editorCommand && !payload.metrics && !payload.openSettings &&
        !payload.messages.length && !payload.outgoing.length && !payload.outgoingSent.length &&
        !payload.outgoingPartAcks.length && !payload.outgoingRefused.length && !payload.logs.length &&
        !(payload.outgoingStatus && payload.outgoingStatus.length) && encoded.length < 5940) {
        var interval = state.nextHeartbeat - now;
        if (busy || chatOpen) interval = Math.min(interval, pollDelay);
        payload.pageInterval = state.config.transport === 'navigation' ? Math.max(800, interval) : interval;
        payload.seq = 0;
        var originalIds = payload.poll;
        payload.poll = originalIds.slice().sort();
        pollKey = JSON.stringify(payload);
        payload.poll = originalIds;
        payload.seq = state.seq;
        if (!forceUpdate && state.pagePoll && state.pagePoll.key === pollKey) {
            state.seq--;
            return;
        }
        encoded = encodeURIComponent(JSON.stringify(payload));
    }
    state.pagePoll = null;
    state.pending = { seq: payload.seq, pollKey: pollKey, configStamp: payload.configStamp, at: now, sentHint: sentHint, serverId: payload.serverId, messages: payload.messages, outgoing: payload.outgoing, outgoingSent: payload.outgoingSent, outgoingPartAcks: payload.outgoingPartAcks, outgoingStatus: payload.outgoingStatus, refused: payload.outgoingRefused, nativeEditor: editorCommand ? { id: editorCommand.id, request: editorCommand.request } : null };
    state.openSettings = false;
    state.bridge.SetURL(base + '#dlt=' + encoded);
    state.lastReportedSpeaking = speaking;
    if (state.config.transport === 'navigation') state.nextNavigation = now + 800;
    state.metrics.bridges++;
}
