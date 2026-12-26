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
