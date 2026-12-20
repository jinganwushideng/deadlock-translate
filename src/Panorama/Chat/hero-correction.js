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
