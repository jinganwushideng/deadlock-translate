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
