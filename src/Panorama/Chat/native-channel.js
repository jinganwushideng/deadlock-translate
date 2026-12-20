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
