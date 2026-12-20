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

