DLTOpenSettings = function () { state.openSettings = true; state.nextConnect = 0; if (!state.initialized) status('正在连接后台 · 未启动时请运行 Settings.cmd'); };
function checkSession() {
    var currentRoot = rootOf(context);
    if (valid(currentRoot) && currentRoot !== ROOT) { dispose(); initialize('root-moved'); return false; }
    var identity = '', identityKnown = false;
    try { if (typeof Game !== 'undefined' && Game.GetMatchID) { var match = String(Game.GetMatchID()); if (/^(0|[1-9][0-9]*)$/.test(match)) { identity = match; identityKnown = true; } } } catch (_) {}
    var newChat = find(context, 'ChatMessages');
    var changed = state.chat && valid(newChat) && newChat !== state.chat;
    // Empty chat history is not a new match; native UI may expire or clear its rows.
    if (identityKnown && state.matchIdentity !== undefined && identity !== state.matchIdentity) changed = true;
    if (changed) {
        // Old HUDs may stay attached across a match change. Do not replay their
        // unchanged rows as new independent notifications in the new session.
        for (var old = 0; old < state.records.length; old++) for (var v = 0; v < state.records[old].views.length; v++) {
            var retired = state.records[old].views[v];
            if (retired.kind === 'hud' && valid(retired.row)) retired.row.__dltRetiredFeedFingerprint = retired.fingerprint;
        }
        state.session = String(Date.now()) + '-' + String(Math.random()).slice(2);
        state.configStamp = 0;
        state.logs = []; state.logSeq = 0; audit('session-reset');
        state.voiceShown = []; clearVoiceCaptions(); closeDisplayPreview(); clearFeed(false); clearNativeHudBindings(); state.hudRetries = []; state.records = []; state.recordsById = Object.create(null); state.outbox = []; state.render = []; state.pending = null; state.pagePoll = null; state.recentOwn = [];
        updateVoiceDebug(null);
        showDictation(null); state.nextHeartbeat = 0;
        state.outgoingQueue = []; state.outgoingSent = []; state.outgoingPartAcks = []; state.outgoingKnown = {}; state.nextSendAt = 0;
        state.hotkeySeen = Math.max(state.hotkeySeen, state.pendingHotkey ? state.pendingHotkey.seq : 0);
        state.echoes = []; state.outgoingStatus = []; state.channelFault = ''; state.outgoingRefused = [];
        state.pendingHotkey = null; state.drafts = []; state.liveDraft = null; state.closeWatch = null; state.nativeClosedAt = 0; state.forcePoll = true;
        state.chat = newChat; state.chats = []; state.hud = []; state.hudRoots = []; state.extraHudRoots = []; state.hudSearch = null; state.pollCursor = state.hudPollCursor = 0;
        state.rootChat = state.rootMessages = state.lobby = state.input = state.targetLabel = null;
        state.chatTarget.panel = null; state.chatTarget.readable = false;
        resetDraftHints();
        state.heroRoster = []; state.heroTeams = []; state.nextHeroRoster = 0; state.heroRosterCount = -1;
        clearCorrectionProof();
        state.nextDiscovery = 0; state.nextMenuProbe = 0; state.menuProbeMisses = 0; state.discoveryWalk = null; state.discoveryIndex = {}; state.nextScan = 0; state.nextPoll = 0; state.resumeAt = Date.now() + 500;
        // Keep an already working HTML document; a scene transition is not a browser reload.
    }
    if (identityKnown) state.matchIdentity = identity;
}
function tick() {
    scheduled = null;
    if (stopped) return;
    if (!valid(context)) { dispose(); return; }
    if (!valid(ROOT)) { dispose(); initialize('root-moved'); return; }
    if (ROOT.__dltOwner !== context) { dispose(); return; }
    var started = Date.now(); lastTickAt = started;
    try {
        var checkScene = started >= state.nextSceneCheck;
        if (checkScene) {
            if (checkSession() === false) return;
            state.nextSceneCheck = started + 200;
            updateCorrectionHud(false);
        }
        if (started < state.resumeAt) { armTick(0.1); return; }
        if (started >= state.nextDiscovery || !inside(state.menuMount, ROOT) && started >= state.nextMenuProbe) measureStage('discoveryMaxMs', discover);
        if (started >= state.nextScan) {
            measureStage('readMaxMs', function () {
                try {
                    state.readBudget = { left: 24, until: Date.now()+2 }; scanBubbles();
                    state.readBudget = { left: 24, until: Date.now()+2 }; scanChat();
                } finally { state.readBudget = null; }
            }); state.nextScan = started + state.config.scanIntervalMs;
        }
        // A chord whose chat box was not open yet is retried here until its window expires.
        expireVoiceCards(started);
        maintainLocalToast();
        if (state.voiceDebugDeadline && started > state.voiceDebugDeadline) updateVoiceDebug(null);
        if (valid(state.dictationLabel) && started - state.dictationReplyAt > 1000) state.dictationLabel.visible = false;
        sampleDraft(inputOpen(), started);
        if (state.pendingHotkey) captureOutgoing();
        state.turn++; watchClose();
        expireEchoes(); processOutgoing();
        var open = inputOpen();
        updateDraftHints(open, started);
        if (open !== state.lastOpenReported) { state.lastOpenReported = open; state.forcePoll = true; audit(open ? 'chat-open' : 'chat-closed'); }
        // At most two records update in one scheduled callback. No streaming or animations.
        measureStage('renderMaxMs', function () {
            for (var r = 0; r < 2 && state.render.length; r++) {
                if (r > 0 && Date.now() - started >= 4) { performanceBucket().deferredWork++; break; }
                renderOne(nextRender(r === 0));
            }
            checkNativeHudTemplates();
        });
        measureStage('bridgeMaxMs', bridgeTick);
        while (state.records.length > 300) { var expiredRecord = state.records.shift(); delete state.recordsById[expiredRecord.id]; }
    } catch (error) { state.metrics.errors++; if (!state.lastErrorAt || started - state.lastErrorAt > 10000) { state.lastErrorAt = started; try { $.Msg('[DLT] adapter callback failed; see diagnostic counters'); } catch (_) {} } }
    finishPerformance(Date.now() - started);
    state.metrics.scans++; state.metrics.maxScanMs = Math.max(state.metrics.maxScanMs, Date.now() - started);
    if (!stopped) armTick(inputOpen() ? 0.05 : state.dictationEnabled || state.voiceEnabled || state.closeWatch || hasPendingOutgoing() ? 0.1 : Math.max(0.1, Math.min(1, state.config.scanIntervalMs / 1000)));
}
function armTick(delay) {
    var generation = loopGeneration;
    scheduled = $.Schedule(delay, function () { if (!stopped && generation === loopGeneration) tick(); });
}
