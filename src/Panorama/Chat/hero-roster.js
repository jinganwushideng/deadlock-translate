function heroLabel(raw) {
    if (typeof raw !== 'string' && typeof raw !== 'number') return null;
    var value = String(raw === undefined || raw === null ? '' : raw).toLowerCase().trim().replace(/^#/, '').replace(/:n$/, '');
    if (!value || value.length > 240) return null;
    var entry = Object.prototype.hasOwnProperty.call(heroLabels, value) ? heroLabels[value] : null; if (entry) return entry;
    var basename = value.replace(/\\/g, '/').split('/').pop().replace(/\.(vtex_c|vtex|png|psd|svg)$/, '').replace(/_(png|psd|svg)$/, '');
    return Object.prototype.hasOwnProperty.call(heroLabels, basename) ? heroLabels[basename] : null;
}
function nativeMessageId(row) {
    // The current native history and top-bar builders both set this UInt32 attribute.
    // It is local display metadata; never send it to a translation provider or log it.
    var value = null;
    try { if (row.GetAttributeUInt32) value = row.GetAttributeUInt32('chat_message_id', 4294967295); } catch (_) {}
    if (value === null || value === undefined || value === 4294967295) {
        try { if (row.GetAttributeInt) value = row.GetAttributeInt('chat_message_id', -1); } catch (_) {}
    }
    if (typeof value !== 'number' || value < 0 || value >= 4294967295 || value !== Math.floor(value)) return '';
    return String(value);
}
function currentMatchIdentity() {
    try {
        if (typeof Game === 'undefined' || typeof Game.GetMatchID !== 'function') return '';
        var raw = Game.GetMatchID();
        if (typeof raw !== 'string' && (typeof raw !== 'number' || raw < 0 || raw > 9007199254740991 || raw !== Math.floor(raw))) return '';
        var id = String(raw);
        return /^(0|[1-9][0-9]{0,19})$/.test(id) &&
            (id.length < 20 || id <= '18446744073709551615') ? id : '';
    } catch (_) { return ''; }
}
function nativeRosterHero(player) {
    // QOL layouts may keep the hero label hidden. No account data is needed here.
    var hero = heroLabel(text(classes(player, 'HeroName')[0])) || heroLabel(text(classes(player, 'HeroNameHidden')[0]));
    if (hero) return hero;
    try {
        var badge = find(player, 'HeroBadge');
        return valid(badge) ? heroLabel(badge.heroid) : null;
    } catch (_) { return null; }
}
function refreshHeroRoster() {
    var now = Date.now();
    if (now < state.nextHeroRoster) return state.heroRoster;
    state.nextHeroRoster = now + 1000;
    var next = [], ids = ['TeamFriendly', 'TeamEnemy'];
    if (!inside(state.heroTeams[0], ROOT) || !inside(state.heroTeams[1], ROOT)) {
        // Team panels are siblings of the cached native chat roots, inside
        // TeamsContainer. Do not traverse the full game root when they are absent.
        var parents = [ROOT], roots = state.hudRoots || [];
        for (var h = 0; h < roots.length && parents.length < 9; h++) {
            var parent = roots[h];
            for (var depth = 0; depth < 4 && valid(parent); depth++) {
                try { parent = parent.GetParent(); } catch (_) { break; }
                if (valid(parent) && parents.indexOf(parent) < 0) parents.push(parent);
            }
        }
        for (var p = 0; p < parents.length; p++) for (var c = 0, total = Math.min(32, count(parents[p])); c < total; c++) {
            var item = child(parents[p], c), id = '';
            try { id = item.id; } catch (_) {}
            if (id === 'TeamFriendly') state.heroTeams[0] = item;
            else if (id === 'TeamEnemy') state.heroTeams[1] = item;
            else if (id === 'TeamsContainer') for (var t = 0, teams = Math.min(12, count(item)); t < teams; t++) {
                var teamPanel = child(item, t), teamId = '';
                try { teamId = teamPanel.id; } catch (_) {}
                if (teamId === 'TeamFriendly') state.heroTeams[0] = teamPanel;
                else if (teamId === 'TeamEnemy') state.heroTeams[1] = teamPanel;
            }
        }
    }
    for (var t = 0; t < ids.length; t++) {
        var panel = state.heroTeams[t];
        if (!inside(panel, ROOT)) continue;
        var team = has(panel, 'team1') ? 2 : has(panel, 'team2') ? 3 : 0;
        if (!team) continue;
        var players = find(panel, 'PlayersContainer');
        for (var i = 0, n = Math.min(12, count(players)); i < n; i++) {
            var player = child(players, i);
            var hero = nativeRosterHero(player);
            var account = normalized(text(classes(player, 'PlayerName')[0]) || text(classes(player, 'AlwaysPlayerName')[0])).slice(0, 100);
            if (!hero && !account) continue;
            next.push({ name: hero ? hero.name : '', legacy: hero ? hero.legacy || hero.name : '', account: account,
                team: team, index: i + 1, local: has(player, 'LocalPlayer') });
        }
    }
    // Never retain the previous roster after labels/panels disappear during a transition.
    state.heroRoster = next;
    var resolved = next.filter(function (entry) { return !!entry.name; }).length;
    if (state.heroRosterCount !== resolved) { state.heroRosterCount = resolved; audit('hero-roster', null, null, null, resolved); }
    return next;
}
