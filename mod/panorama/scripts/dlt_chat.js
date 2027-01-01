// SPDX-License-Identifier: GPL-3.0-only
// Panorama integration references BabelTower; see NOTICE and THIRD-PARTY-NOTICES.md.
// Separately maintained DeadlockTranslate implementation.
// Independent Panorama adapter. No OCR, process memory access or console-based chat sending.
// Pairing value is generated locally by the build; it is not a provider API key.
var BUILD_ID = '0.1.5.1-a2622830d503';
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
    function valid(panel) { try { return !!panel && (!panel.IsValid || panel.IsValid()); } catch (_) { return false; } }
    function rootOf(panel) {
        for (var depth = 0; depth < 32 && valid(panel); depth++) {
            var parent = null; try { parent = panel.GetParent ? panel.GetParent() : null; } catch (_) { return null; }
            if (!parent) return panel; panel = parent;
        }
        return null;
    }
    function find(panel, id) { try { return valid(panel) ? panel.FindChildTraverse(id) : null; } catch (_) { return null; } }
    function classes(panel, name) { try { return panel.FindChildrenWithClassTraverse(name) || []; } catch (_) { return []; } }
    function text(panel) { try { return valid(panel) ? String(panel.text || '') : ''; } catch (_) { return ''; } }
    function count(panel) { try { return valid(panel) ? panel.GetChildCount() : 0; } catch (_) { return 0; } }
    function child(panel, i) { try { return panel.GetChild(i); } catch (_) { return null; } }
    function has(panel, name) { try { return valid(panel) && panel.BHasClass(name); } catch (_) { return false; } }
    function inside(panel, ancestor) {
        for (var depth = 0; depth < 32 && valid(panel); depth++) {
            if (panel === ancestor) return true;
            try { panel = panel.GetParent ? panel.GetParent() : null; } catch (_) { return false; }
        }
        return false;
    }
    function normalized(value) { return String(value || '').replace(/\s+/g, ' ').trim(); }
    function contentText(panel) {
        var stack = [panel], result = [], visited = 0;
        while (stack.length && visited++ < 32) {
            var item = stack.pop();
            if (!valid(item) || has(item, 'DltTranslationBox') || has(item, 'DltTranslation') || has(item, 'DltBubbleTranslation')) continue;
            var value = text(item);
            if (value) { result.push(value); continue; }
            for (var i = Math.min(count(item), 16) - 1; i >= 0; i--) stack.push(child(item, i));
        }
        return normalized(result.join(' '));
    }
    var localChannelNames = null;
    function channelOf(value) {
        value = normalized(value).toLowerCase();
        if (!value) return '';
        // The native placeholder and history prefix are localized separately.
        // Never infer a channel from a substring of another label or player name.
        if (!localChannelNames) {
            localChannelNames = {};
            if (typeof $.Localize === 'function') {
                var labels = [['#citadel_chat_allies','team'],['#citadel_chat_placeholder_team','team'],
                    ['#citadel_chat_all','all'],['#citadel_chat_placeholder','all'],['#citadel_chat_placeholder_party','party']];
                for (var i = 0; i < labels.length; i++) {
                    try {
                        var key = labels[i][0], name = normalized($.Localize(key)).toLowerCase();
                        if (!name || name.charAt(0) === '#' || name === key.slice(1)) continue;
                        var prior = localChannelNames['@' + name];
                        localChannelNames['@' + name] = prior && prior !== labels[i][1] ? 'conflict' : labels[i][1];
                    } catch (_) {}
                }
            }
        }
        var localized = localChannelNames['@' + value];
        if (localized) return localized === 'conflict' ? '' : localized;
        value = value.replace(/^(?:对|對|发给|發給|to\b)\s*/, '').replace(/\s*[:：]$/, '');
        if (/^(?:\[.*\]|【.*】|（.*）|\(.*\))$/.test(value)) value = value.slice(1,-1).trim();
        if (/^(?:party|队伍|隊伍|小队|小隊|组队|組隊|группа)$/.test(value)) return 'party';
        if (/^(?:allies|ally|team|友方|队友|隊友|友军|友軍|盟友|команда|союзник|союзникам)$/.test(value)) return 'team';
        if (/^(?:all|全部|所有人|全体|全體|всем)$/.test(value)) return 'all';
        return '';
    }
    function stockSubmit() {
        return find(context, 'ChatLinesPanel') && !find(context, 'ChatMessages') ? 'CitadelChatTextSubmitted' : 'CitadelChatInputSubmitted';
    }
    function titleEvent() {
        if (stopped) return;
        if (!valid(context) || !valid(ROOT) || ROOT.__dltOwner !== context) { dispose(); return; }
        for (var p = 0; p < arguments.length; p++) {
            var panel = arguments[p];
            if (panel && typeof panel === 'object' && typeof panel.IsValid === 'function' && panel !== state.bridge) return;
        }
        for (var i = 0; i < arguments.length; i++) {
            var candidate = arguments[i];
            if (typeof candidate === 'string' && candidate.indexOf('DLT:') === 0) { state.eventTitle = candidate; return; }
        }
    }
    var titleEvents = ['HTMLChangedTitle', 'HTMLTitle'];
    if ($.RegisterForUnhandledEvent && $.UnregisterForUnhandledEvent) for (var e = 0; e < titleEvents.length; e++) {
        try { globalHandlers.push({ name: titleEvents[e], handle: $.RegisterForUnhandledEvent(titleEvents[e], titleEvent) }); } catch (_) {}
    }
    function unbindBridge() {
        if (valid(boundBridge) && $.UnregisterEventHandler) for (var e = 0; e < titleEvents.length; e++) {
            try { $.UnregisterEventHandler(titleEvents[e], boundBridge, titleEvent); } catch (_) {}
        }
        boundBridge = null;
    }
    function dispose() {
        if (stopped) return;
        stopped = true;
        resetDraftHints();
        try { if (valid(draftHost)) draftHost.DeleteAsync(0); } catch (_) {}
        draftRows = []; draftSlots = []; draftHost = null;
        loopGeneration++;
        if (scheduled !== null && $.CancelScheduled) { try { $.CancelScheduled(scheduled); } catch (_) {} }
        if (closeGuard !== null && $.CancelScheduled) { try { $.CancelScheduled(closeGuard); } catch (_) {} }
        closeGuard = null;
        scheduled = null;
        for (var i = 0; i < globalHandlers.length; i++) { try { $.UnregisterForUnhandledEvent(globalHandlers[i].name, globalHandlers[i].handle); } catch (_) {} }
        globalHandlers = []; unbindBridge();
        try { if (valid(context) && $.UnregisterEventHandler) $.UnregisterEventHandler('PanelDeleted', context, panelDeleted); } catch (_) {}
        try { if (valid(ROOT) && ROOT.__dltOwner === context) { ROOT.__dltOwner = null; ROOT.__dltTranslationProgress = null; } } catch (_) {}
        try { if (valid(ROOT) && ROOT.__dltAdapterControl === control) ROOT.__dltAdapterControl = null; } catch (_) {}
        // The engine owns native chat/HTML destruction. Never navigate or delete it during teardown.
        if (valid(state.localToastLayer)) { state.localToastLayer.visible = false; state.localToastLayer.DeleteAsync(0); }
        if (valid(state.voiceCaptionLayer)) { state.voiceCaptionLayer.visible = false; state.voiceCaptionLayer.DeleteAsync(0); }
        if (valid(state.voiceDebugLabel)) state.voiceDebugLabel.DeleteAsync(0);
        if (valid(state.dictationLabel)) state.dictationLabel.DeleteAsync(0);
        state.localToast = state.localToastLayer = null;
        closeDisplayPreview(); clearFeed(true); clearNativeHudBindings(); state.hudRetries = []; state.records = []; state.recordsById = {}; state.render = []; state.outbox = []; state.hud = []; state.hudRoots = []; state.extraHudRoots = []; state.hudSearch = null;
        state.chats = []; state.outgoingQueue = []; state.outgoingKnown = {}; state.pending = null; state.pendingHotkey = null; state.drafts = []; state.liveDraft = null;
        state.chat = state.rootChat = state.rootMessages = state.lobby = state.input = state.targetLabel = state.bridge = state.menuMount = null;
        state.chatTarget.panel = null; state.closeWatch = null; state.echoes = []; state.outgoingStatus = []; state.recentOwn = []; state.heroRoster = []; state.heroTeams = [];
    }
    function panelDeleted(panel) { if (panel === context || !valid(context)) dispose(); }
    try { $.RegisterEventHandler('PanelDeleted', context, panelDeleted); } catch (_) {}
    function status(value) { state.lastStatus = value; }

    // ---- 发送频道：读取并恢复原生目标 --------------------------------------
    // Current CitadelChat caches the target when opened and exposes it using the native
    // chat_target CSS class group. Its submit handler uses that same cached target after
    // blur. chat_target is NOT a documented JS property. Read engine-owned classes first;
    // never write a CSS class to change the actual recipient. Symbolic property handling
    // remains a fallback only when a panel really exposes a recognised native value.
    function targetFromNative(value) {
        var raw = String(value === undefined || value === null ? '' : value).toLowerCase();
        if (raw.indexOf('gameallies') >= 0) return 'team';
        if (raw.indexOf('gameall') >= 0) return 'all';
        if (raw.indexOf('party') >= 0) return 'party';
        return '';
    }
    function targetPanels() {
        var list = [];
        if (valid(context)) list.push(context);
        if (valid(state.rootChat) && state.rootChat !== context) list.push(state.rootChat);
        return list;
    }
    function nativeChannel() {
        // Capability evidence expires with the read. Never reuse a panel cached before a
        // rebuild or turn an absent native property into a writable JS expando.
        state.chatTarget.readable = false;
        state.chatTarget.panel = null;
        state.chatTarget.source = ''; state.chatTarget.evidencePanel = null; state.chatTarget.conflict = false;
        var list = targetPanels();
        var found = '', foundPanel = null;
        for (var c = 0; c < list.length; c++) {
            var team = has(list[c], 'ChatTarget_GameAllies'), all = has(list[c], 'ChatTarget_GameAll'), party = has(list[c], 'ChatTarget_Party');
            var matches = (team ? 1 : 0) + (all ? 1 : 0) + (party ? 1 : 0);
            if (matches > 1) { state.chatTarget.conflict = true; return ''; }
            if (matches === 1) {
                var channel = team ? 'team' : all ? 'all' : 'party';
                if (found && found !== channel) { state.chatTarget.conflict = true; return ''; }
                found = channel; foundPanel = list[c];
            }
        }
        if (found) { state.metrics.classChannelReads++; state.chatTarget.source = 'classes'; state.chatTarget.evidencePanel = foundPanel; return found; }
        for (var i = 0; i < list.length; i++) {
            try {
                var raw = list[i].chat_target;
                if (raw === undefined || raw === null) continue;
                var name = targetFromNative(raw);
                if (name) { state.chatTarget.panel = list[i]; state.chatTarget.readable = true; state.chatTarget.source = 'property'; return name; }
            } catch (_) {}
        }
        return '';
    }
    function writeNativeChannel(channel) {
        // Never assign unless the property already returned a recognised value: writing to a plain
        // JS expando would read back exactly what we wrote while the game ignores it completely.
        if (!state.chatTarget.readable) return false;
        var value = channel === 'team' ? 'ChatTarget_GameAllies' : channel === 'all' ? 'ChatTarget_GameAll' : channel === 'party' ? 'ChatTarget_Party' : '';
        if (!value) return false;
        var panel = state.chatTarget.panel || context;
        try { panel.chat_target = value; state.metrics.channelRetargets++; return true; } catch (_) { return false; }
    }
    function labelChannel() { return channelOf(text(state.targetLabel)); }
    function noteChannel(kind, detail) {
        detail = detail || {};
        var entry = { at: Date.now(), kind: kind, native: detail.native || '', label: detail.label || '',
            channel: detail.channel || '', result: detail.result || '' };
        if (state.channelLog.length >= 12) state.channelLog.shift();
        state.channelLog.push(entry);
        state.lastChannel = entry;
        return entry;
    }
    function logChannel(message) {
        if (state.lastChannelLog === message) return;
        state.lastChannelLog = message;
        try { $.Msg('[DLT] channel: ' + message); } catch (_) {}
    }
    function channelNow() {
        var native = nativeChannel(), label = labelChannel();
        if (native !== state.chatTarget.lastNative || label !== state.chatTarget.lastLabel) {
            state.chatTarget.lastNative = native;
            state.chatTarget.lastLabel = label;
            state.chatTarget.changes++;
            noteChannel('changed', { native: native, label: label });
        }
        return { native: native, label: label };
    }
    // Native submit retains its controller target when input closes, even if its
    // presentation classes temporarily disappear. Scope this evidence to the exact
    // controller/input and invalidate it synchronously on every native focus event.
    var nextDraftRead = 0, lastEditAt = 0, draftFocused = false;
    // The native control can stay expanded while another panel owns the keyboard.
    // Older controls without a focus API still use the existing expanded signal.
    function canReadHints() {
        try { return !state.input.BHasKeyFocus || !!state.input.BHasKeyFocus(); }
        catch (_) { return true; }
    }
    function wakeDraft(now) {
        lastEditAt = now;
        nextDraftRead = 0;
        state.nextPoll = Math.min(state.nextPoll, now + 80);
    }
    function sampleDraft(open, now) {
        var focused = open && canReadHints();
        if (draftFocused !== focused || open !== state.lastOpenReported) {
            draftFocused = focused;
            wakeDraft(now);
            state.forcePoll = true;
        }
        if (!open) {
            if (state.liveDraft && state.liveDraft.value) rememberDraft('closed');
            return;
        }
        // Events take the immediate path. Retain a bounded fallback for silent
        // native edits, channel changes and rebuilt panels without observers.
        if (now < nextDraftRead && state.liveDraft && state.liveDraft.input === state.input &&
            !state.pendingHotkey && !state.closeWatch) return;
        rememberDraft();
        nextDraftRead = now + (!focused ? 600 : now - lastEditAt < 750 ? 50 : 250);
    }
    DLTChatInputFocused = function () {
        if (stopped) return;
        resetDraftHints();
        wakeDraft(Date.now());
        state.chatTarget.epoch++; state.nativeClosedAt = 0; state.nativeSettleUntil = Date.now() + 250;
        rememberDraft();
    };
    function rememberDraft(mode) {
        var input = valid(state.input) ? state.input : find(context, 'ChatInput');
        if (!valid(input)) return;
        var now = Date.now(), epoch = state.chatTarget.epoch, previous = state.liveDraft;
        var value = mode === 'closed' ? '' : text(input).trim();
        var channel = value ? nativeChannel() || labelChannel() : '';
        if (!previous || previous.epoch !== epoch || previous.value !== value || previous.channel !== channel || previous.input !== input) {
            var same = previous && !previous.used && previous.value && value && previous.epoch === epoch &&
                previous.channel === channel && previous.input === input;
            var choices = same ? previous.choices : {all:false, names:[], views:[]};
            previous = {at:now, epoch:epoch, value:value, channel:channel, input:input, used:false, choices:choices, proof:channel?capturedChannelProof(channel):null,
                heroCorrectionToken: captureCorrectionToken()};
            state.drafts.push(previous); state.liveDraft = previous;
            if (mode !== 'closed') wakeDraft(now);
        }
        while (state.drafts.length > 1 && (state.drafts.length > 128 || now - state.drafts[0].at >= 5500)) state.drafts.shift();
    }
    DLTChatInputChanged = function () {
        if (stopped) return;
        var open = inputOpen();
        if (open) rememberDraft();
        updateDraftHints(open, Date.now());
    };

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

    function captureVersionedHotkeys(events) {
        if (!events.length) return;
        if (inputOpen()) rememberDraft();
        for (var i = 0; i < events.length; i++) {
            var event = events[i];
            if (!event || event.seq <= state.hotkeySeen) continue;
            if (event.hintSlot !== undefined && event.hintSlot !== null) {
                state.hotkeySeen = event.seq;
                try { toggleHint(event); } catch (_) { hideDraftHints(); }
                continue;
            }
            state.pendingHotkey = {seq:event.seq, at:event.at, language:event.language};
            // A delayed Enter may cross an IME commit, switch or a manual submission.
            // Never take a new line on behalf of an earlier key.
            state.pendingHotkey.guarded = event.guarded === true;
            if (state.config.outgoingHotkey === 'Enter' && !state.pendingHotkey.guarded) {
                hotkeyOutcome('backend-outdated-key'); continue;
            }
            state.pendingHotkey.precise = event.precise === true;
            var selected = null;
            for (var n = state.drafts.length - 1; n >= 0; n--) {
                if (state.drafts[n].at <= event.at) { selected = state.drafts[n]; break; }
            }
            if (event.guarded === true) {
                var age = Date.now() - event.at, why = '';
                if (!isFinite(age) || age < -100 || age > 1500) why = 'stale-key';
                else if (!inputOpen() || settingsVisible()) why = 'input-not-open';
                else if (selected && selected.used) why = 'repeat-key';
                else if (!selected || !selected.value || selected !== state.liveDraft || selected.input !== state.input ||
                         selected.epoch !== state.chatTarget.epoch || text(state.input).trim() !== selected.value) why = 'draft-changed';
                else {
                    var nativeTarget = nativeChannel(), visibleTarget = labelChannel();
                    if (!nativeTarget || state.chatTarget.conflict || nativeTarget !== selected.channel ||
                        (visibleTarget && visibleTarget !== nativeTarget)) why = 'unsupported-channel';
                }
                if (why) {
                    state.metrics.hotkeyDrops++; hotkeyOutcome(why);
                    if (why !== 'repeat-key' && why !== 'input-not-open')
                        showLocalToast(why === 'unsupported-channel' ? '频道未确认，未发送' :
                            why === 'stale-key' ? '快捷键已过期，未发送' : '草稿已变化，确认选词后再按 Enter', false);
                    continue;
                }
            }
            if (!selected || selected.used || !selected.value || !selected.channel || selected !== state.liveDraft && event.at-selected.at>=5500) {
                state.metrics.hotkeyDrops++; hotkeyOutcome('input-not-open');
                showLocalToast('未捕获到这次发送的原文，请重新按翻译快捷键。', false); continue;
            }
            captureOutgoing(selected);
        }
    }
    function capturedChannelProof(channel) {
        var current = nativeChannel();
        return current === channel && state.chatTarget.epoch > 0 && state.chatTarget.source === 'classes' && !state.chatTarget.conflict ? { channel: channel, panel: state.chatTarget.evidencePanel, input: state.input, epoch: state.chatTarget.epoch } : null;
    }
    function proofCurrent(job, desired) {
        var proof = job.channelProof;
        return !!proof && proof.channel === desired && proof.epoch === state.chatTarget.epoch && proof.input === state.input && valid(proof.input) && valid(proof.panel) && targetPanels().indexOf(proof.panel) >= 0;
    }
    function channelEvidence(desired, job) {
        var now = channelNow(), code = function (value) { return value === 'team' ? 1 : value === 'all' ? 2 : value === 'party' ? 3 : 0; };
        return code(now.native) | code(now.label) << 2 | code(desired) << 4 | (state.chatTarget.source === 'classes' ? 1 : state.chatTarget.source === 'property' ? 2 : 0) << 6 | (state.chatTarget.conflict ? 256 : 0) | (proofCurrent(job, desired) ? 512 : 0);
    }
    function channelConfirmed(desired) {
        var now = channelNow();
        // A label is useful for capturing user intent, never for authorizing a send.
        return (desired === 'team' || desired === 'all' || desired === 'party') && now.native === desired;
    }
    function ensureChannel(job, desired) {
        if (channelConfirmed(desired)) { job.retryAt = 0; return 'ok'; }
        if (state.chatTarget.lastNative && state.chatTarget.lastNative !== desired || state.chatTarget.conflict) job.channelProof = null;
        if (!state.chatTarget.lastNative && !state.chatTarget.conflict && proofCurrent(job, desired)) {
            if (!job.proofLogged) { job.proofLogged = true; audit('channel-cached', job.id, desired, null, channelEvidence(desired, job)); }
            return 'ok';
        }
        if (!state.chatTarget.readable) return 'unsupported';
        if (job.retargets >= 2) return 'unconfirmed';
        if (job.retryAt && Date.now() - job.retryAt < 250) return 'pending';
        var before = channelNow();
        if (!job.before) job.before = before.native || before.label;
        job.retryAt = Date.now();
        job.retargets++;
        var wrote = writeNativeChannel(desired);
        noteChannel('retarget', { native: before.native, label: before.label, channel: desired, result: wrote ? 'written' : 'unavailable' });
        if (!wrote) { job.retargets = 2; logChannel('no writable native channel; task kept unsent'); return 'unconfirmed'; }
        logChannel('retarget to ' + desired + ' (attempt ' + job.retargets + ')');
        return 'pending';
    }
    function restoreChannel(job) {
        // Put back the target we found after the close sequence, so our temporary redirection
        // never leaves the player's chat controller changed.
        if (job.restored || !job.before) return;
        job.restored = true;
        if (writeNativeChannel(job.before)) noteChannel('restore', { channel: job.before, result: 'restored' });
    }
    function restoreAfterClose(channel, id) {
        // Remember what the native target became after the close sequence: that is the state we
        // must put back once the send is done.
        var job = id ? state.outgoingKnown[id] : null;
        var afterClose = channelNow();
        if (job && !job.before && state.chatTarget.readable) job.before = afterClose.native || '';
        if (channelConfirmed(channel) || !state.chatTarget.readable) return;
        var wrote = writeNativeChannel(channel);
        noteChannel('retarget-after-close', { native: afterClose.native, label: afterClose.label, channel: channel, result: wrote ? 'written' : 'unavailable' });
        if (wrote) logChannel('channel restored right after closing the input: ' + channel);
    }
    function nativeInputOpen() {
        try {
            return valid(state.input) && (has(context, 'ChatExpanded') || has(state.rootChat, 'ChatExpanded') || !!(state.input.BHasKeyFocus && state.input.BHasKeyFocus()));
        } catch (_) { return false; }
    }
    function buildNoticeVisible() {
        var surfaces = [ROOT.__dltBuildText, ROOT.__dltBuildPreview];
        for (var i = 0; i < surfaces.length; i++) {
            var owner = surfaces[i] && surfaces[i].owner;
            if (owner && valid(owner.root) && valid(owner.progress) && owner.progress.visible === true &&
                owner.visible() && !displayHidden(owner.progress)) return true;
        }
        return false;
    }
    function voiceOwnsToastArea(now) {
        return (state.voiceBusyUntil || 0) > now || state.voiceCards.some(valid);
    }
    function maintainLocalToast() {
        var panel = state.localToast, layer = state.localToastLayer;
        if (!valid(panel) || !valid(layer) || panel.visible === false) return;
        var now = Date.now(), blocked = voiceOwnsToastArea(now) || buildNoticeVisible();
        var elapsed = Math.max(0, now - (state.toastCheckedAt || now));
        state.toastCheckedAt = now;
        if (blocked && panel.visible) {
            state.toastUntil += elapsed;
            if (state.expenseToast) state.expenseToast.until += elapsed;
        }
        layer.visible = !blocked;
        if (now >= state.toastUntil) panel.visible = false;
    }
    function showLocalToast(message, details) {
        if (!details && voiceOwnsToastArea(Date.now())) return false;
        var panel = state.localToast;
        if (!valid(panel)) {
            if (Date.now() < (state.nextToastLoad || 0)) return false;
            state.nextToastLoad = Date.now() + 2000;
            var layer = null;
            try {
                layer = $.CreatePanel('Panel', ROOT, 'DltToastViewport');
                layer.hittest = false; layer.hittestchildren = false;
                layer.style.width = '100%'; layer.style.height = '100%';
                layer.style.position = '0px 0px 0px'; layer.style.zIndex = '301';
                if (layer.BLoadLayout('file://{resources}/layout/dlt_toast.xml', false, false) === false)
                    throw new Error('Toast layout not loaded');
                panel = layer.FindChildTraverse('DltTranslationToast');
                if (!valid(panel)) throw new Error('Toast panel missing');
                panel.heading = panel.FindChildTraverse('DltToastTitle');
                panel.subtitle = panel.FindChildTraverse('DltToastSubtitle');
                panel.costCaption = panel.FindChildTraverse('DltToastCostCaption');
                panel.costValue = panel.FindChildTraverse('DltToastCostValue');
                panel.balance = panel.FindChildTraverse('DltToastBalance');
                if (![panel.heading, panel.subtitle, panel.costCaption, panel.costValue, panel.balance].every(valid))
                    throw new Error('Toast fields missing');
                state.localToastLayer = layer;
                state.localToast = panel;
            } catch (_) {
                if (valid(layer)) layer.DeleteAsync(0);
                audit('toast-load-failed');
                return false;
            }
        }
        panel.SetHasClass('DltToastSimple', !details);
        panel.SetHasClass('DltToastNoBalance', !!(details && details.hideBalance));
        panel.heading.text = message;
        panel.subtitle.text = details ? details.subtitle : '同频翻译';
        if (details) {
            panel.costCaption.text = details.costCaption;
            panel.costValue.text = details.cost;
            panel.balance.text = details.balance;
            panel.balance.SetHasClass('DltToastBalancePending', details.balancePending);
        }
        panel.visible = true;
        state.toastUntil = Date.now() + (details ? 4000 : 2400);
        state.toastCheckedAt = Date.now();
        maintainLocalToast();
        return true;
    }
    function showExpense(data) {
        if (!data || !Array.isArray(data.items)) return;
        var now = Date.now(), group = state.expenseToast;
        group = !group || now >= group.until ? {tasks:0, builds:0, voice:0, speech:0, incoming:0, outgoing:0, minimum:0, maximum:0, priced:0, missing:0} :
            {tasks:group.tasks, builds:group.builds, voice:group.voice, speech:group.speech, incoming:group.incoming, outgoing:group.outgoing, minimum:group.minimum, maximum:group.maximum, priced:group.priced, missing:group.missing};
        var added = false, sequence = state.deepSeekSeen || 0;
        for (var i = 0; i < data.items.length; i++) {
            var item = data.items[i];
            if (item.id <= sequence) continue;
            sequence = item.id; added = true;
            group.tasks++;
            if (item.category === 'build') group.builds++;
            else if (item.category === 'voice' || item.category === 'voice-asr') {
                group.voice++;
                if (item.category === 'voice-asr') group.speech++;
            }
            else if (item.category === 'incoming') group.incoming++;
            else if (item.category === 'outgoing') group.outgoing++;
            group.missing += item.missingUsage || 0;
            if (item.cost) { group.priced++; group.minimum += item.cost.minimum; group.maximum += item.cost.maximum; }
        }
        if (!added) return;
        function amount(value) {
            if (!value) return '0.00';
            return value < 0.000001 ? '<0.000001' : value.toFixed(6).replace(/0+$/, '').replace(/\.$/, '');
        }
        var cost = group.priced ? '约 ¥' + amount(group.minimum) +
            (group.maximum !== group.minimum ? '–' + amount(group.maximum) : '') : '暂不可估算';
        var balance = (data.balance || []).map(function (value) {
            var symbol = value.currency === 'CNY' ? '¥' : value.currency === 'USD' ? '$' : value.currency + ' ';
            var number = Number(value.total);
            return symbol + (number > 0 && number < 0.01 ? amount(number) : number.toFixed(2));
        }).join(' / ');
        var seen = balance && data.checkedAt ? new Date(data.checkedAt) : null;
        var time = seen && !isNaN(seen.getTime()) ? ('0' + seen.getHours()).slice(-2) + ':' + ('0' + seen.getMinutes()).slice(-2) : '';
        var heading = group.builds === group.tasks ? group.tasks === 1 ? '出装翻译完成' : '已翻译 ' + group.tasks + ' 套出装' :
            group.voice === group.tasks ? (group.speech ? '队友语音已处理' : '语音翻译共 ' + group.voice + ' 次') :
            group.voice ? '已完成 ' + group.tasks + ' 个翻译' :
            group.builds ? '已完成 ' + group.tasks + ' 个翻译' :
            group.incoming && group.outgoing ? '发送 ' + group.outgoing + ' · 接收 ' + group.incoming :
            group.outgoing ? '发送翻译 ' + group.outgoing + ' 条' : '接收翻译 ' + group.incoming + ' 条';
        if (!showLocalToast(heading, {
            subtitle: 'DeepSeek' + (group.voice && group.voice !== group.tasks ? (group.speech ? ' · 含队友语音' : ' · 语音 ' + group.voice + ' 次')
                : !group.voice && time ? ' · 余额 ' + time : ''),
            costCaption: (group.voice ? '累计花费' : '本次花费') + (group.missing && group.priced ? '（部分）' : ''),
            cost: cost, balance: group.voice ? '' : balance ? '余额 ' + balance : '余额待查询',
            balancePending: !balance, hideBalance: group.voice > 0
        })) return;
        state.deepSeekSeen = sequence;
        group.until = now + 4000; state.expenseToast = group;
        audit('toast-shown', null, null, null, group.tasks);
    }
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
    function requestNativeClose(id, channel) {
        var now = Date.now();
        state.nativeClosedAt = 0; state.nativeSettleUntil = now + 250;
        state.closeWatch = { id: id, channel: channel, epoch: state.chatTarget.epoch, started: now, lastAttempt: now, attempts: 1, closedAt: 0, confirmed: false, confirmedTurn: 0, input: state.input };
        audit('send-close-request', id, channel);
        // Never send a user draft as a side effect of a close request.
        if (!valid(state.input) || text(state.input)) return;
        $.DispatchEvent(stockSubmit(), state.input);
        $.DispatchEvent('CitadelChatInputBlur', state.input);
    }
    function watchClose() {
        var watch = state.closeWatch;
        if (!watch) return;
        var now = Date.now(), elapsed = now - watch.started, input = state.input;
        if (watch.epoch !== state.chatTarget.epoch || input !== watch.input || text(input) !== '' || settingsVisible()) {
            // The player is editing again; never submit or close their new input.
            state.closeWatch = null;
            audit('send-close-interrupted', watch.id, watch.channel);
            noteChannel('close', { result: 'player-typing' });
            return;
        }
        var focused = false; try { focused = !!input.BHasKeyFocus && input.BHasKeyFocus(); } catch (_) {}
        if (!nativeInputOpen() && !focused) {
            if (!watch.closedAt) watch.closedAt = now;
            if (!watch.confirmed && now - watch.closedAt >= 250) {
                watch.confirmed = true; watch.confirmedTurn = state.turn; state.nativeSettleUntil = now + 100; restoreAfterClose(watch.channel, watch.id);
                queueCaptured(state.outgoingKnown[watch.id]);
                audit('send-close-confirmed', watch.id, watch.channel, null, watch.attempts, null, null, elapsed);
            }
            // Retain the epoch-scoped watch briefly to catch a native close rebound.
            if (elapsed >= 1500) state.closeWatch = null;
            return;
        }
        watch.closedAt = 0; watch.confirmed = false; state.nativeClosedAt = 0;
        if (elapsed >= 1500 || !valid(input)) {
            state.closeWatch = null; audit('send-close-timeout', watch.id, watch.channel, 'native-close', watch.attempts);
            var blocked = watch.id && state.outgoingKnown[watch.id];
            if (blocked && !blocked.done && !blocked.attempted) { queueCaptured(blocked); refuseOutgoing(watch.id, blocked, 'native-close'); }
            noteChannel('close', { result: 'still-open' }); return;
        }
        if (watch.attempts >= 3 || now - watch.lastAttempt < 250) return;
        watch.attempts++;
        watch.lastAttempt = now; state.nativeSettleUntil = now + 250;
        $.DispatchEvent(stockSubmit(), input);
        $.DispatchEvent('CitadelChatInputBlur', input);
        audit('send-close-retry', watch.id, watch.channel, null, watch.attempts);
        noteChannel('close', { result: 'retry-' + watch.attempts });
        logChannel('chat box stayed open; retried the native close (' + watch.attempts + ')');
    }
    // Panorama's TextEntry stores Unicode scalar values, not JavaScript code units.
    // CitadelChat applies SetMaxChars(80) after the XML layout has loaded.
    function outgoingCharacterCount(value) {
        var total = 0;
        for (var i = 0; i < value.length; i++, total++) {
            var code = value.charCodeAt(i);
            if (code >= 0xd800 && code <= 0xdbff) {
                var next = value.charCodeAt(i + 1);
                if (!(next >= 0xdc00 && next <= 0xdfff)) return -1;
                i++;
            } else if (code >= 0xdc00 && code <= 0xdfff) return -1;
        }
        return total;
    }
    function sendPayload(result) {
        var mode = result.displayMode === 'bilingual' ? 'bilingual' : 'translation';
        var value = mode === 'bilingual' ? result.sendText : (result.sendText || result.english);
        return { mode: mode, value: String(value === undefined || value === null ? '' : value) };
    }
    function cacheOutgoing(results) {
        for (var i = 0; i < results.length; i++) {
            var result = results[i], job = state.outgoingKnown[result.id];
            if (!job && ['ready','waiting_channel','waiting_input'].indexOf(result.state) < 0) continue;
            if (!job && (result.isPreset === true || result.isRetry === true || result.isVoice === true)) {
                var knownKeys = Object.keys(state.outgoingKnown);
                for (var x = 0; knownKeys.length > 48 && x < knownKeys.length; x++) if (state.outgoingKnown[knownKeys[x]].done) { delete state.outgoingKnown[knownKeys[x]]; knownKeys.pop(); }
                job = state.outgoingKnown[result.id] = { id: result.id, channel: result.channel, ordinal: ++state.outgoingOrdinal, created: Date.now(), original: result.original, displayMode: result.displayMode, done: false, nextPart: 0, retargets: 0, retryAt: 0, before: '', restored: false };
            }
            if (job && !job.done) job.result = result;
        }
        // Keep replay protection for pending acknowledgements, not an unbounded
        // history of every chat in a long lobby session.
        var keys = Object.keys(state.outgoingKnown), remaining = keys.length;
        for (var old = 0; remaining > 96 && old < keys.length; old++) {
            var id = keys[old], previous = state.outgoingKnown[id];
            if (previous.done && state.outgoingSent.indexOf(id) < 0 && !state.outgoingPartAcks.some(function (ack) { return ack.id === id; })) {
                delete state.outgoingKnown[id]; remaining--;
            }
        }
    }
    function processOutgoing() {
        if (!hasPendingOutgoing()) return;
        var now = Date.now(), input = state.input, focused = false;
        try { focused = valid(input) && input.BHasKeyFocus && input.BHasKeyFocus(); } catch (_) {}
        var idle = valid(input) && !focused && !nativeInputOpen() && !settingsVisible();
        if (!idle) state.nativeClosedAt = 0;
        else if (!state.nativeClosedAt) state.nativeClosedAt = now;
        var keys = Object.keys(state.outgoingKnown).sort(function (a,b) { return state.outgoingKnown[a].ordinal - state.outgoingKnown[b].ordinal; });
        for (var i = 0; i < keys.length; i++) {
            var job = state.outgoingKnown[keys[i]], result = job.result;
            if (job.done) continue;
            if (job.guarded && !job.nextPart && now >= job.until) {
                refuseOutgoing(job.id, job, 'timeout'); job.result = null;
                audit('send-failed', job.id, job.channel, 'timeout'); continue;
            }
            if (job.guarded && !job.reported && now - job.created > 750) {
                job.reported = true;
                if (state.latestGuarded === job.id) showLocalToast(!result || result.state === 'queued' || result.state === 'translating' ? '正在翻译…' : '译文就绪，等待安全提交', false);
            }
            if (now - job.created > ((job.timeoutSeconds || state.config.outgoingTimeoutSeconds) + 5) * 1000) { queueCaptured(job); refuseOutgoing(job.id, job, 'timeout'); job.result = null; audit('send-failed', job.id, job.channel, 'timeout'); continue; }
            // A user reopen cancels automatic closing, not the captured task.
            if (job.capture && idle && now >= state.nativeSettleUntil && now - state.nativeClosedAt >= 250 && (!state.closeWatch || state.closeWatch.confirmed && state.closeWatch.confirmedTurn < state.turn)) { queueCaptured(job); continue; }
            if (job.capture) { outgoingStatus(job, 0, 'waiting_input', settingsVisible() ? 'settings' : 'input'); continue; }
            if (!result) continue;
            if (result.isVoice && (!state.dictationCanSend || !state.matchIdentity || state.matchIdentity === '0' || now - state.dictationReplyAt > 1000)) continue;
            if (result.state === 'waiting_input' && !result.sendText) continue; // retained registration, not a translated payload
            var part = Number(result.partIndex || 0), parts = Number(result.partCount || 1);
            if (parts < 1 || parts > 8 || part < 0 || part >= parts || part % 1 || parts % 1) continue;
            if (job && part !== (job.nextPart || 0)) continue;
            if (!job || job.done) continue;
            if (result.channel !== job.channel) {
                audit('send-failed', job.id, job.channel, 'channel-mismatch');
                refuseOutgoing(job.id, job, 'channel-fault'); continue;
            }
            if (result.state === 'failed') { job.done = true; audit('send-failed', result.id, result.channel);
                if (job.guarded) showLocalToast('发送失败，请到最近发送查看原文', false);
                continue; }
            if (!state.config.outgoingEnabled) { refuseOutgoing(result.id, job, 'disabled'); continue; }
            if ((['ready','waiting_channel','waiting_input'].indexOf(result.state) < 0) || job.attempted || Date.now() < state.nextSendAt) continue;
            if (result.channel !== 'team' && result.channel !== 'all' && result.channel !== 'party') { job.done = true; continue; }
            var payload = sendPayload(result);
            if (payload.mode === 'bilingual' && !result.sendText) {
                // Do not silently send English only when the user asked for 原文 + 英文.
                state.metrics.sendErrors++;
                logChannel('backend has no SendText for a bilingual task; refused instead of sending English only');
                refuseOutgoing(result.id, job, 'backend-outdated');
                continue;
            }
            // Same single-line plain text rules as the backend, applied a second time here.
            var payloadCharacters = outgoingCharacterCount(payload.value);
            if (payloadCharacters < 1 || payloadCharacters > 80 || /[\x00-\x1f\x7f";\\]/.test(payload.value)) {
                state.metrics.sendErrors++;
                refuseOutgoing(result.id, job, 'invalid-send-text');
                continue;
            }
            // The native input is also the user's editor. Defer while they are typing;
            // never close a newly opened chat or change the current chat channel.
            if (!idle || now < state.nativeSettleUntil || now - state.nativeClosedAt < 250 || state.closeWatch && (!state.closeWatch.confirmed || state.closeWatch.confirmedTurn === state.turn)) {
                outgoingStatus(job, part, 'waiting_input', settingsVisible() ? 'settings' : 'input'); continue;
            }
            if (keys.some(function (id) { var earlier = state.outgoingKnown[id]; return !earlier.done && earlier.channel === result.channel && earlier.ordinal < job.ordinal; })) continue;
            if (state.channelFault) {
                outgoingStatus(job, part, 'waiting_channel', 'channel-fault');
                if (!job.waiting) { job.waiting = true; state.metrics.channelWaits++; audit('channel-wait', result.id, result.channel, 'unknown-channel', channelEvidence(result.channel, job)); }
                logChannel('held: an earlier message appeared in a different channel (' + state.channelFault + ')');
                continue;
            }
            var verdict = ensureChannel(job, result.channel);
            if (verdict === 'pending') continue;
            if (verdict !== 'ok') {
                outgoingStatus(job, part, 'waiting_channel', 'channel');
                if (!job.waiting) { job.waiting = true; state.metrics.channelWaits++; audit('channel-wait', result.id, result.channel, 'unknown-channel', channelEvidence(result.channel, job)); }
                job.channelWaitReason = verdict;
                continue;
            }
            job.waiting = false; outgoingStatus(job, part, 'ready');
            job.attempted = true; // Never repeat a command after an uncertain dispatch.
            var draft = text(state.input);
            try {
                state.input.text = payload.value;
                if (text(state.input) !== payload.value) {
                    // A future game build or another UI mod may impose a smaller limit.
                    // Read the actual stored value before dispatch; never send a prefix.
                    state.metrics.sendErrors++;
                    refuseOutgoing(result.id, job, 'input-truncated');
                    continue;
                }
                state.nextSendAt = Date.now() + 900;
                var accepted = $.DispatchEvent(stockSubmit(), state.input);
                state.metrics.sendAttempts++;
                // Native "keep text" and party chat can retain the entry value
                // after an accepted event. Input clearing is not a receipt: never
                // cancel the translated remainder based on this presentation state.
                if (accepted !== false) {
                    if (parts > 1) state.outgoingPartAcks.push({ id: result.id, part: part }); else state.outgoingSent.push(result.id);
                    job.nextPart = part + 1;
                    audit('send-submitted', result.id, result.channel, null, part);
                    if (job.guarded && state.latestGuarded === job.id && part + 1 >= parts)
                        showLocalToast((job.channel === 'team' ? '友军' : job.channel === 'party' ? '小队' : '全体') + ' · 已提交，等待本地回显', false);
                    outgoingStatus(job, part, 'dispatched');
                    state.echoes.push({ id: result.id, part: part, text: normalized(payload.value), channel: result.channel, at: Date.now(), checked: false });
                    while (state.echoes.length > 32) finishEcho(state.echoes.shift(), 'echo_unobserved', 'capacity');
                    state.recentOwn.push({ text: payload.value, original: job.original || result.original || '', channel: result.channel,
                        displayMode: job.displayMode || result.displayMode, voiceOriginal: result.isVoice && !result.english, at: Date.now(), views: {} });
                    while (state.recentOwn.length > 32) state.recentOwn.shift();
                    noteChannel('submit', { channel: result.channel, result: 'dispatched' });
                } else { state.metrics.sendErrors++; noteChannel('submit', { channel: result.channel, result: 'rejected' }); refuseOutgoing(result.id, job, 'submit-rejected'); }
                job.done = job.refused || part + 1 >= parts;
                if (!job.done) job.attempted = false;
            } catch (_) { job.done = true; state.metrics.errors++; state.metrics.sendErrors++; refuseOutgoing(result.id, job, 'submit-error'); }
            finally {
                if (valid(state.input)) state.input.text = draft;
                restoreChannel(job);
                if (!job.done) { job.retargets = 0; job.retryAt = 0; job.before = ''; job.restored = false; }
            }
        }
    }
    function finishEcho(echo, status, reason) {
        if (!echo || echo.checked) return;
        echo.checked = true;
        var job = state.outgoingKnown[echo.id];
        if (job) outgoingStatus(job, echo.part, status, reason);
        audit(status === 'echo_observed' ? 'send-echo-observed' : 'send-echo-unobserved', echo.id, echo.channel, reason, echo.part, null, null, Math.max(0, Date.now() - echo.at));
        if (state.latestGuarded === echo.id && job && job.guarded && !settingsVisible()) {
            if (reason === 'channel-mismatch') showLocalToast('回显频道不同，已暂停发送', false);
            else if (job.done && !inputOpen()) showLocalToast(status === 'echo_observed' ? '已看到自己的消息' : '已提交，未确认回显，勿重复发送', false);
        }
    }
    function expireEchoes() {
        var now = Date.now();
        for (var i = 0; i < state.echoes.length; i++) if (now - state.echoes[i].at >= 8000) finishEcho(state.echoes[i], 'echo_unobserved', 'timeout');
        state.echoes = state.echoes.filter(function (x) { return now - x.at < 8000; });
    }
    // A local row is observation only. Repeated identical bodies cannot identify
    // a unique task/part, including duplicate chat/HUD views of the same row.
    function checkEcho(value, channel, role, freshText) {
        if (!freshText || role !== 'self') return;
        if (['team','all','party'].indexOf(channel) < 0) {
            var hints = state.echoes.filter(function (x) { return !x.checked && Date.now() - x.at < 8000 && x.text === value; });
            if (hints.length === 1) {
                var hint = hints[0], key = channel === 'hud' ? 'echo-hud-only' : 'echo-label-unknown';
                if (!hint[key]) {
                    hint[key] = true;
                    audit(key, hint.id, hint.channel, null, hint.part, null, null, Math.max(0, Date.now() - hint.at));
                }
            }
            return;
        }
        var matches = state.echoes.filter(function (x) { return Date.now() - x.at < 8000 && x.text === value; });
        if (matches.length !== 1) {
            for (var i = 0; i < matches.length; i++) finishEcho(matches[i], 'echo_unobserved', 'ambiguous');
            return;
        }
        var echo = matches[0]; if (echo.checked) return;
        if (channel === echo.channel) { finishEcho(echo, 'echo_observed'); noteChannel('echo', { channel: channel, result: 'observed-local' }); return; }
        finishEcho(echo, 'echo_unobserved', 'channel-mismatch');
        state.channelFault = echo.channel + '->' + channel; state.metrics.channelFaults++;
        noteChannel('echo', { channel: channel, result: 'mismatch' });
        logChannel('a ' + echo.channel + ' message appeared in ' + channel + '; further sends are held');
    }
    function refuseOutgoing(id, job, reason) {
        if (job.refused) return;
        if (job.guarded) showLocalToast(reason === 'timeout' ? '消息已过期，已停止发送' :
            reason === 'channel-fault' ? '频道不一致，已停止发送' :
            reason === 'submit-error' ? '提交结果未知，请先检查聊天记录' : '发送中止，请查看最近发送', false);
        job.refused = true; job.done = true;
        state.outgoingRefused.push({ id: id, reason: reason });
        while (state.outgoingRefused.length > 12) state.outgoingRefused.shift();
    }
    function localTeam() {
        try {
            var detected = 0;
            if (typeof Players !== 'undefined' && Players.GetLocalPlayer && Players.GetTeam) detected = Number(Players.GetTeam(Players.GetLocalPlayer()));
            if (detected === 2 || detected === 3) return detected;
            if (typeof Game !== 'undefined' && Game.GetLocalPlayerInfo) detected = Number(Game.GetLocalPlayerInfo().player_team_id);
            if (detected === 2 || detected === 3) return detected;
        } catch (_) {}
        var panels = [discoveryFind('TeamFriendly'), discoveryFind('TeamEnemy')];
        for (var p = 0; p < panels.length; p++) {
            var teamPanel = panels[p];
            if (!valid(teamPanel)) continue;
            if (has(teamPanel, 'friend') || classes(teamPanel, 'LocalPlayer').length) {
                if (has(teamPanel, 'team1')) return 2;
                if (has(teamPanel, 'team2')) return 3;
            }
        }
        return 0;
    }
    function rowRole(row, kind, team, channelText) {
        if (has(row, 'IsSelf') || classes(row, 'SenderLocalClient').length) return 'self';
        if (has(row, 'IsEnemy') || has(row, 'enemy')) return 'enemy';
        var channel = channelText;
        if (channelOf(channel) === 'team' || channelOf(channel) === 'party') return 'peer';
        if (has(row, 'friend') || has(row, 'IsFriendly') || has(row, 'IsAlly')) return 'peer';
        if (kind === 'hud' && state.team && team) return team === state.team ? 'peer' : 'enemy';
        return 'unknown';
    }
    function rowText(row, kind, contents) {
        if (kind === 'hud') return normalized(text(hudSource(row).text));
        if (kind === 'lobby') return contentText(classes(row, 'ChatLine')[0]);
        return contentText(contents);
    }
    function shouldTranslate(value) {
        if (!value || value.length > 1024) return false;
        // The backend applies the user's language and skip preference.
        return /[A-Za-z\u0370-\u052f\u0530-\u058f\u0590-\u06ff\u0900-\u0dff\u10a0-\u10ff\u3040-\u30ff\u3400-\u9fff\uf900-\ufaff\uff21-\uff5a\uac00-\ud7af\u00c0-\u024f\u0e00-\u0e7f]/.test(value);
    }
    function roleAllowed(role) {
        // all_players is the shipped default: teammates, enemies, the local player and messages
        // whose side is unknown all translate. teammates keeps the old conservative filter.
        if (state.config.incomingScope === 'teammates') return role === 'peer';
        return role === 'peer' || role === 'self' || role === 'enemy' || role === 'unknown';
    }
    function rolesCompatible(a, b) { return a === b || a === 'unknown' || b === 'unknown'; }
    function realChannel(value) { return value === 'team' || value === 'all' ? value : ''; }
    function observe(row, kind, team) {
        if (!valid(row) || (kind === 'hud' && has(row, 'Expired'))) return;
        var correctionToken = correctionRowToken(row, kind);
        state.metrics.rows++; state.metrics[kind + 'Rows']++;
        var source = kind === 'hud' ? hudSource(row) : null;
        var contents = source ? source.host : find(row, 'MessageContents');
        var quick = has(row, 'Ping') || has(contents, 'Ping') || !!find(row, 'PingLabel') || (kind === 'hud' && (has(row, 'MessageType_MapPing') || has(row, 'MessageType_AbilityPing') || has(row, 'MessageType_PingWheel') || has(row, 'MessageType_ItemDraftReaction') || has(row, 'MessageType_PlayerTyping')));
        // Read these controls once per scan, rather than repeating tree searches for text, role and channel.
        var channelText = text(classes(row, kind === 'lobby' ? 'ChatLinePrefix' : 'ChannelName')[0]);
        var value = source ? normalized(text(source.text)) : rowText(row, kind, contents), role = rowRole(row, kind, team, channelText);
        // Missing children during native snippet rebuilding are not a new empty message.
        // Preserve the old binding until the original returns or a real new text is seen.
        if (source && !quick && (!valid(source.text) || !value)) return;
        var channel = kind === 'hud' ? 'hud' : channelOf(channelText) || (kind === 'lobby' ? 'lobby' : '');
        var sender = text(classes(row, kind === 'lobby' ? 'ChatPersona' : 'SenderName')[0]).slice(0, 100);
        var nativeId = nativeMessageId(row);
        var identity = readHeroIdentity(row, contents, value + '\n' + sender, kind, team, sender, nativeId);
        // The native roster's LocalPlayer marker also identifies server-returned
        // history/HUD rows that lack the local-only SenderLocalClient snippet.
        if (identity && identity.local === true) role = 'self';
        var freshText = value !== row.__dltEchoObservedText ||
            (nativeId && row.__dltEchoNativeId && nativeId !== row.__dltEchoNativeId);
        row.__dltEchoObservedText = value;
        if (nativeId || freshText) row.__dltEchoNativeId = nativeId;
        if (freshText && value && !quick) audit('row-' + role, null, channel || 'unknown');
        // Some native rows paint the message before ChannelName or the local identity.
        // Arm a retry only against the exact outstanding part present at first sight.
        // A later submission with the same text must never revive an older row.
        if (freshText) {
            row.__dltEchoPending = null;
            if (!quick && value && kind !== 'hud' && (role !== 'self' || !channel) && state.echoes.length) {
                var pending = state.echoes.filter(function (e) { return !e.checked && e.text === value && Date.now() - e.at < 8000; });
                if (pending.length === 1) row.__dltEchoPending = { id:pending[0].id, part:pending[0].part, at:pending[0].at, session:state.session };
            }
        }
        var retryEcho = false, ticket = row.__dltEchoPending;
        if (!freshText && ticket) {
            if (ticket.session !== state.session || Date.now() - ticket.at >= 8000 || quick) row.__dltEchoPending = null;
            else if (role === 'self' && (channel === 'team' || channel === 'party' || channel === 'all')) {
                retryEcho = state.echoes.some(function (e) {
                    return !e.checked && e.id === ticket.id && e.part === ticket.part && e.at === ticket.at && e.text === value;
                });
                row.__dltEchoPending = null;
            }
        }
        checkEcho(value, channel, role, !quick && (freshText || retryEcho));
        var scope = state.config.incomingScope === 'teammates' ? 'teammates' : 'all_players';
        var receiveTarget = state.config.incomingTargetLanguage || 'zh-Hans';
        var targetKey = receiveTarget === 'custom' ? [receiveTarget, state.config.incomingCustomLanguage || '', state.config.incomingCustomLanguageCode || ''].join('|') : receiveTarget;
        var fingerprint = targetKey + '\n' + value + '\n' + sender + '\n' + role + '\n' + channel + '\n' + String(quick) + '\n' + scope + '\n' + String(!!state.config.enabled) + '\n' + String(!!state.config.outgoingUseContext) + '\n' + nativeId;
        if (row.__dltFingerprint === fingerprint && row.__dltSession === state.session) {
            var cached = row.__dltRecord, ownedLabel = row.__dltLabel;
            if (cached && !showRecord(cached)) return;
            if (cached && updateIdentity(cached, identity, sender)) queueRender(cached);
            if (kind === 'hud' && independentDisplay() && cached && cached.translation && !cached.feedEnded && !state.feedSlots.some(function (slot) { return slot.record === cached && slot.revision === cached.revision; })) queueRender(cached);
            if (kind === 'hud' && !nativeDisplay()) {
                if (cached && cached.translation && !cached.feedEnded && !state.feedSlots.some(function (slot) { return slot.record === cached && slot.revision === cached.revision; })) queueRender(cached);
                return;
            }
            // Native snippets can rebuild their children while retaining the ChatMessage panel.
            // Recover only a still-live view of the same record, without a duplicate request.
            var wrongHost = kind === 'hud' && valid(ownedLabel) && (!inside(ownedLabel, contents || row) || ownedLabel.GetParent() !== contents);
            var hiddenLabel = kind === 'hud' && ownHudLabelHidden(ownedLabel);
            if (cached && state.recordsById[cached.id] === cached && cached.translation && !(kind === 'hud' && nativeHudUpdateBlocked(ownedLabel, cached)) &&
                (!valid(ownedLabel) || !inside(ownedLabel, row) || wrongHost || hiddenLabel || !(kind === 'hud' ? nativeHudCurrent(ownedLabel, cached) : text(ownedLabel) === nativeLabelText(cached)) || !labelFontCurrent(ownedLabel))) {
                queueRender(cached);
                if (kind === 'hud') state.metrics.hudRecovered++;
            }
            return;
        }
        if (valid(row.__dltLabel)) { if (kind === 'hud') clearNativeHudLabel(row.__dltLabel); else { row.__dltLabel.text = ''; row.__dltLabel.visible = false; } }
        if (kind !== 'hud' && valid(row.__dltBox)) row.__dltBox.visible = false;
        row.__dltFingerprint = fingerprint; row.__dltSession = state.session; row.__dltRecord = null;
        if (role === 'self' && !roleAllowed(role)) state.metrics.skippedSelf++;
        if (role === 'unknown' && !roleAllowed(role)) state.metrics.skippedUnknown++;
        var translateWanted = state.config.enabled && !quick && shouldTranslate(value) && roleAllowed(role);
        var contextWanted = state.config.outgoingUseContext && !quick && value && value.length <= 1024 && (channel === 'team' || channel === 'all' || channel === 'party');
        if (!translateWanted && !contextWanted) return;
        var own = null, now = Date.now();
        while (state.recentOwn.length && now - state.recentOwn[0].at > 8000) state.recentOwn.shift();
        if (role === 'self') for (var e = state.recentOwn.length - 1; e >= 0; e--) {
            var sent = state.recentOwn[e];
            if ((targetKey === 'zh-Hans' || sent.voiceOriginal) && !sent.views[kind] && sent.text === value && (channel === sent.channel || kind === 'hud')) { own = sent; sent.views[kind] = true; break; }
        }
        if (own && own.voiceOriginal) { if (!contextWanted) return; translateWanted = false; }
        if (translateWanted && own && own.original && /[\u3400-\u9fff]/.test(own.original)) {
            state.metrics.localEchoReused++;
            if (contextWanted && state.outbox.length < 64) state.outbox.push({ id: 'ctx-' + String(++state.serial), text: value, sender: '', channel: channel, contextOnly: true });
            if (own.displayMode === 'bilingual') return; // The original Chinese is already in the sent line.
            var local = { id: 'local-' + String(++state.serial), original: value, sender: sender, role: role, channel: channel,
                created: now, revision: 1, done: true, translation: own.original, stage: 'local', isSelf: true,
                targetKey: targetKey, wantsTranslation: true,
                hudSeen: kind === 'hud' && row.__dltRetiredFeedFingerprint !== fingerprint, displayChannel: own.channel,
                views: [{row:row,kind:kind,fingerprint:fingerprint}] };
            local.nativeId = nativeId; updateIdentity(local, identity, sender);
            state.records.push(local); state.recordsById[local.id] = local; row.__dltRecord = local; queueRender(local); return;
        }
        var record = null;
        for (var i = state.records.length - 1; i >= 0; i--) {
            var candidate = state.records[i];
            // Both native views carry chat_message_id. Different IDs must never merge,
            // even when two players send the same text in the same scan.
            if (nativeId && candidate.nativeId && nativeId !== candidate.nativeId) continue;
            var sameNative = !!nativeId && nativeId === candidate.nativeId;
            if (!sameNative && Date.now() - candidate.created > 2500) continue;
            if (candidate.original !== value || candidate.targetKey !== targetKey) continue;
            if (identity && candidate.hero && candidate.hero !== identity.name) continue;
            if (translateWanted && !candidate.wantsTranslation) continue;
            if (!rolesCompatible(candidate.role, role)) continue;
            if (candidate.sender && sender && candidate.sender !== sender) continue;
            // Views without a channel marker (HUD bubbles, lobby) stay compatible; a definite
            // team/all mismatch must not be merged into one translation.
            if (realChannel(candidate.channel) && realChannel(channel) && realChannel(candidate.channel) !== realChannel(channel)) continue;
            // The same view never merges twice; a third ambiguous hit is treated as a new message.
            if (candidate.views.some(function (v) { return v.kind === kind; })) continue;
            if (record) { record = null; break; }
            record = candidate;
        }
        if (!record) {
            // A saturated bridge is temporary. Do not permanently mark a visible row as
            // handled before its task can enter the outbox; the next bounded scan retries it.
            if (state.outbox.length >= 64) { row.__dltFingerprint = null; if (kind === 'hud') state.metrics.hudDeferredScans++; return; }
            record = { id: String(++state.serial), original: value, sender: sender, role: role, channel: channel,
                created: Date.now(), nativeId: nativeId, targetKey: targetKey, wantsTranslation: translateWanted, revision: 0, done: !translateWanted, translation: '', stage: '', views: [],
                heroCorrectionToken: correctionToken };
            state.records.push(record); state.recordsById[record.id] = record;
            if (translateWanted) audit('receive-queued', record.id, channel || 'unknown');
            state.outbox.push({ id: record.id, text: value, sender: sender, channel: channel, contextOnly: !translateWanted });
        }
        if (!record.nativeId && nativeId) record.nativeId = nativeId;
        if (role === 'self') record.isSelf = true;
        updateIdentity(record, identity, sender);
        record.views.push({ row: row, kind: kind, fingerprint: fingerprint });
        if (kind === 'hud') {
            record.hudSeen = row.__dltRetiredFeedFingerprint !== fingerprint;
            if (has(row, 'MessageTarget_GameAll')) record.displayChannel = 'all';
            else if (has(row, 'MessageTarget_GameAllies')) record.displayChannel = 'team';
            state.metrics.hudBindings++; audit('hud-bound', record.id);
        }
        row.__dltRecord = record;
        if (record.translation) queueRender(record);
    }
    function scanContainer(container, kind, team, limit) {
        var n = count(container), tail = Math.min(n,limit), older = n - limit;
        var tailState = container && container.__dltTailState;
        var tailChanged = !tailState || tailState.count !== n;
        if (tailChanged) tailState = { count: n, cursor: 0 };
        var canOlder = older > 0 && (kind === 'hud' || inputOpen());
        var olderFirst = canOlder && !!container.__dltOlderTurn;
        if (canOlder) container.__dltOlderTurn = !olderFirst;
        // Split the row allowance and alternate which range goes first. Otherwise
        // a permanent 24-row tail consumes all 24 slots and old rows never run;
        // a slow first native lookup must not starve one range forever either.
        var quota = canOlder ? Math.max(1,Math.floor((state.readBudget ? state.readBudget.left : limit*2)/2)) : tail;
        if (tailChanged) tailState.cursor = Math.max(0,tail-Math.min(tail,canOlder ? quota : tail));
        for (var phase = 0; phase < (canOlder ? 2 : 1); phase++) {
            var oldRange = canOlder && (phase === 0 ? olderFirst : !olderFirst);
            var size = oldRange ? older : tail;
            var cursor = oldRange ? container.__dltScanCursor || 0 : tailState.cursor;
            if (cursor >= size) cursor = 0;
            var wanted = Math.min(size,canOlder ? quota : tail), read = 0;
            for (; read < wanted; read++) {
                if (state.readBudget && (state.readBudget.left <= 0 || Date.now() >= state.readBudget.until)) { performanceBucket().deferredWork++; break; }
                if (state.readBudget) state.readBudget.left--;
                var index = oldRange ? (cursor+read)%size : n-tail+(cursor+read)%size;
                try { observe(child(container,index),kind,team); } catch (_) { state.metrics.errors++; }
            }
            if (oldRange) container.__dltScanCursor = size ? (cursor+read)%size : 0;
            else tailState.cursor = size ? (cursor+read)%size : 0;
        }
        if (container) container.__dltTailState = tailState;
    }
    function scanChat() {
        // All history owners share one row/deadline budget. Include the legacy
        // lobby in the rotation so a busy regular tail cannot consume its turn.
        var regular = state.chats.length, total = regular + (valid(state.lobby) ? 1 : 0);
        if (!total) return;
        var start = (state.chatScanCursor || 0) % total;
        for (var i = 0; i < total; i++) {
            var index = (start+i) % total;
            scanContainer(index < regular ? state.chats[index] : state.lobby, index < regular ? 'regular' : 'lobby', 0, 24);
        }
        state.chatScanCursor = (start+1) % total;
    }
    function discoveryFind(id) {
        var panel = state.discoveryIndex[id];
        return inside(panel, ROOT) ? panel : null;
    }
    function stepDiscovery() {
        // Native roots are frequently appended at a scene transition. Probe only
        // the first/last few direct children before continuing the bounded walk.
        function remember(panel) {
            if (!valid(panel)) return;
            var id = String(panel.id || '');
            if (['Chat', 'ChatMessages', 'ChatLinesPanel', 'Team1Chat', 'Team2Chat', 'SubOptions', 'TeamFriendly', 'TeamEnemy'].indexOf(id) >= 0) state.discoveryIndex[id] = panel;
        }
        var rootCount = count(ROOT);
        for (var edge = 0; edge < Math.min(16, rootCount); edge++) {
            remember(child(ROOT, edge));
            if (rootCount - 1 - edge >= 16) remember(child(ROOT, rootCount - 1 - edge));
        }
        var walk = state.discoveryWalk;
        if (!walk) walk = state.discoveryWalk = { stack: [{ panel: ROOT, index: -1 }], visited: 0 };
        var started = Date.now(), work = 0;
        while (walk.stack.length && work < 64 && Date.now() - started < 2) {
            var frame = walk.stack[walk.stack.length - 1], panel = frame.panel;
            work++;
            if (!valid(panel)) { walk.stack.pop(); continue; }
            if (frame.index === -1) {
                walk.visited++; frame.index = 0;
                var id = String(panel.id || '');
                remember(panel);
                if (id === 'ChatMessages' || id === 'ChatLinesPanel' || id === 'Messages' || walk.stack.length >= 64) { walk.stack.pop(); continue; }
            }
            if (frame.index >= count(panel)) { walk.stack.pop(); continue; }
            walk.stack.push({ panel: child(panel, frame.index++), index: -1 });
        }
        if (!walk.stack.length) state.discoveryWalk = null;
        return !!state.discoveryWalk;
    }
    function discover() {
        var walking = stepDiscovery();
        if (!valid(state.chat)) state.chat = find(context, 'ChatMessages');
        if (!valid(state.rootChat)) state.rootChat = discoveryFind('Chat');
        if (!valid(state.rootMessages)) state.rootMessages = find(state.rootChat, 'ChatMessages') || discoveryFind('ChatMessages');
        state.chats = [];
        var candidates = [state.chat, state.rootMessages];
        for (var c = 0; c < candidates.length; c++) if (valid(candidates[c]) && state.chats.indexOf(candidates[c]) < 0) state.chats.push(candidates[c]);
        if (!valid(state.lobby)) state.lobby = discoveryFind('ChatLinesPanel');
        ensureBridge();
        if (!valid(state.input)) state.input = find(context, 'ChatInput');
        if (!valid(state.targetLabel)) state.targetLabel = find(context, 'ChatTargetLabel');
        // Searching the full root is limited to infrequent discovery, never the normal scan loop.
        var team = localTeam();
        state.team = team; state.hudRoots = state.hudRoots || [];
        var hudIds = ['Team1Chat', 'Team2Chat'];
        for (var h = 0; h < hudIds.length; h++) {
            if (!inside(state.hudRoots[h], ROOT)) state.hudRoots[h] = discoveryFind(hudIds[h]);
        }
        refreshBubbles();
        try {
            if (!inside(state.menuMount, ROOT)) {
                state.menuMount = null;
                var settings = discoveryFind('SubOptions');
                // The settings entry must not wait minutes behind incremental HUD
                // discovery. Use the engine's established targeted lookup only while
                // missing, with backoff; never repeat it while our mount is attached.
                if (!valid(settings) && Date.now() >= state.nextMenuProbe) {
                    settings = find(ROOT, 'SubOptions');
                    state.nextMenuProbe = Date.now() + (state.menuProbeMisses < 5 ? 2000 : 10000);
                    if (valid(settings)) { state.discoveryIndex.SubOptions = settings; state.menuProbeMisses = 0; }
                    else state.menuProbeMisses++;
                }
                if (valid(settings)) {
                    state.menuMount = find(settings, 'DltMenuMount');
                    if (!valid(state.menuMount)) {
                        var settingsButton = find(settings, 'settings');
                        var nativeRow = valid(settingsButton) && settingsButton.GetParent ? settingsButton.GetParent() : null;
                        var inline = valid(nativeRow) && has(nativeRow, 'SettingsRow');
                        var mount = $.CreatePanel('Panel', inline ? nativeRow : settings, 'DltMenuMount');
                        mount.style.width = 'fit-children';
                        if (inline) mount.AddClass('DltMenuInlineMount');
                        var menuLoaded = mount.BLoadLayout('file://{resources}/layout/dlt_menu.xml', false, false);
                        if (menuLoaded === false) { mount.DeleteAsync(0); audit('menu-failed'); throw new Error('DLT menu layout failed'); }
                        audit('menu-mounted');
                        // A menu variant without the native settings row gets one compact fallback row.
                        // Even in that case, never move QOL or native primary buttons.
                        var quit = !inline ? find(settings, 'quit') : null;
                        if (quit && settings.MoveChildBefore) settings.MoveChildBefore(mount, quit);
                        state.menuMount = mount;
                    }
                }
            }
        } catch (_) { state.metrics.errors++; }
        state.nextDiscovery = Date.now() + (walking ? 50 : state.hud.length ? 10000 : 2000);
    }
    function scanBubbles() {
        // Message containers are rebuilt independently of the chat and their HUD root.
        // Resolve only inside two cached roots each scan; full-root discovery remains infrequent.
        discoverExtraHudRoots(); refreshBubbles(); retryHud(); maintainFeed();
        var start = state.hudScanCursor || 0;
        for (var h = 0; h < state.hud.length; h++) { var current = state.hud[(start+h)%state.hud.length]; scanContainer(current.panel, 'hud', current.team, 12); }
        state.hudScanCursor = state.hud.length ? (start+1)%state.hud.length : 0;
    }
    function explicitlyHidden(panel) {
        for (var d = 0; d < 32 && valid(panel); d++) {
            try { if (panel.visible === false) return true; panel = panel.GetParent ? panel.GetParent() : null; } catch (_) { return true; }
        }
        return false;
    }
    function discoverExtraHudRoots() {
        // An old HUD can remain valid and attached while its replacement has the same IDs.
        // Walk at most 64 discovery edges per scan, skip chat/message subtrees, and cache
        // at most eight roots. Never perform an unbounded full-root traversal in this loop.
        function remember(item) {
            var id = ''; try { id = item.id || ''; } catch (_) { return false; }
            if (id !== 'Team1Chat' && id !== 'Team2Chat') return false;
            var seed = state.hudRoots || [], extras = state.extraHudRoots;
            if (seed.indexOf(item) < 0 && !extras.some(function (entry) { return entry.root === item; })) {
                extras.push({ root: item, team: id === 'Team1Chat' ? 2 : 3 });
                if (extras.length > 6) extras.shift();
            }
            return true;
        }
        // Native team HUDs share a small ChatContainer. Catch a replacement there
        // immediately even if neither its old root nor the outer screen was destroyed.
        var parents = [], seeds = state.hudRoots || [];
        for (var s = 0; s < seeds.length; s++) if (valid(seeds[s])) {
            var parent = null; try { parent = seeds[s].GetParent(); } catch (_) {}
            if (valid(parent) && parents.indexOf(parent) < 0) parents.push(parent);
        }
        for (var a = 0; a < parents.length; a++) for (var c = 0, size = Math.min(count(parents[a]), 16); c < size; c++) remember(child(parents[a], c));
        var n = count(ROOT), search = state.hudSearch, now = Date.now();
        if (!search || search.rootCount !== n || (!search.stack.length && now >= search.next)) {
            search = state.hudSearch = { rootCount: n, stack: [{ panel: ROOT, index: n - 1, depth: 0 }], next: now + 2000 };
        }
        for (var budget = 0; budget < 64 && search.stack.length; budget++) {
            var frame = search.stack[search.stack.length - 1];
            if (!valid(frame.panel) || frame.index < 0) { search.stack.pop(); continue; }
            var item = child(frame.panel, frame.index--); if (!valid(item)) continue;
            var id = ''; try { id = item.id || ''; } catch (_) { continue; }
            if (remember(item)) continue;
            if (item === context || id === 'DltIncomingFeed' || id === 'DltDisplayPreview' || id === 'ChatMessages' || id === 'ChatLinesPanel' || id === 'Messages') continue;
            var children = count(item);
            if (children && frame.depth < 24) search.stack.push({ panel: item, index: children - 1, depth: frame.depth + 1 });
        }
        if (!search.stack.length && budget > 0) search.next = now + 2000;
    }
    function refreshBubbles() {
        var next = [], roots = state.hudRoots || [], lost = false, candidates = [];
        for (var h = 0; h < 2; h++) {
            if (!inside(roots[h], ROOT)) { if (roots[h]) lost = true; roots[h] = null; continue; }
            candidates.push({ root: roots[h], team: h + 2 });
        }
        state.extraHudRoots = state.extraHudRoots.filter(function (entry) { return inside(entry.root, ROOT); });
        candidates = candidates.concat(state.extraHudRoots);
        for (var h = 0; h < candidates.length; h++) {
            var root = candidates[h].root, team = candidates[h].team;
            if (explicitlyHidden(root)) continue;
            // Messages is a direct child in both verified native layouts. Never traverse its
            // expanding message history just to locate the container every 200 milliseconds.
            var messages = null;
            for (var c = 0, n = Math.min(count(root), 16); c < n; c++) {
                var candidate = child(root, c);
                try { if (valid(candidate) && candidate.id === 'Messages') { messages = candidate; break; } } catch (_) {}
            }
            if (!valid(messages)) continue;
            var previous = root.__dltBoundSession === state.session ? root.__dltBoundMessages : null;
            if (previous !== messages) { state.metrics.hudRebinds++; audit('hud-rebound', null, null, null, team); }
            root.__dltBoundSession = state.session; root.__dltBoundMessages = messages;
            if (!next.some(function (entry) { return entry.panel === messages; })) next.push({ root: root, panel: messages, team: team });
        }
        state.hudRoots = roots; state.hud = next; state.metrics.hudContainers = next.length;
        if (lost) state.nextDiscovery = Math.min(state.nextDiscovery, Date.now());
    }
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
    function heroLabel(raw) {
        if (typeof raw !== 'string' && typeof raw !== 'number') return null;
        var value = String(raw === undefined || raw === null ? '' : raw).toLowerCase().trim().replace(/^#/, '').replace(/:n$/, '');
        if (!value || value.length > 240) return null;
        var entry = Object.prototype.hasOwnProperty.call(heroLabels, value) ? heroLabels[value] : null; if (entry) return entry;
        var basename = value.replace(/\\/g, '/').split('/').pop().replace(/\.(vtex_c|vtex|png|psd|svg)$/, '').replace(/_(png|psd|svg)$/, '');
        return Object.prototype.hasOwnProperty.call(heroLabels, basename) ? heroLabels[basename] : null;
    }
    function nativeMessageId(row) {
        // The current native history and top-bar builders both set this UInt32 attribute.
        // It is local display metadata; never send it to a translation provider or log it.
        var value = null;
        try { if (row.GetAttributeUInt32) value = row.GetAttributeUInt32('chat_message_id', 4294967295); } catch (_) {}
        if (value === null || value === undefined || value === 4294967295) {
            try { if (row.GetAttributeInt) value = row.GetAttributeInt('chat_message_id', -1); } catch (_) {}
        }
        if (typeof value !== 'number' || value < 0 || value >= 4294967295 || value !== Math.floor(value)) return '';
        return String(value);
    }
    function currentMatchIdentity() {
        try {
            if (typeof Game === 'undefined' || typeof Game.GetMatchID !== 'function') return '';
            var raw = Game.GetMatchID();
            if (typeof raw !== 'string' && (typeof raw !== 'number' || raw < 0 || raw > 9007199254740991 || raw !== Math.floor(raw))) return '';
            var id = String(raw);
            return /^(0|[1-9][0-9]{0,19})$/.test(id) &&
                (id.length < 20 || id <= '18446744073709551615') ? id : '';
        } catch (_) { return ''; }
    }
    function nativeRosterHero(player) {
        // QOL layouts may keep the hero label hidden. No account data is needed here.
        var hero = heroLabel(text(classes(player, 'HeroName')[0])) || heroLabel(text(classes(player, 'HeroNameHidden')[0]));
        if (hero) return hero;
        try {
            var badge = find(player, 'HeroBadge');
            return valid(badge) ? heroLabel(badge.heroid) : null;
        } catch (_) { return null; }
    }
    function refreshHeroRoster() {
        var now = Date.now();
        if (now < state.nextHeroRoster) return state.heroRoster;
        state.nextHeroRoster = now + 1000;
        var next = [], ids = ['TeamFriendly', 'TeamEnemy'];
        if (!inside(state.heroTeams[0], ROOT) || !inside(state.heroTeams[1], ROOT)) {
            // Team panels are siblings of the cached native chat roots, inside
            // TeamsContainer. Do not traverse the full game root when they are absent.
            var parents = [ROOT], roots = state.hudRoots || [];
            for (var h = 0; h < roots.length && parents.length < 9; h++) {
                var parent = roots[h];
                for (var depth = 0; depth < 4 && valid(parent); depth++) {
                    try { parent = parent.GetParent(); } catch (_) { break; }
                    if (valid(parent) && parents.indexOf(parent) < 0) parents.push(parent);
                }
            }
            for (var p = 0; p < parents.length; p++) for (var c = 0, total = Math.min(32, count(parents[p])); c < total; c++) {
                var item = child(parents[p], c), id = '';
                try { id = item.id; } catch (_) {}
                if (id === 'TeamFriendly') state.heroTeams[0] = item;
                else if (id === 'TeamEnemy') state.heroTeams[1] = item;
                else if (id === 'TeamsContainer') for (var t = 0, teams = Math.min(12, count(item)); t < teams; t++) {
                    var teamPanel = child(item, t), teamId = '';
                    try { teamId = teamPanel.id; } catch (_) {}
                    if (teamId === 'TeamFriendly') state.heroTeams[0] = teamPanel;
                    else if (teamId === 'TeamEnemy') state.heroTeams[1] = teamPanel;
                }
            }
        }
        for (var t = 0; t < ids.length; t++) {
            var panel = state.heroTeams[t];
            if (!inside(panel, ROOT)) continue;
            var team = has(panel, 'team1') ? 2 : has(panel, 'team2') ? 3 : 0;
            if (!team) continue;
            var players = find(panel, 'PlayersContainer');
            for (var i = 0, n = Math.min(12, count(players)); i < n; i++) {
                var player = child(players, i);
                var hero = nativeRosterHero(player);
                var account = normalized(text(classes(player, 'PlayerName')[0]) || text(classes(player, 'AlwaysPlayerName')[0])).slice(0, 100);
                if (!hero && !account) continue;
                next.push({ name: hero ? hero.name : '', legacy: hero ? hero.legacy || hero.name : '', account: account,
                    team: team, index: i + 1, local: has(player, 'LocalPlayer') });
            }
        }
        // Never retain the previous roster after labels/panels disappear during a transition.
        state.heroRoster = next;
        var resolved = next.filter(function (entry) { return !!entry.name; }).length;
        if (state.heroRosterCount !== resolved) { state.heroRosterCount = resolved; audit('hero-roster', null, null, null, resolved); }
        return next;
    }
    function uniqueRosterChild(parent, id, type) {
        var result = null, total = count(parent);
        if (total > 48) return null;
        for (var i = 0; i < total; i++) {
            var panel = child(parent, i);
            if (!valid(panel) || panel.id !== id) continue;
            if (result || (type && panel.paneltype !== type)) return null;
            result = panel;
        }
        return result;
    }
    function correctionHeroName(value) {
        var key = String(value).trim().toLowerCase().replace(/^#/, '').replace(/:n$/, '');
        var hero = Object.prototype.hasOwnProperty.call(heroLabels, key) ? heroLabels[key] : null;
        return hero && hero.english || '';
    }
    function sampleRosterBar(bar, scene) {
        var parts = [], names = [], messages = [], current = true;
        function claim(panel) {
            if (!valid(panel)) { current = false; return; }
            var parent = panel.GetParent();
            if (!panel.__dltRosterOrigin) panel.__dltRosterOrigin = { token: scene.token, parent: parent };
            var origin = panel.__dltRosterOrigin;
            if (origin.token !== scene.token || origin.parent !== parent) current = false;
            parts.push(panel);
        }
        claim(bar);
        var teams = uniqueRosterChild(bar, 'TeamsContainer');
        claim(teams);
        if (count(teams) !== 2) current = false;
        var teamIds = ['TeamFriendly', 'TeamEnemy'];
        for (var t = 0; t < 2; t++) {
            var team = uniqueRosterChild(teams, teamIds[t], 'CitadelHudTopBarTeam');
            var contents = uniqueRosterChild(team, 'PlayerContents', 'Panel');
            var players = uniqueRosterChild(contents, 'PlayersContainer', 'Panel');
            claim(team); claim(contents); claim(players);
            var slots = count(players);
            if (slots !== 6) current = false;
            for (var j = 0; j < Math.min(slots, 12); j++) {
                var player = child(players, j);
                claim(player);
                if (!valid(player) || player.paneltype !== 'CitadelHudTopBarPlayer') { current = false; continue; }
                var name = '', namePanels = classes(player, 'HeroName'), hidden = classes(player, 'HeroNameHidden');
                if (namePanels.length > 1 || hidden.length > 1) current = false;
                var badge = find(player, 'HeroBadge'), readings = namePanels.concat(hidden);
                if (valid(badge)) {
                    claim(badge);
                    var badgeId = badge.heroid;
                    if (badge.paneltype !== 'CitadelHeroBadge') current = false;
                    if (badgeId !== undefined && badgeId !== null && badgeId !== '') {
                        if (/^[1-9][0-9]{0,9}$/.test(String(badgeId))) name = correctionHeroName(badgeId);
                        if (!name) current = false;
                    }
                }
                for (var k = 0; k < Math.min(readings.length, 2); k++) {
                    var label = readings[k];
                    claim(label);
                    var labelName = correctionHeroName(text(label));
                    if (!inside(label, player) || label.paneltype !== 'Label' || !labelName || (name && name !== labelName)) current = false;
                    name = labelName;
                }
                if (!name || names.indexOf(name) >= 0) current = false;
                names.push(name);
            }
        }
        // The exported native layout binds the two HUD chat panels to the same bar.
        var teamChats = [find(bar, 'Team1Chat'), find(bar, 'Team2Chat')];
        var chatParent = valid(teamChats[0]) ? teamChats[0].GetParent() : null;
        claim(chatParent);
        if (!valid(chatParent) || chatParent.GetParent() !== bar ||
            teamChats[0] !== uniqueRosterChild(chatParent, 'Team1Chat', 'CitadelHudTopBarChat') ||
            teamChats[1] !== uniqueRosterChild(chatParent, 'Team2Chat', 'CitadelHudTopBarChat')) current = false;
        for (var c = 0; c < teamChats.length; c++) {
            var hud = teamChats[c], rows = uniqueRosterChild(hud, 'Messages');
            claim(hud); claim(rows); messages.push(rows);
        }
        return current && names.length === 12 ? { bar: bar, parts: parts, names: names, messages: messages } : null;
    }
    function sampleCorrectionHud(track) {
        var id = currentMatchIdentity(), scene = track.scene;
        if (!scene || id !== scene.id) {
            var newMatch = id && id !== '0', fresh = newMatch && !track.seen[id] && track.matches < 128;
            scene = track.scene = { id: id, token: {}, eligible: fresh && track.sawLobby };
            if (newMatch && fresh) { track.seen[id] = true; track.matches++; }
        }
        if (!id) track.sawLobby = false;
        if (rootOf(context) !== ROOT) return null;
        // The ordinary display lookup intentionally tolerates retained and alternate
        // roots. This bounded walk instead requires an unambiguous whole HUD branch.
        var stack = [ROOT], bars = [], visited = 0, deadline = Date.now() + 2;
        while (stack.length) {
            if (++visited > 256 || Date.now() >= deadline) { track.sawLobby = false; scene.eligible = false; return null; }
            var panel = stack.pop();
            if (!valid(panel)) continue;
            if (panel.paneltype === 'CitadelHudTopBar') { bars.push(panel); continue; }
            if (panel === context || ['ChatMessages', 'ChatLinesPanel', 'Messages', 'DltIncomingFeed', 'DltDisplayPreview'].indexOf(panel.id) >= 0) continue;
            var children = count(panel);
            if (children > 256 - visited - stack.length) { track.sawLobby = false; scene.eligible = false; return null; }
            for (var n = 0; n < children; n++) stack.push(child(panel, n));
        }
        if (id === '0') track.sawLobby = true;
        var evidence = null;
        // Claim even partial, hidden, and competing panels while they are mounted.
        for (var b = 0; b < bars.length; b++) {
            var candidate = sampleRosterBar(bars[b], scene);
            if (bars.length === 1) evidence = candidate;
        }
        if (!evidence || !scene.eligible || id !== state.matchIdentity) return null;
        for (var ancestor = evidence.bar; valid(ancestor); ancestor = ancestor.GetParent()) {
            if (ancestor.visible !== true || has(ancestor, 'gStreetBrawl') || has(ancestor, 'gPVE')) return null;
            if (ancestor === ROOT) break;
        }
        if (ancestor !== ROOT) return null;
        try { evidence.team = Players.GetTeam(Players.GetLocalPlayer()); } catch (_) { return null; }
        if (evidence.team !== 2 && evidence.team !== 3) return null;
        evidence.history = uniqueRosterChild(context, 'ChatMessages');
        if (!valid(evidence.history) || !inside(evidence.history, ROOT)) return null;
        evidence.session = state.session;
        evidence.scene = scene.token;
        return evidence;
    }
    function sameCorrectionHud(left, right) {
        return left && right && left.scene === right.scene && left.history === right.history && left.session === right.session && left.team === right.team &&
            left.parts.length === right.parts.length && left.parts.every(function (panel, i) { return panel === right.parts[i]; }) &&
            left.names.every(function (name, i) { return name === right.names[i]; });
    }
    function updateCorrectionHud(checkOnly) {
        var track = state.heroCorrection;
        if (!track || !state.heroRosterSupported) return null;
        var evidence = null;
        try { evidence = sampleCorrectionHud(track); } catch (_) { track.sawLobby = false; track.scene = null; }
        if (!sameCorrectionHud(evidence, track.last)) track.proof = null;
        if (!checkOnly && evidence && sameCorrectionHud(evidence, track.last) && !track.proof) {
            // Existing rows may belong to a previous HUD or a paused scan. Only
            // rows appearing after this stable snapshot can claim this lineup.
            var containers = [evidence.history].concat(evidence.messages);
            if (containers.some(function (panel) { return count(panel) > 128; })) return null;
            for (var i = 0; i < containers.length; i++) {
                for (var r = 0, total = count(containers[i]); r < total; r++) {
                    var row = child(containers[i], r);
                    if (valid(row) && !row.__dltRosterBirth) row.__dltRosterBirth = {};
                }
            }
            evidence.token = {};
            track.proof = evidence;
        }
        track.last = evidence;
        return track.proof;
    }
    function clearCorrectionProof() {
        state.heroRosterSupported = false;
        if (state.heroCorrection) state.heroCorrection.proof = state.heroCorrection.last = null;
    }
    function captureCorrectionToken() {
        var proof = state.heroCorrection && state.heroCorrection.proof;
        return state.heroRosterSupported && proof ? proof.token : null;
    }
    function correctionRowToken(row, kind) {
        var token = captureCorrectionToken();
        if (!token || kind === 'lobby') return null;
        try {
            var proof = state.heroCorrection.proof, parent = row.GetParent();
            if (kind === 'regular' ? parent !== proof.history : proof.messages.indexOf(parent) < 0) return null;
            if (!row.__dltRosterBirth) row.__dltRosterBirth = token;
            return row.__dltRosterBirth === token ? token : null;
        } catch (_) { return null; }
    }
    function correctionPacketRoster(payload) {
        var proof = updateCorrectionHud(true), now = Date.now();
        if (!proof) return null;
        function current(job) { return job && job.heroCorrectionToken === proof.token && now >= job.created && now - job.created <= 4500; }
        var textTasks = payload.messages.filter(function (message) { return !message.contextOnly; });
        if (!textTasks.every(function (m) {
            return (m.channel === 'team' || m.channel === 'all' || m.channel === 'hud') && current(state.recordsById[m.id]);
        }) ||
            !payload.outgoing.every(function (m) { return current(state.outgoingKnown[m.id]); })) return null;
        if (!textTasks.length && !payload.outgoing.length) return null;
        return proof.names.slice().sort();
    }
    function teammateSpeaking() {
        refreshHeroRoster(); // Reuse the existing bounded lookup for the top-bar panels.
        var localTeam = null, players = [];
        for (var t = 0; t < state.heroTeams.length; t++) {
            var team = state.heroTeams[t];
            if (!inside(team, ROOT) || team.paneltype !== 'CitadelHudTopBarTeam') continue;
            var container = find(team, 'PlayersContainer');
            var entries = [];
            for (var i = 0, n = Math.min(12, count(container)); i < n; i++) {
                var player = child(container, i);
                if (!valid(player) || player.paneltype !== 'CitadelHudTopBarPlayer') continue;
                entries.push(player);
                if (has(player, 'LocalPlayer')) {
                    if (localTeam !== null) return null;
                    localTeam = t;
                }
            }
            players[t] = entries;
        }
        if (localTeam === null) return null;
        return players[localTeam].some(function (p) {
            return !has(p, 'LocalPlayer') && (has(p, 'VoiceActive') || has(p, 'PartyVoiceActive'));
        });
    }
    function updateVoiceCaption(current, previous, retracted, retractedPrevious) {
        var now = Date.now();
        state.voiceCaptionDeadline = now + 1500;
        expireVoiceCards(now);
        if (retracted || retractedPrevious) {
            for (var index = state.voiceCards.length - 1; index >= 0; index--) {
                var card = state.voiceCards[index];
                if (card.captionId === retracted || card.captionId === retractedPrevious) removeVoiceCard(index);
            }
        }
        if ((!current && !previous) || !mountVoiceCaptions(now)) return;
        upsertVoiceCard(current, false, now);
        upsertVoiceCard(previous, true, now);
        updateVoiceCardEmphasis();
    }

    function mountVoiceCaptions(now) {
        if (valid(state.voiceCaptionPanel)) return true;
        if (now < (state.nextVoiceCaptionLoad || 0)) return false;
        state.nextVoiceCaptionLoad = now + 2000;
        var layer = null;
        try {
            if (valid(state.voiceCaptionLayer)) state.voiceCaptionLayer.DeleteAsync(0);
            layer = voiceElement('Panel', ROOT, 'DltVoiceCaptionLayer', 'DltVoiceCaptionLayer');
            feedStyle(layer, { ignoreParentFlow: 'true', width: '100%', height: '100%', zIndex: '180' });
            if (layer.BLoadLayout('file://{resources}/layout/dlt_voice_captions.xml', false, false) === false)
                throw new Error('Voice caption layout not loaded');
            state.voiceCaptionPanel = layer.FindChildTraverse('DltVoiceCaptions');
            if (!valid(state.voiceCaptionPanel)) throw new Error('Voice caption container missing');
            state.voiceCaptionLayer = layer;
            return true;
        } catch (_) {
            if (valid(layer)) { layer.visible = false; layer.DeleteAsync(0); }
            state.voiceCaptionPanel = null;
            audit('voice-caption-layout-failed');
            return false;
        }
    }

    function removeVoiceCard(index) {
        var row = state.voiceCards.splice(index, 1)[0];
        if (valid(row)) { row.visible = false; row.DeleteAsync(0); }
    }

    function clearVoiceCaptions() {
        while (state.voiceCards.length) removeVoiceCard(state.voiceCards.length - 1);
        state.voiceCaptionDeadline = 0;
        state.voiceBusyUntil = 0;
    }

    function updateVoiceCardEmphasis() {
        for (var i = 0; i < state.voiceCards.length; i++) {
            var row = state.voiceCards[i], older = i < state.voiceCards.length - 1;
            if (older && !has(row, 'DltVoiceCaptionOlder')) row.AddClass('DltVoiceCaptionOlder');
            if (!older && has(row, 'DltVoiceCaptionOlder')) row.RemoveClass('DltVoiceCaptionOlder');
        }
    }

    function expireVoiceCards(now) {
        if (state.voiceCaptionDeadline && now >= state.voiceCaptionDeadline) {
            clearVoiceCaptions();
            return;
        }
        var count = state.voiceCards.length;
        for (var i = count - 1; i >= 0; i--) {
            var row = state.voiceCards[i];
            if (!valid(row) || now >= row.expiresAt) removeVoiceCard(i);
        }
        if (count !== state.voiceCards.length) updateVoiceCardEmphasis();
    }

    function upsertVoiceCard(value, previous, now) {
        if (!value || !(value.id > 0) || !value.text || value.remainingMs <= 0) return;
        var cards = state.voiceCards, utterance = value.utterance || 0;
        var row = cards.filter(function (card) { return card.captionId === value.id; })[0];
        if (row && value.revision < row.revision) return;
        if (!row) {
            var index = 0;
            while (index < cards.length && (cards[index].utterance < utterance ||
                cards[index].utterance === utterance && cards[index].captionId < value.id)) index++;
            if (cards.length === 2) {
                if (index === 0) return;
                removeVoiceCard(0);
                index--;
            }
            row = makeVoiceRow('DltVoiceCaption' + value.id);
            row.captionId = value.id;
            row.utterance = utterance;
            if (cards[index]) state.voiceCaptionPanel.MoveChildBefore(row, cards[index]);
            cards.splice(index, 0, row);
        }
        if (typeof value.remainingMs === 'number') row.expiresAt = now + value.remainingMs;
        else if (!row.visible || row.revision !== value.revision) row.expiresAt = now + 7500;
        renderVoiceCaption(row, value, previous);
    }

    function voiceElement(type, parent, id, className) {
        var panel = $.CreatePanel(type, parent, id);
        panel.AddClass(className);
        panel.hittest = false;
        panel.hittestchildren = false;
        return panel;
    }

    function makeVoiceRow(id) {
        var row = voiceElement('Panel', state.voiceCaptionPanel, id + 'Row', 'DltVoiceCaptionRow');
        voiceElement('Panel', row, '', 'DltVoiceCaptionAccent');
        var meta = voiceElement('Panel', row, '', 'DltVoiceCaptionMeta');
        var badge = voiceElement('Panel', meta, '', 'DltVoiceCaptionBadge');
        voiceElement('Panel', badge, '', 'DltVoiceCaptionMic');
        row.language = voiceElement('Label', badge, id + 'Language', 'DltVoiceCaptionLanguage');
        row.chip = voiceElement('Label', meta, id + 'Chip', 'DltVoiceCaptionChip');
        var body = voiceElement('Panel', row, '', 'DltVoiceCaptionBody');
        row.main = voiceElement('Label', body, id, 'DltVoiceCaptionText');
        row.original = voiceElement('Label', body, id + 'Original', 'DltVoiceCaptionOriginal');
        row.original.html = false;
        row.visible = false;
        return row;
    }

    function voiceMarkup(text, terms, cursor) {
        function escape(value) {
            return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
                .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
        }
        var tokens = Array.isArray(terms) ? terms.slice(0, 16).filter(function (term) {
            return typeof term === 'string' && term.length >= 2 && term.length <= 60;
        }).sort(function (a, b) { return b.length - a.length; }) : [];
        var result = '', index = 0;
        if (tokens.length) {
            var pattern = new RegExp(tokens.map(function (term) {
                return term.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
            }).join('|'), 'gi');
            var match;
            while ((match = pattern.exec(text))) {
                var start = match.index, end = start + match[0].length;
                var word = /[A-Za-z0-9_\u0400-\u052F]/;
                if ((word.test(text[start]) && word.test(text.charAt(start - 1))) ||
                    (word.test(text[end - 1]) && word.test(text.charAt(end)))) {
                    pattern.lastIndex = start + 1;
                    continue;
                }
                result += escape(text.slice(index, start)) + '<font color="#E2B566">' + escape(match[0]) + '</font>';
                index = end;
            }
        }
        result += escape(text.slice(index));
        if (cursor) result += '<font color="#4E9A6F">▌</font>';
        return result;
    }

    function renderVoiceCaption(row, value, previous) {
        var translated = value.translation && (value.direct || value.translation !== value.text);
        var phase = value.translationPhase === 'streaming' ? 'live'
            : value.translationPhase === 'fast' ? 'fast'
            : value.final && value.translationPhase === 'waiting' ? 'waiting'
            : value.final ? 'done' : 'live';
        if (row.phase !== phase) {
            if (row.phase) row.RemoveClass('DltVoiceCaption-' + row.phase);
            row.AddClass('DltVoiceCaption-' + phase);
            row.phase = phase;
        }
        if (row.revision !== value.revision || !row.visible) {
            row.revision = value.revision;
            row.language.text = /^[a-z]{2}(?:-[a-z]{2,4})?$/i.test(value.language || '')
                ? value.language.split('-')[0].toUpperCase() : '语音';
            row.chip.visible = phase === 'fast' || phase === 'waiting';
            row.chip.text = phase === 'fast' ? '快译' : '待译';
            row.main.html = true;
            row.main.text = voiceMarkup(translated ? value.translation : value.text, value.matchedTerms, phase === 'live');
            row.original.visible = !!translated && !value.direct;
            if (translated) row.original.text = value.text;
            row.visible = true;
        }
        if (!state.measureVoiceHud || !(value.utterance > 0)) return;
        var shown = state.voiceShown || (state.voiceShown = []);
        var receipt = shown.filter(function (item) { return item.utterance === value.utterance; })[0];
        var stages = 1 | (translated ? (previous ? 2 : 18) : 0) | (value.final ? 4 : 0) | (previous ? 8 : 0);
        if (!receipt) {
            receipt = { utterance: value.utterance, stages: 0 };
            shown.push(receipt);
            if (shown.length > 8) shown.shift();
        }
        if ((receipt.stages | stages) !== receipt.stages) {
            receipt.stages |= stages;
            state.forcePoll = true;
        }
    }
    var voiceDebugStages = {
        'voice-incompatible': '后台与游戏插件的构建不匹配', 'voice-disabled': '队友语音尚未启用或设备不可用',
        'voice-hud-wait': '等待游戏发言信号', 'voice-hud-idle': '等待队友发言',
        'voice-detected': '检测到队友发言', 'voice-stopped': '发言结束 · 等待切段', 'voice-loading': '正在加载识别模型',
        'voice-ready': '识别引擎已就绪', 'voice-capture-start': '正在采集队友音频', 'voice-audio': '已收到游戏音频',
        'voice-preview-start': '正在转写发言', 'voice-preview-ok': '已显示实时转写',
        'voice-queue-merged': '已合并连续音频', 'voice-queue-dropped': '队列已满 · 跳过旧片段',
        'voice-no-audio': '发言结束 · 音频为空或音量过低', 'voice-no-segment': '发言结束 · 未切出可识别的片段',
        'voice-segment': '音频已切段 · 等待识别', 'voice-asr-start': '正在识别队友语音', 'voice-asr-empty': '没有识别出文字',
        'voice-asr-discarded': '片段已跳过 · 麦克风任务优先', 'voice-asr-ok': '转写已完成',
        'voice-asr-expired': '片段已过期 · 识别或排队超时',
        'voice-transcript-only': '转写已完成 · 当前为仅转写', 'voice-same-language': '语种相同 · 显示原文',
        'voice-translate-start': '正在翻译', 'voice-translate-ok': '翻译已完成', 'voice-translate-empty': '翻译服务返回空结果',
        'voice-translate-error': '翻译失败 · 原文可见', 'voice-translate-canceled': '翻译已取消或超时',
        'voice-worker-error': '语音进程已退出 · 查看诊断日志', 'voice-control-error': '语音进程通信异常 · 查看诊断日志',
        'voice-engine-error': '语音模型加载失败', 'voice-capture-error': '游戏音频采集失败', 'voice-asr-error': '本地识别失败'
    };
    function updateVoiceDebug(value) {
        if (!value) {
            if (valid(state.voiceDebugLabel)) state.voiceDebugLabel.visible = false;
            return;
        }
        if (!valid(state.voiceDebugLabel)) {
            var panel = state.voiceDebugLabel = $.CreatePanel('Label', ROOT, 'DltVoiceDebug');
            panel.hittest = false;
            panel.html = false;
            feedStyle(panel, {horizontalAlign: 'left', verticalAlign: 'top', marginTop: '175px', marginLeft: '24px',
                maxWidth: '390px', width: 'fit-children', padding: '8px 13px', fontSize: '17px', color: '#f8efe0',
                border: '1px solid #527361', borderRadius: '4px', zIndex: '175'});
        }
        var label = state.voiceDebugLabel;
        var devices = { cuda: 'CUDA', vulkan: 'Vulkan', cpu: 'CPU' };
        var device = devices[value.device];
        if (device && value.executionBackend && value.executionBackend !== value.device && devices[value.executionBackend])
            device += ' → 实际 ' + devices[value.executionBackend];
        var details = [device, value.model];
        if (typeof value.audioMs === 'number') details.push((value.audioMs / 1000).toFixed(2) + ' 秒音频');
        if (typeof value.elapsedMs === 'number') details.push(Math.round(value.elapsedMs) + ' ms');
        if (typeof value.levelDb === 'number') details.push(Math.round(value.levelDb) + ' dBFS');
        var speaking = value.speaking && value.stage !== 'voice-detected' ? ' · 队友正在发言' : '';
        updateLabel(label, '语音测试' + speaking + '\n' + (voiceDebugStages[value.stage] || '等待语音状态') +
            '\n' + details.filter(function (item) { return !!item; }).join(' · '));
        label.style.backgroundColor = /(?:error|incompatible)$/.test(value.stage) ? '#552c26f5' : value.speaking ? '#1d472df5' : '#192822e8';
        label.visible = true;
        state.voiceDebugDeadline = Date.now() + 2800;
    }
    function showDictation(value, results) {
        var wasEnabled = state.dictationEnabled;
        state.dictationEnabled = !!(value && value.enabled);
        state.dictationCanSend = !!(value && value.canSend);
        state.dictationReplyAt = Date.now();
        if (state.dictationEnabled && !wasEnabled) state.nextHeartbeat = 0;
        var failed = (results || []).filter(function (job) { return job.isVoice && job.state === 'failed'; }).pop();
        if (failed && failed.id !== state.dictationFailureId) {
            state.dictationFailureId = failed.id;
            state.dictationFailure = failed.error || '语音消息未发送，原文已保留';
            state.dictationFailureUntil = Date.now() + 4000;
        }
        var content = '';
        if (value && value.id) {
            var states = { starting: '正在开启麦克风', recording: '录音中', finishing: '正在识别尾音', review: '录音已结束' };
            content = (states[value.state] || '语音输入') + ' · ' + (value.channel === 'all' ? '全体' : '队伍');
            if (value.error) content += '\n' + value.error;
            if (value.state === 'recording') content += ' · ' + value.elapsed + ' 秒';
            if (value.text) content += '\n' + value.text;
            if (value.state === 'recording' || value.state === 'review') {
                content += '\n' + value.originalKey + ' 发原文';
                if (value.translateKey) content += '  ·  ' + value.translateKey + ' 翻译发送';
                content += '  ·  Esc 取消';
            }
        } else if (value) content = value.error || (Date.now() < state.dictationFailureUntil ? state.dictationFailure : '');
        if (!content) {
            if (valid(state.dictationLabel)) state.dictationLabel.visible = false;
            return;
        }
        if (!valid(state.dictationLabel)) {
            state.dictationLabel = $.CreatePanel('Label', ROOT, 'DltVoiceInput');
            state.dictationLabel.hittest = false;
            state.dictationLabel.html = false;
            feedStyle(state.dictationLabel, {horizontalAlign: 'center', verticalAlign: 'bottom', marginBottom: '250px',
                maxWidth: '680px', padding: '9px 17px', fontSize: '19px', color: '#f8efe0', textAlign: 'center',
                borderRadius: '4px', zIndex: '180'});
        }
        state.dictationLabel.style.backgroundColor = value.channel === 'all' ? '#713721f5' : '#183448f5';
        updateLabel(state.dictationLabel, content);
        state.dictationLabel.visible = true;
    }
    function rosterHero(row, kind, team, sender) {
        if (kind === 'lobby') return null;
        var roster = refreshHeroRoster(), matches = [], index = 0;
        if (kind === 'hud') {
            // Native PlayerIndexN is 1 + the speaker's child index in its own team's
            // PlayersContainer. It is not a global player slot or a hero ID.
            for (var i = 1; i <= 12; i++) if (has(row, 'PlayerIndex' + i)) {
                if (index) return null;
                index = i;
            }
            if (index) {
                for (var i = 0; i < roster.length; i++) if (roster[i].team === team && roster[i].index === index) matches.push(roster[i]);
                return matches.length === 1 && matches[0].name ? matches[0] : null;
            }
        }
        var self = has(row, 'IsSelf') || classes(row, 'SenderLocalClient').length > 0;
        // No nickname-to-hero guessing. A history nickname must exactly match a single
        // actual roster entry and the row must have the native in-match sender marker.
        if (!self && (kind !== 'regular' || !sender || !classes(row, 'SenderHeroImage').length)) return null;
        for (var i = 0; i < roster.length; i++) if (self ? roster[i].local : roster[i].account === normalized(sender)) matches.push(roster[i]);
        return matches.length === 1 && matches[0].name ? matches[0] : null;
    }
    function readHeroIdentity(row, contents, original, kind, team, sender, nativeId) {
        var key = state.session + '\n' + nativeId + '\n' + original;
        if (row.__dltIdentityText === key && (row.__dltHeroIdentity || Date.now() < (row.__dltIdentityNext || 0))) return row.__dltHeroIdentity || null;
        row.__dltIdentityText = key; row.__dltIdentityNext = Date.now() + 1000;
        var result = rosterHero(row, kind, team, sender);
        // HeroImage belongs to the speaker; TargetHeroImage belongs to a ping target.
        // Older/custom layouts may expose a readable property; current CitadelHeroImage
        // only exports SetHeroID. It must not be the sole identity source.
        var image = find(contents, 'HeroImage') || find(row, 'HeroImage');
        if (!result && valid(image)) {
            var keys = ['heroname', 'heroid', 'heroID', 'hero_name', 'heroName'];
            for (var i = 0; i < keys.length && !result; i++) { try { result = heroLabel(image[keys[i]]); } catch (_) {} }
            if (!result && image.GetAttributeString) for (var i = 0; i < keys.length && !result; i++) { try { result = heroLabel(image.GetAttributeString(keys[i], '')); } catch (_) {} }
            if (!result && image.GetAttributeInt) { try { result = heroLabel(image.GetAttributeInt('heroid', -1)); } catch (_) {} }
            if (!result && image.GetImage) { try { result = heroLabel(image.GetImage()); } catch (_) {} }
        }
        row.__dltHeroIdentity = result; return result;
    }
    function updateIdentity(record, identity, sender) {
        var old = (record.hero || '') + '|' + (record.displaySender || '');
        if (identity && !record.hero) {
            record.hero = identity.name; record.legacyHero = identity.legacy || identity.name;
            audit('hero-resolved', record.id);
        }
        if (sender || (identity && identity.account)) record.displaySender = sender || identity.account;
        if (!record.hero && record.wantsTranslation !== false && state.config.incomingShowHeroName !== false && !record.heroMissingReported) { record.heroMissingReported = true; audit('hero-unavailable', record.id); }
        return old !== (record.hero || '') + '|' + (record.displaySender || '');
    }
    function identityText(record, options, unknown) {
        var o = options || appearance(), hero = o.showHeroName ? (o.chineseNameStyle === 'legacy' ? record.legacyHero || record.hero : record.hero) : '';
        if (!hero && o.showHeroName && unknown) hero = '未知角色';
        var account = o.showAccountName ? record.displaySender || record.sender || '' : '';
        if (hero && account) return o.heroNamePosition === 'after' ? account + '（' + hero + '）' : '（' + hero + '）' + account;
        return hero ? '（' + hero + '）' : account;
    }
    function nativeLabelText(record) {
        // Native chat already provides sender identity. Additional names and hero
        // preferences belong only to the independent feed's information row.
        return record.translation;
    }
    function showRecord(record) {
        return state.config.incomingShowOwnTranslations !== false || !(record.isSelf || record.role === 'self');
    }
    function hideOwnRecord(record, quiet) {
        for (var i = 0; i < record.views.length; i++) {
            var view = record.views[i], row = view.row;
            if (!valid(row) || row.__dltRecord !== record) continue;
            if (view.kind === 'hud') clearNativeHudLabel(row.__dltLabel);
            else if (valid(row.__dltLabel) && has(row.__dltLabel, 'DltTranslation')) {
                row.__dltLabel.text = ''; row.__dltLabel.visible = false;
                if (valid(row.__dltBox)) row.__dltBox.visible = false;
            }
        }
        // Keep an already active card's deadline. Never replay hidden backlog
        // when the user later re-enables the independent display.
        if (!state.feedSlots.some(function (slot) { return slot.record === record && slot.until > Date.now(); })) record.feedEnded = true;
        if (!record.ownHiddenReported) { record.ownHiddenReported = true; if (!quiet) audit('own-hidden', record.id); }
    }
    function syncOwnDisplay() {
        var enabled = state.config.incomingShowOwnTranslations !== false;
        if (enabled === state.showOwnDisplay) return;
        state.showOwnDisplay = enabled; audit('own-display', null, null, null, enabled ? 1 : 0);
        for (var i = 0; i < state.records.length; i++) {
            var record = state.records[i]; if (!(record.isSelf || record.role === 'self')) continue;
            if (enabled) { record.ownHiddenReported = false; queueRender(record); }
            else hideOwnRecord(record, true);
        }
    }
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
                feedStyle(label, { color: '#f0e5d0', width: '100%', height: 'fit-children', maxHeight: '70px', whiteSpace: 'normal' });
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
    function closeDisplayPreview() {
        if (valid(state.previewRoot) && state.previewRoot.__dltOwnedPreview && inside(state.previewRoot, ROOT)) { try { state.previewRoot.DeleteAsync(0); } catch (_) {} }
        state.previewRoot = null;
        if (state.preview) state.preview.active = false;
    }
    function acceptDisplayPreview(command) {
        if (!command || typeof command.epoch !== 'string' || command.epoch.length > 40 || typeof command.revision !== 'number') return;
        if (state.preview && state.preview.epoch === command.epoch && command.revision <= state.preview.revision) return;
        if (!command.active || !command.options) { closeDisplayPreview(); state.preview = { epoch: command.epoch, revision: command.revision, active: false }; return; }
        state.preview = { epoch: command.epoch, revision: command.revision, active: true,
            until: Date.now() + Math.max(0, Math.min(12000, Number(command.remainingMs) || 0)), options: appearance(command.options) };
        drawDisplayPreview();
    }
    function drawDisplayPreview() {
        var preview = state.preview; if (!preview || !preview.active) return;
        var root = state.previewRoot;
        if (!valid(root) || !inside(root, ROOT)) {
            root = state.previewRoot = $.CreatePanel('Panel', ROOT, 'DltDisplayPreview'); root.__dltOwnedPreview = true;
            root.hittest = false; root.hittestchildren = false; feedStyle(root, { width: '100%', height: '100%', zIndex: '300' });
            root.nativePanel = $.CreatePanel('Panel', root, 'DltPreviewNative'); root.nativePanel.hittest = false; root.nativePanel.hittestchildren = false;
            feedStyle(root.nativePanel, { flowChildren: 'down', horizontalAlign: 'center', verticalAlign: 'top', marginTop: '28px', width: 'fit-children' });
            root.nativeTitle = $.CreatePanel('Label', root.nativePanel, 'DltPreviewNativeTitle'); root.nativeTitle.html = false; root.nativeTitle.hittest = false;
            root.nativeTitle.text = 'wait for my ult';
            feedStyle(root.nativeTitle, { color: '#1c211d', fontSize: '15px', fontWeight: 'bold', padding: '5px 9px', backgroundColor: '#d9ffee', border: '1px solid #242722', borderRadius: '3px' });
            root.nativeText = $.CreatePanel('Label', root.nativePanel, 'DltPreviewNativeText'); root.nativeText.html = false; root.nativeText.hittest = false;
            root.nativeText.AddClass('DltNativeBubblePreview');
            root.feedPanel = $.CreatePanel('Panel', root, 'DltPreviewFeed'); root.feedPanel.hittest = false; root.feedPanel.hittestchildren = false;
            feedStyle(root.feedPanel, { flowChildren: 'down', height: 'fit-children', maxHeight: '600px' }); root.samples = [];
            for (var i = 0; i < 10; i++) {
                var card = $.CreatePanel('Panel', root.feedPanel, 'DltPreviewCard' + i); card.hittest = false; card.hittestchildren = false;
                feedStyle(card, { flowChildren: 'down', width: '100%', backgroundColor: '#191d1dec', borderLeft: '3px solid #b99860', padding: '7px 10px', marginBottom: '6px' });
                var title = $.CreatePanel('Label', card, 'DltPreviewTitle' + i), label = $.CreatePanel('Label', card, 'DltPreviewText' + i);
                title.html = label.html = false; title.hittest = label.hittest = false;
                feedStyle(title, { color: '#c7ae80', fontSize: '13px', width: '100%', textOverflow: 'ellipsis' });
                feedStyle(label, { color: '#f0e5d0', width: '100%', maxHeight: '70px', whiteSpace: 'normal' });
                root.samples.push({ panel: card, title: title, text: label });
            }
        }
        var options = preview.options;
        var sample = { hero: '劳什', legacyHero: '神鞭', sender: '测试玩家', displaySender: '测试玩家', channel: 'team', stage: 'quality' };
        root.nativePanel.visible = options.mode !== 'independent'; root.feedPanel.visible = options.mode !== 'native';
        root.nativeText.style.opacity = String(options.opacity / 100); root.nativeText.style.fontSize = options.fontSize + 'px';
        root.nativeText.text = '等我大招好了再一起推进。'; layoutFeed(root.feedPanel, options); layoutFeedDensity(root.samples, options);
        for (var i = 0; i < root.samples.length; i++) {
            var slot = root.samples[i]; slot.panel.visible = i < options.lines;
            slot.title.text = '显示测试 · ' + feedCaption(sample, options); slot.text.style.fontSize = options.fontSize + 'px';
            slot.text.text = i % 2 ? '先守住基地，等队友集合。' : '等我大招好了再一起推进，先别分散。';
        }
    }
    function maintainDisplayPreview() {
        if (!state.preview || !state.preview.active) return;
        if (Date.now() >= state.preview.until) { closeDisplayPreview(); return; }
        if (!valid(state.previewRoot)) drawDisplayPreview();
    }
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
    var pendingHistoryScroll = null;
    function revealLatestTranslation(row, label) {
        if (!inputOpen()) return;
        var history = state.chats.find(function (panel) { return valid(panel) && inside(row, panel); });
        if (!history) return;
        var tail = row;
        while (valid(tail.GetParent()) && tail.GetParent() !== history) tail = tail.GetParent();
        if (tail !== child(history, count(history) - 1)) return;
        var queued = pendingHistoryScroll;
        pendingHistoryScroll = { row: row, label: label, history: history, tail: tail, session: state.session };
        if (queued) return;
        $.Schedule(0.03, function () {
            var target = pendingHistoryScroll; pendingHistoryScroll = null;
            if (!target || target.session !== state.session || !inputOpen() ||
                !valid(target.label) || !valid(target.history) || !inside(target.label, target.row) ||
                child(target.history, count(target.history) - 1) !== target.tail) return;
            try {
                if (typeof target.label.ScrollParentToMakePanelFit === 'function') target.label.ScrollParentToMakePanelFit(0, true);
                else if (typeof target.history.ScrollToBottom === 'function') target.history.ScrollToBottom();
            } catch (_) {}
        });
    }
    function renderOne(record) {
        record.renderQueued = false;
        if (!state.config.enabled) return;
        if (!showRecord(record)) { hideOwnRecord(record); return; }
        var value = record.translation; if (!value) return;
        if (independentDisplay()) renderFeed(record);
        for (var i = 0; i < record.views.length; i++) {
            var view = record.views[i], row = view.row;
            if (view.kind === 'hud' && !nativeDisplay()) continue;
            if (view.kind === 'hud') {
                var reason = nativeDisplayState(view, record);
                if (reason === 'panel-gone' || reason === 'native-expired' || reason === 'message-changed') {
                    if (view.displayState !== reason) {
                        view.displayState = reason;
                        if (reason !== 'message-changed') { state.metrics.hudExpiredResults++; state.metrics[reason === 'native-expired' ? 'hudNativeExpired' : 'hudPanelGone']++; }
                        audit('hud-retired', record.id, null, reason);
                    }
                    record.hudRetryUntil = 0; continue;
                }
                if (reason) { waitForHud(record, view, reason); continue; }
            }
            if (!valid(row) || row.__dltFingerprint !== view.fingerprint || row.__dltRecord !== record || row.__dltSession !== state.session) continue;
            if (rowText(row, view.kind, find(row, 'MessageContents')) !== record.original) continue;
            var host;
            if (view.kind === 'hud') host = hudSource(row).host;
            else if (view.kind === 'lobby') {
                // Keep every engine-owned child under its original parent and in its original order.
                row.AddClass('DltLobbyTranslationRow');
                host = row;
            } else host = classes(row, 'MessageBody')[0] || row;
            if (!valid(host)) continue;
            if (view.kind === 'hud') { updateNativeHudLabel(record, view, host); continue; }
            var box = row.__dltBox, label = row.__dltLabel;
            if (!valid(box) || !inside(box, host) || !valid(label) || !inside(label, box)) {
                // Retired native contents can remain valid descendants of the message. Clear
                // only our obsolete label and container before creating one under the current contents.
                if (valid(label)) { label.text = ''; label.visible = false; }
                if (valid(box)) box.visible = false;
                box = $.CreatePanel('Panel', host, 'DltTranslationBox');
                box.AddClass('DltTranslationBox');
                box.hittest = false; box.hittestchildren = false; row.__dltBox = box;
                label = $.CreatePanel('Label', box, 'DltTranslation');
                label.AddClass('DltTranslation');
                label.html = false; label.hittest = false; row.__dltLabel = label;
                // Visuals live in CSS so history and HUD share the game palette.
            }
            var translated = nativeLabelText(record);
            var layoutChanged = text(label) !== translated || label.visible === false || box.visible === false;
            updateLabel(label, translated); label.visible = true; label.style.opacity = '1';
            box.visible = true; box.style.opacity = String(appearance().opacity / 100);
            if (layoutChanged && !record.historyWritten) {
                record.historyWritten = true;
                audit('chat-written', record.id, record.channel || 'unknown', null, null, null, null, Math.max(0, Date.now() - record.created));
            }
            if (layoutChanged && view.kind === 'regular') revealLatestTranslation(row, box);
        }
        state.metrics.rendered++;
    }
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
    // Six five-second buckets. Only the newest one changes during a tick.
    // Recombine the closed buckets when the slot changes, keeping the packet
    // snapshot at the last completed tick even if a stage crosses a boundary.
    var closedPerformance = null;
    function emptyPerformance() {
        return { discoveryMaxMs: 0, readMaxMs: 0, renderMaxMs: 0, bridgeMaxMs: 0,
            windowMaxMs: 0, windowSamples: 0, slowCallbacks: 0, deferredWork: 0 };
    }
    function combinePerformance(out, a, b) {
        out.discoveryMaxMs = Math.max(a.discoveryMaxMs, b.discoveryMaxMs);
        out.readMaxMs = Math.max(a.readMaxMs, b.readMaxMs);
        out.renderMaxMs = Math.max(a.renderMaxMs, b.renderMaxMs);
        out.bridgeMaxMs = Math.max(a.bridgeMaxMs, b.bridgeMaxMs);
        out.windowMaxMs = Math.max(a.windowMaxMs, b.windowMaxMs);
        out.windowSamples = a.windowSamples + b.windowSamples;
        out.slowCallbacks = a.slowCallbacks + b.slowCallbacks;
        out.deferredWork = a.deferredWork + b.deferredWork;
    }
    function performanceBucket() {
        var slot = Math.floor(Date.now() / 5000), buckets = state.performanceBuckets;
        var last = buckets[buckets.length - 1];
        if (last && last.slot === slot) return last;
        // A wall-clock correction must not keep samples from a future slot.
        if (last && last.slot > slot) buckets.length = 0;
        while (buckets.length && buckets[0].slot < slot - 5) buckets.shift();
        closedPerformance = emptyPerformance();
        for (var i = 0; i < buckets.length; i++)
            combinePerformance(closedPerformance, closedPerformance, buckets[i]);
        var bucket = emptyPerformance();
        bucket.slot = slot;
        buckets.push(bucket);
        return bucket;
    }
    function measureStage(name, fn) {
        var at = Date.now();
        try { return fn(); } finally { var bucket = performanceBucket(); bucket[name] = Math.max(bucket[name], Date.now() - at); }
    }
    function finishPerformance(elapsed) {
        var bucket = performanceBucket(); bucket.windowMaxMs = Math.max(bucket.windowMaxMs, elapsed); bucket.windowSamples++;
        if (elapsed >= 8) bucket.slowCallbacks++;
        if (!state.metrics.performance) state.metrics.performance = emptyPerformance();
        combinePerformance(state.metrics.performance, closedPerformance, bucket);
    }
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
    armTick(0.3);
}());
