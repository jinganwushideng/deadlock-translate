function scanContainer(container, kind, team, limit) {
    var n = count(container), tail = Math.min(n,limit), older = n - limit;
    var tailState = container && container.__dltTailState;
    var tailChanged = !tailState || tailState.count !== n;
    if (tailChanged) tailState = { count: n, cursor: 0 };
    var canOlder = older > 0 && (kind === 'hud' || inputOpen());
    var olderFirst = canOlder && !!container.__dltOlderTurn;
    if (canOlder) container.__dltOlderTurn = !olderFirst;
    // Split the row allowance and alternate which range goes first. Otherwise
    // a permanent 24-row tail consumes all 24 slots and old rows never run;
    // a slow first native lookup must not starve one range forever either.
    var quota = canOlder ? Math.max(1,Math.floor((state.readBudget ? state.readBudget.left : limit*2)/2)) : tail;
    if (tailChanged) tailState.cursor = Math.max(0,tail-Math.min(tail,canOlder ? quota : tail));
    for (var phase = 0; phase < (canOlder ? 2 : 1); phase++) {
        var oldRange = canOlder && (phase === 0 ? olderFirst : !olderFirst);
        var size = oldRange ? older : tail;
        var cursor = oldRange ? container.__dltScanCursor || 0 : tailState.cursor;
        if (cursor >= size) cursor = 0;
        var wanted = Math.min(size,canOlder ? quota : tail), read = 0;
        for (; read < wanted; read++) {
            if (state.readBudget && (state.readBudget.left <= 0 || Date.now() >= state.readBudget.until)) { performanceBucket().deferredWork++; break; }
            if (state.readBudget) state.readBudget.left--;
            var index = oldRange ? (cursor+read)%size : n-tail+(cursor+read)%size;
            try { observe(child(container,index),kind,team); } catch (_) { state.metrics.errors++; }
        }
        if (oldRange) container.__dltScanCursor = size ? (cursor+read)%size : 0;
        else tailState.cursor = size ? (cursor+read)%size : 0;
    }
    if (container) container.__dltTailState = tailState;
}
function scanChat() {
    // All history owners share one row/deadline budget. Include the legacy
    // lobby in the rotation so a busy regular tail cannot consume its turn.
    var regular = state.chats.length, total = regular + (valid(state.lobby) ? 1 : 0);
    if (!total) return;
    var start = (state.chatScanCursor || 0) % total;
    for (var i = 0; i < total; i++) {
        var index = (start+i) % total;
        scanContainer(index < regular ? state.chats[index] : state.lobby, index < regular ? 'regular' : 'lobby', 0, 24);
    }
    state.chatScanCursor = (start+1) % total;
}
function discoveryFind(id) {
    var panel = state.discoveryIndex[id];
    return inside(panel, ROOT) ? panel : null;
}
function stepDiscovery() {
    // Native roots are frequently appended at a scene transition. Probe only
    // the first/last few direct children before continuing the bounded walk.
    function remember(panel) {
        if (!valid(panel)) return;
        var id = String(panel.id || '');
        if (['Chat', 'ChatMessages', 'ChatLinesPanel', 'Team1Chat', 'Team2Chat', 'SubOptions', 'TeamFriendly', 'TeamEnemy'].indexOf(id) >= 0) state.discoveryIndex[id] = panel;
    }
    var rootCount = count(ROOT);
    for (var edge = 0; edge < Math.min(16, rootCount); edge++) {
        remember(child(ROOT, edge));
        if (rootCount - 1 - edge >= 16) remember(child(ROOT, rootCount - 1 - edge));
    }
    var walk = state.discoveryWalk;
    if (!walk) walk = state.discoveryWalk = { stack: [{ panel: ROOT, index: -1 }], visited: 0 };
    var started = Date.now(), work = 0;
    while (walk.stack.length && work < 64 && Date.now() - started < 2) {
        var frame = walk.stack[walk.stack.length - 1], panel = frame.panel;
        work++;
        if (!valid(panel)) { walk.stack.pop(); continue; }
        if (frame.index === -1) {
            walk.visited++; frame.index = 0;
            var id = String(panel.id || '');
            remember(panel);
            if (id === 'ChatMessages' || id === 'ChatLinesPanel' || id === 'Messages' || walk.stack.length >= 64) { walk.stack.pop(); continue; }
        }
        if (frame.index >= count(panel)) { walk.stack.pop(); continue; }
        walk.stack.push({ panel: child(panel, frame.index++), index: -1 });
    }
    if (!walk.stack.length) state.discoveryWalk = null;
    return !!state.discoveryWalk;
}
function discover() {
    var walking = stepDiscovery();
    if (!valid(state.chat)) state.chat = find(context, 'ChatMessages');
    if (!valid(state.rootChat)) state.rootChat = discoveryFind('Chat');
    if (!valid(state.rootMessages)) state.rootMessages = find(state.rootChat, 'ChatMessages') || discoveryFind('ChatMessages');
    state.chats = [];
    var candidates = [state.chat, state.rootMessages];
    for (var c = 0; c < candidates.length; c++) if (valid(candidates[c]) && state.chats.indexOf(candidates[c]) < 0) state.chats.push(candidates[c]);
    if (!valid(state.lobby)) state.lobby = discoveryFind('ChatLinesPanel');
    ensureBridge();
    if (!valid(state.input)) state.input = find(context, 'ChatInput');
    if (!valid(state.targetLabel)) state.targetLabel = find(context, 'ChatTargetLabel');
    // Searching the full root is limited to infrequent discovery, never the normal scan loop.
    var team = localTeam();
    state.team = team; state.hudRoots = state.hudRoots || [];
    var hudIds = ['Team1Chat', 'Team2Chat'];
    for (var h = 0; h < hudIds.length; h++) {
        if (!inside(state.hudRoots[h], ROOT)) state.hudRoots[h] = discoveryFind(hudIds[h]);
    }
    refreshBubbles();
    try {
        if (!inside(state.menuMount, ROOT)) {
            state.menuMount = null;
            var settings = discoveryFind('SubOptions');
            // The settings entry must not wait minutes behind incremental HUD
            // discovery. Use the engine's established targeted lookup only while
            // missing, with backoff; never repeat it while our mount is attached.
            if (!valid(settings) && Date.now() >= state.nextMenuProbe) {
                settings = find(ROOT, 'SubOptions');
                state.nextMenuProbe = Date.now() + (state.menuProbeMisses < 5 ? 2000 : 10000);
                if (valid(settings)) { state.discoveryIndex.SubOptions = settings; state.menuProbeMisses = 0; }
                else state.menuProbeMisses++;
            }
            if (valid(settings)) {
                state.menuMount = find(settings, 'DltMenuMount');
                if (!valid(state.menuMount)) {
                    var settingsButton = find(settings, 'settings');
                    var nativeRow = valid(settingsButton) && settingsButton.GetParent ? settingsButton.GetParent() : null;
                    var inline = valid(nativeRow) && has(nativeRow, 'SettingsRow');
                    var mount = $.CreatePanel('Panel', inline ? nativeRow : settings, 'DltMenuMount');
                    mount.style.width = 'fit-children';
                    if (inline) mount.AddClass('DltMenuInlineMount');
                    var menuLoaded = mount.BLoadLayout('file://{resources}/layout/dlt_menu.xml', false, false);
                    if (menuLoaded === false) { mount.DeleteAsync(0); audit('menu-failed'); throw new Error('DLT menu layout failed'); }
                    audit('menu-mounted');
                    // A menu variant without the native settings row gets one compact fallback row.
                    // Even in that case, never move QOL or native primary buttons.
                    var quit = !inline ? find(settings, 'quit') : null;
                    if (quit && settings.MoveChildBefore) settings.MoveChildBefore(mount, quit);
                    state.menuMount = mount;
                }
            }
        }
    } catch (_) { state.metrics.errors++; }
    state.nextDiscovery = Date.now() + (walking ? 50 : state.hud.length ? 10000 : 2000);
}
function scanBubbles() {
    // Message containers are rebuilt independently of the chat and their HUD root.
    // Resolve only inside two cached roots each scan; full-root discovery remains infrequent.
    discoverExtraHudRoots(); refreshBubbles(); retryHud(); maintainFeed();
    var start = state.hudScanCursor || 0;
    for (var h = 0; h < state.hud.length; h++) { var current = state.hud[(start+h)%state.hud.length]; scanContainer(current.panel, 'hud', current.team, 12); }
    state.hudScanCursor = state.hud.length ? (start+1)%state.hud.length : 0;
}
function explicitlyHidden(panel) {
    for (var d = 0; d < 32 && valid(panel); d++) {
        try { if (panel.visible === false) return true; panel = panel.GetParent ? panel.GetParent() : null; } catch (_) { return true; }
    }
    return false;
}
function discoverExtraHudRoots() {
    // An old HUD can remain valid and attached while its replacement has the same IDs.
    // Walk at most 64 discovery edges per scan, skip chat/message subtrees, and cache
    // at most eight roots. Never perform an unbounded full-root traversal in this loop.
    function remember(item) {
        var id = ''; try { id = item.id || ''; } catch (_) { return false; }
        if (id !== 'Team1Chat' && id !== 'Team2Chat') return false;
        var seed = state.hudRoots || [], extras = state.extraHudRoots;
        if (seed.indexOf(item) < 0 && !extras.some(function (entry) { return entry.root === item; })) {
            extras.push({ root: item, team: id === 'Team1Chat' ? 2 : 3 });
            if (extras.length > 6) extras.shift();
        }
        return true;
    }
    // Native team HUDs share a small ChatContainer. Catch a replacement there
    // immediately even if neither its old root nor the outer screen was destroyed.
    var parents = [], seeds = state.hudRoots || [];
    for (var s = 0; s < seeds.length; s++) if (valid(seeds[s])) {
        var parent = null; try { parent = seeds[s].GetParent(); } catch (_) {}
        if (valid(parent) && parents.indexOf(parent) < 0) parents.push(parent);
    }
    for (var a = 0; a < parents.length; a++) for (var c = 0, size = Math.min(count(parents[a]), 16); c < size; c++) remember(child(parents[a], c));
    var n = count(ROOT), search = state.hudSearch, now = Date.now();
    if (!search || search.rootCount !== n || (!search.stack.length && now >= search.next)) {
        search = state.hudSearch = { rootCount: n, stack: [{ panel: ROOT, index: n - 1, depth: 0 }], next: now + 2000 };
    }
    for (var budget = 0; budget < 64 && search.stack.length; budget++) {
        var frame = search.stack[search.stack.length - 1];
        if (!valid(frame.panel) || frame.index < 0) { search.stack.pop(); continue; }
        var item = child(frame.panel, frame.index--); if (!valid(item)) continue;
        var id = ''; try { id = item.id || ''; } catch (_) { continue; }
        if (remember(item)) continue;
        if (item === context || id === 'DltIncomingFeed' || id === 'DltDisplayPreview' || id === 'ChatMessages' || id === 'ChatLinesPanel' || id === 'Messages') continue;
        var children = count(item);
        if (children && frame.depth < 24) search.stack.push({ panel: item, index: children - 1, depth: frame.depth + 1 });
    }
    if (!search.stack.length && budget > 0) search.next = now + 2000;
}
function refreshBubbles() {
    var next = [], roots = state.hudRoots || [], lost = false, candidates = [];
    for (var h = 0; h < 2; h++) {
        if (!inside(roots[h], ROOT)) { if (roots[h]) lost = true; roots[h] = null; continue; }
        candidates.push({ root: roots[h], team: h + 2 });
    }
    state.extraHudRoots = state.extraHudRoots.filter(function (entry) { return inside(entry.root, ROOT); });
    candidates = candidates.concat(state.extraHudRoots);
    for (var h = 0; h < candidates.length; h++) {
        var root = candidates[h].root, team = candidates[h].team;
        if (explicitlyHidden(root)) continue;
        // Messages is a direct child in both verified native layouts. Never traverse its
        // expanding message history just to locate the container every 200 milliseconds.
        var messages = null;
        for (var c = 0, n = Math.min(count(root), 16); c < n; c++) {
            var candidate = child(root, c);
            try { if (valid(candidate) && candidate.id === 'Messages') { messages = candidate; break; } } catch (_) {}
        }
        if (!valid(messages)) continue;
        var previous = root.__dltBoundSession === state.session ? root.__dltBoundMessages : null;
        if (previous !== messages) { state.metrics.hudRebinds++; audit('hud-rebound', null, null, null, team); }
        root.__dltBoundSession = state.session; root.__dltBoundMessages = messages;
        if (!next.some(function (entry) { return entry.panel === messages; })) next.push({ root: root, panel: messages, team: team });
    }
    state.hudRoots = roots; state.hud = next; state.metrics.hudContainers = next.length;
    if (lost) state.nextDiscovery = Math.min(state.nextDiscovery, Date.now());
}
