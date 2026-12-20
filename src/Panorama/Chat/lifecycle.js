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

