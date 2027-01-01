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
