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
