// SPDX-License-Identifier: GPL-3.0-only
// Panorama integration references BabelTower; see NOTICE and THIRD-PARTY-NOTICES.md.
// Separately maintained DeadlockTranslate implementation.
// Independent Panorama adapter. No OCR, process memory access or console-based chat sending.
// Pairing value is generated locally by the build; it is not a provider API key.
var BUILD_ID = '__BUILD_ID__';
var LITE = false;
var CLIENT_VERSION = BUILD_ID.split('-')[0];
var DLTOpenSettings = function () {};
var DLTChatInputFocused = function () {};
var DLTChatInputChanged = function () {};
(function initialize(restartReason) {
    'use strict';
    var context = $.GetContextPanel();
    if (!valid(context)) return;
    var ROOT = rootOf(context); if (!valid(ROOT)) return;
    if (ROOT.__dltOwner && valid(ROOT.__dltOwner)) {
        // Some scene switches create the replacement chat before deleting the old one.
        // A standby instance has no global handlers, browser navigation or chat scanning.
        if (ROOT.__dltOwner !== context) $.Schedule(0.5, function () { if (valid(context) && valid(ROOT)) initialize(restartReason); });
        return;
    }
    ROOT.__dltOwner = context;
    try { $.Msg('[DLT] chat adapter ' + CLIENT_VERSION + ' HTTPS initializing'); } catch (_) {}
    var stopped = false, scheduled = null, closeGuard = null, globalHandlers = [], boundBridge = null, loopGeneration = 0, lastTickAt = Date.now(), lastResumeAt = 0;
    var base = 'https://localhost:17866/bridge/__PAIRING__';
    var loopbackHost = 'localhost', initialLoads = 0;
    var heroLabels = {}; // __DLT_HERO_LABELS__
    var draftIcons = {}; // __DLT_DRAFT_ICONS__
    var draftHint = null, draftHost = null, draftSlots = [], draftRows = [], nextHintAt = 0, draftHintsSupported = false, draftHintsVisible = false;
    var state = { session: String(Date.now()) + '-' + String(Math.random()).slice(2), seq: 0, serial: 0,
        chat: null, chats: [], lobby: null, bridge: null, pending: null, records: [], recordsById: Object.create(null), outbox: [], render: [], hud: [],
        online: false, initialized: false, openSettings: false, nextConnect: 0, nextDiscovery: 0, nextMenuProbe: 0, menuProbeMisses: 0, discoveryWalk: null, discoveryIndex: {}, performanceBuckets: [], nextSceneCheck: 0, resumeAt: 0, nextBridgeCreate: 0, titleSamples: [], lastReplyAt: 0,
        configStamp: 0, nextHeartbeat: 0, preview: null, previewRoot: null, nextPoll: 0, nextNavigation: 0, nextMetrics: 0, nextScan: 0, hotkeySeen: 0, outgoingQueue: [], outgoingSent: [], outgoingPartAcks: [], nextSendAt: 0, outgoingKnown: {},
        outgoingRefused: [], recentOwn: [], feed: null, feedSlots: [], feedChecks: [], feedMode: 'native', showOwnDisplay: true, nextFeedCreate: 0, hudRetries: [], nativeChecks: [], nativeLocalSerial: 0, extraHudRoots: [], hudSearch: null, pollCursor: 0, hudPollCursor: 0,
        config: { enabled: true, translateOwn: false, fontSize: 17, scanIntervalMs: 200, transport: 'fragment',
            incomingDisplayMode: 'native', incomingShowOwnTranslations: true, incomingFeedSeconds: 8, incomingFeedLines: 3, incomingShowHeroName: true, incomingShowAccountName: true, incomingHeroNamePosition: 'before', incomingOpacity: 90, incomingFeedWidth: 340, incomingFeedPosition: 'center-left', incomingFeedOffsetX: 28, incomingFeedOffsetY: 0,
            outgoingEnabled: true, outgoingTimeoutSeconds: 30, incomingScope: 'all_players', outgoingDisplayMode: 'translation', incomingTargetLanguage: 'zh-Hans', outgoingTargetLanguage: 'en' },
        chatTarget: { readable: false, panel: null, source: '', evidencePanel: null, conflict: false, epoch: 0, lastNative: '', lastLabel: '', changes: 0 },
        channelLog: [], echoes: [], outgoingStatus: [], statusSerial: 0, statusSupported: false, turn: 0, channelFault: '', backendDisplayMode: true, partyAvailable: false, multiLanguageAvailable: false,
        pendingHotkey: null, drafts: [], liveDraft: null, sendLanguageRevision: null, closeWatch: null, nativeSettleUntil: 0, nativeClosedAt: 0, outgoingOrdinal: 0, forcePoll: false, logs: [], logSeq: 0, diagSupported: false,
        heroRoster: [], heroRosterSupported: false, heroCorrection: null,
        heroTeams: [], nextHeroRoster: 0, heroRosterCount: -1, voiceCards: [],
        metrics: { scans: 0, rows: 0, submitted: 0, rendered: 0, bridges: 0, errors: 0, maxScanMs: 0,
            regularRows: 0, hudRows: 0, hudContainers: 0, hudRebinds: 0, hudRendered: 0, hudRecovered: 0, hudHostRepairs: 0, hudHiddenRepairs: 0, hudBindings: 0, hudExpiredResults: 0, hudDeferredScans: 0, hudWaits: 0, hudRetryRecovered: 0, hudNativeExpired: 0, hudPanelGone: 0, hudRetryDropped: 0, feedRendered: 0, feedExpired: 0, feedDropped: 0, gameLogDrops: 0, lobbyRows: 0, skippedSelf: 0, skippedUnknown: 0, sendAttempts: 0, sendErrors: 0,
            channelWaits: 0, channelRetargets: 0, channelFaults: 0, hotkeyDrops: 0, classChannelReads: 0, localEchoReused: 0 } };
    // Bounded, typed event metadata only. Never put text, sender names, URLs or exception strings here.
    function audit(code, job, channel, reason, countValue, layout, ancestry, elapsedMs, feed) {
        if (state.logs.length >= 64) { state.logs.shift(); state.metrics.gameLogDrops++; }
        var event = { seq: ++state.logSeq, code: code };
        if (job) event.job = job;
        if (channel === 'team' || channel === 'all' || channel === 'party' || channel === 'hud' || channel === 'lobby' || channel === 'unknown') event.channel = channel;
        if (reason) event.reason = reason;
        if (typeof countValue === 'number') event.count = countValue;
        if (layout) event.layout = layout;
        if (ancestry) event.ancestry = ancestry;
        if (feed) event.feed = feed;
        if (typeof elapsedMs === 'number' && isFinite(elapsedMs) && elapsedMs >= 0) event.elapsedMs = elapsedMs;
        state.logs.push(event);
    }
    audit('adapter-start');
    if (restartReason === 'root-moved') audit('adapter-root-moved');
    var control = { owner: context, afterSettingsClose: function () {
        if (stopped || !valid(context)) return;
        if (closeGuard !== null && $.CancelScheduled) { try { $.CancelScheduled(closeGuard); } catch (_) {} }
        closeGuard = $.Schedule(3.5, function () { closeGuard = null; if (!stopped) control.resume(false); });
    }, resume: function (force) {
        if (stopped || !valid(context) || !valid(ROOT) || ROOT.__dltOwner !== context) return false;
        if (rootOf(context) !== ROOT) { dispose(); initialize('root-moved'); return true; }
        var now = Date.now(), stalled = now - lastTickAt > 3000;
        var transportStale = !valid(state.bridge) || !inside(state.bridge, context) || !state.online || now - state.lastReplyAt > 15000;
        if (!stalled && (!force || !transportStale)) return true;
        if (!stalled && now - lastResumeAt < 5000) return true;
        lastResumeAt = now;
        resetTransport(); state.forcePoll = true; state.nextMetrics = 0;
        audit(stalled ? 'adapter-loop-resumed' : 'bridge-reconnect');
        if (stalled) {
            loopGeneration++;
            if (scheduled !== null && $.CancelScheduled) { try { $.CancelScheduled(scheduled); } catch (_) {} }
            scheduled = null; lastTickAt = now; armTick(0.1);
        }
        return true;
    } };
    ROOT.__dltAdapterControl = control;
    // @chat panels.js
    // @chat lifecycle.js
    // @chat native-channel.js
    // @chat draft-input.js
    // @chat term-hints.js
    // @chat channel-restore.js
    // @chat toasts.js
    // @chat outgoing-capture.js
    // @chat outgoing-send.js
    // @chat chat-observer.js
    // @chat chat-discovery.js
    // @chat render-queue.js
    // @chat hero-roster.js
    // @chat hero-correction.js
    // @chat voice-captions.js
    // @chat voice-input.js
    // @chat sender-identity.js
    // @chat feed.js
    // @chat display-preview.js
    // @chat native-labels.js
    // @chat history.js
    // @chat bridge-receive.js
    // @chat bridge-send.js
    // @chat performance.js
    // @chat scheduler.js
    armTick(0.3);
}());
