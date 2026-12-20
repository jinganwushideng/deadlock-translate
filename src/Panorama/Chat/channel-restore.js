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
        var selected = null;
        for (var n = state.drafts.length - 1; n >= 0; n--) {
            if (state.drafts[n].at <= event.at) { selected = state.drafts[n]; break; }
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
