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
